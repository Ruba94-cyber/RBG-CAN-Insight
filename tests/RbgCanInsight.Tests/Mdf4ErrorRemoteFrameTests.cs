using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using Xunit;
using static RbgCanInsight.Tests.ImporterTestSupport;

namespace RbgCanInsight.Tests;

/// <summary>X1: CAN_ErrorFrame / CAN_RemoteFrame channel groups written by <see cref="Mdf4Writer"/> and read by
/// <see cref="Mdf4Importer"/>.</summary>
public sealed class Mdf4ErrorRemoteFrameTests
{
    private static readonly Mdf4WriteOptions WithExtras = new(IncludeRemoteAndErrorFrames: true);

    private static async Task<(Mdf4WriteResult Result, List<CanFrame> Frames)> RoundTrip(
        IEnumerable<CanFrame> input, Mdf4WriteOptions? options = null, TraceImportHealth? health = null)
    {
        var path = TempPath(".mf4");
        try
        {
            var result = await Mdf4Writer.WriteAsync(path, input, options: options ?? WithExtras);
            return (result, await ReadFileAsync(path, health));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ErrorFrameWithTypeRoundTrips()
    {
        var input = new CanFrame(1, 0x123, [], 5_000_000, CanFrameFlags.Error) { ErrorCode = CanErrorCodes.StuffError };
        var (result, output) = await RoundTrip([new CanFrame(0, 0x100, [1], 1_000), input]);
        Assert.Equal(1, result.ErrorFramesWritten);
        Assert.Equal(2, result.FramesWritten);
        Assert.Equal(0, result.FramesSkipped);
        var error = Assert.Single(output, f => f.IsError);
        Assert.Equal(1, error.Channel);
        Assert.Equal(0x123u, error.Identifier);
        Assert.Equal(5_000_000, error.TimestampNanoseconds);
        Assert.Equal(CanErrorCodes.StuffError, error.ErrorCode);
        Assert.Null(error.TransmitErrorCount);
    }

    [Theory]
    [InlineData(CanErrorCodes.Unspecified)]
    [InlineData(CanErrorCodes.BitError)]
    [InlineData(CanErrorCodes.FormError)]
    [InlineData(CanErrorCodes.StuffError)]
    [InlineData(CanErrorCodes.CrcError)]
    [InlineData(CanErrorCodes.AckError)]
    public async Task EveryErrorTypeSurvives(byte code)
    {
        var (_, output) = await RoundTrip([new CanFrame(0, 0, [], 100, CanFrameFlags.Error) { ErrorCode = code }]);
        Assert.Equal(code, Assert.Single(output).ErrorCode);
    }

    [Fact]
    public async Task ControllerReportCountersRoundTrip()
    {
        var report = new CanFrame(2, 0, [], 9_000, CanFrameFlags.Error)
        {
            ErrorCode = CanErrorCodes.DriverReport, TransmitErrorCount = 132, ReceiveErrorCount = 7
        };
        var (_, output) = await RoundTrip([report]);
        var read = Assert.Single(output);
        Assert.True(read.IsDriverReport);
        Assert.Equal((byte?)132, read.TransmitErrorCount);
        Assert.Equal((byte?)7, read.ReceiveErrorCount);
        Assert.Equal(2, read.Channel);
    }

    [Fact]
    public async Task ExtendedIdentifierErrorFrameKeepsIdentifierAndFormat()
    {
        var (_, output) = await RoundTrip([new CanFrame(0, 0x18DAF110, [], 10, CanFrameFlags.Error | CanFrameFlags.Extended)]);
        var read = Assert.Single(output);
        Assert.True(read.IsExtended);
        Assert.Equal(0x18DAF110u, read.Identifier);
    }

    [Fact]
    public async Task ErrorFramePayloadIsPreserved()
    {
        var (_, output) = await RoundTrip([new CanFrame(0, 0x55, [1, 2, 3], 10, CanFrameFlags.Error)]);
        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.Single(output).GetPayload());
    }

    [Fact]
    public async Task FdErrorFrameKeepsBrsEsiAndLongPayload()
    {
        var flags = CanFrameFlags.Error | CanFrameFlags.FlexibleDataRate | CanFrameFlags.BitRateSwitch |
                    CanFrameFlags.CanFdErrorStateKnown | CanFrameFlags.CanFdErrorPassive;
        var payload = Enumerable.Range(0, 24).Select(i => (byte)i).ToArray();
        var (_, output) = await RoundTrip([new CanFrame(0, 0x77, payload, 10, flags)]);
        var read = Assert.Single(output);
        Assert.Equal(flags, read.Flags);
        Assert.Equal(payload, read.GetPayload());
        Assert.True(read.IsCanFdErrorPassive);
    }

    [Fact]
    public async Task FdErrorFrameWithUnknownEsiIsSkippedAndCounted()
    {
        var (result, output) = await RoundTrip([new CanFrame(0, 0x77, [], 10, CanFrameFlags.Error | CanFrameFlags.FlexibleDataRate)]);
        Assert.Empty(output);
        Assert.Equal(1, result.UnknownEsiFramesSkipped);
    }

    [Fact]
    public async Task RemoteFrameKeepsDeclaredLengthAndHasNoPayload()
    {
        var input = new CanFrame(0, 0x321, [], 2_000, CanFrameFlags.Remote, declaredDataLength: 5);
        var (result, output) = await RoundTrip([input]);
        Assert.Equal(1, result.RemoteFramesWritten);
        var read = Assert.Single(output);
        Assert.True(read.Flags.HasFlag(CanFrameFlags.Remote));
        Assert.Equal(0x321u, read.Identifier);
        Assert.Equal(0, read.DataLength);
        Assert.Equal(5, read.DeclaredDataLength);
    }

    [Fact]
    public async Task ExtendedRemoteFrameRoundTrips()
    {
        var input = new CanFrame(3, 0x1ABCDE, [], 2_000, CanFrameFlags.Remote | CanFrameFlags.Extended, declaredDataLength: 8);
        var (_, output) = await RoundTrip([input]);
        var read = Assert.Single(output);
        Assert.Equal(CanFrameFlags.Remote | CanFrameFlags.Extended, read.Flags);
        Assert.Equal(3, read.Channel);
        Assert.Equal(8, read.DeclaredDataLength);
    }

    [Fact]
    public async Task MixedFramesMergeInTimestampOrder()
    {
        var input = new List<CanFrame>
        {
            new(0, 0x100, [1], 1_000),
            new(0, 0x7FF, [], 1_500, CanFrameFlags.Remote, declaredDataLength: 2),
            new(0, 0, [], 2_000, CanFrameFlags.Error) { ErrorCode = CanErrorCodes.CrcError },
            new(0, 0x101, [2], 3_000),
            new(0, 0, [], 3_500, CanFrameFlags.Error),
            new(0, 0x102, [3], 4_000),
        };
        var (result, output) = await RoundTrip(input);
        Assert.Equal(6, result.FramesWritten);
        Assert.Equal(input.Select(f => f.TimestampNanoseconds), output.Select(f => f.TimestampNanoseconds));
        Assert.Equal(new[] { false, false, true, false, true, false }, output.Select(f => f.IsError));
        Assert.Equal(Enumerable.Range(1, 6).Select(i => (long)i), output.Select(f => f.Sequence));
    }

    [Fact]
    public async Task DataFramesRemainByteExactWhenExtrasAreEnabled()
    {
        var data = SyntheticFrames(200).ToList();
        var mixed = data.Concat([new CanFrame(0, 0, [], 150_000, CanFrameFlags.Error)]).ToList();
        var (_, output) = await RoundTrip(mixed);
        var onlyData = output.Where(f => !f.IsError).ToList();
        Assert.Equal(data.Count, onlyData.Count);
        for (var i = 0; i < data.Count; i++)
        {
            Assert.Equal(data[i].Identifier, onlyData[i].Identifier);
            Assert.Equal(data[i].GetPayload(), onlyData[i].GetPayload());
            Assert.Equal(data[i].TimestampNanoseconds, onlyData[i].TimestampNanoseconds);
        }
    }

    [Fact]
    public async Task DefaultOptionsStillSkipAndCountExtras()
    {
        var path = TempPath(".mf4");
        try
        {
            var result = await Mdf4Writer.WriteAsync(path, [
                new CanFrame(0, 0x1, [1], 10),
                new CanFrame(0, 0, [], 20, CanFrameFlags.Error),
                new CanFrame(0, 0x2, [], 30, CanFrameFlags.Remote)]);
            Assert.Equal(1, result.ErrorFramesSkipped);
            Assert.Equal(1, result.RemoteFramesSkipped);
            Assert.Equal(0, result.ErrorFramesWritten);
            Assert.Single(await ReadFileAsync(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task OnlyErrorFramesFileImports()
    {
        var (result, output) = await RoundTrip(Enumerable.Range(0, 50).Select(i =>
            new CanFrame(0, 0, [], 1_000 + i, CanFrameFlags.Error) { ErrorCode = (byte)(i % 6) }));
        Assert.Equal(50, result.ErrorFramesWritten);
        Assert.Equal(50, output.Count);
        Assert.All(output, f => Assert.True(f.IsError));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ExtrasCoexistWithCompressionAndMultipleBlocks(bool compress, bool transpose)
    {
        var input = SyntheticFrames(3_000, errorEvery: 7).ToList();
        input.Add(new CanFrame(0, 0x10, [], 4_000_000, CanFrameFlags.Remote, declaredDataLength: 3));
        var options = new Mdf4WriteOptions(MaxRecordsPerDataBlock: 500, Compress: compress,
            TransposeCompression: transpose, IncludeRemoteAndErrorFrames: true);
        var (result, output) = await RoundTrip(input, options);
        Assert.Equal(input.Count, result.FramesWritten);
        Assert.Equal(input.Count, output.Count);
        Assert.Equal(input.Count(f => f.IsError), output.Count(f => f.IsError));
    }

    [Fact]
    public async Task ImportHealthCountsErrorFramesFromMf4()
    {
        var health = new TraceImportHealth();
        var (_, output) = await RoundTrip(SyntheticFrames(100, errorEvery: 10), health: health);
        Assert.Equal(100, output.Count);
        var snapshot = health.Snapshot();
        Assert.Equal(10, snapshot.Channels.Sum(c => c.ErrorFrames));
        Assert.Equal(0, snapshot.RejectedRecords);
    }

    [Fact]
    public async Task ErrorFrameOnHighChannelAboveLimitIsSkipped()
    {
        var (result, output) = await RoundTrip([new CanFrame(300, 0, [], 10, CanFrameFlags.Error)]);
        Assert.Equal(1, result.ErrorFramesSkipped);
        Assert.Empty(output);
    }

    [Fact]
    public async Task ManyErrorFramesKeepOrderWithinSameTimestamp()
    {
        var input = Enumerable.Range(0, 20).Select(i =>
            new CanFrame(0, (uint)i, [], 500, CanFrameFlags.Error)).ToList();
        var (_, output) = await RoundTrip(input);
        Assert.Equal(input.Select(f => f.Identifier), output.Select(f => f.Identifier));
    }
}
