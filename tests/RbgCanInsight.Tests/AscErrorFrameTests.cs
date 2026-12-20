using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using Xunit;
using static RbgCanInsight.Tests.ImporterTestSupport;

namespace RbgCanInsight.Tests;

/// <summary>X1: ASC error-frame variants.</summary>
public sealed class AscErrorFrameTests
{
    private const string Header = "date Mon Jan 1 12:00:00.000 am 2024\nbase hex  timestamps absolute\n";

    private static Task<List<CanFrame>> Read(string body, TraceImportHealth? health = null) =>
        ReadTextAsync(Header + body, ".asc", health);

    [Fact]
    public async Task PlainErrorFrame()
    {
        var frame = Assert.Single(await Read("   1.500000 2  ErrorFrame\n"));
        Assert.True(frame.IsError);
        Assert.Equal(1, frame.Channel);
        Assert.Equal(1_500_000_000, frame.TimestampNanoseconds);
        Assert.Equal(0, frame.ErrorCode);
    }

    [Theory]
    [InlineData("00000101", CanErrorCodes.BitError)]
    [InlineData("00000000", CanErrorCodes.Unspecified)]
    [InlineData("01000101", CanErrorCodes.FormError)]
    [InlineData("10100010", CanErrorCodes.StuffError)]
    [InlineData("11001000", CanErrorCodes.CrcError)]
    [InlineData("11011001", CanErrorCodes.AckError)]
    public async Task ErrorFrameWithEccTrailerMapsType(string bits, byte expected)
    {
        var frame = Assert.Single(await Read($"   2.000000 1  ErrorFrame ECC: {bits}\n"));
        Assert.Equal(expected, frame.ErrorCode);
    }

    [Theory]
    [InlineData("ECC: 1010")]
    [InlineData("ECC: 1010001x")]
    [InlineData("ECC:")]
    [InlineData("ECC: 101000101")]
    public async Task MalformedEccKeepsTheFrameWithUnspecifiedType(string trailer)
    {
        var frame = Assert.Single(await Read($"   2.000000 1  ErrorFrame {trailer}\n"));
        Assert.True(frame.IsError);
        Assert.Equal(0, frame.ErrorCode);
    }

    [Fact]
    public async Task ErrorFrameWithVendorTrailerFieldsStillImports()
    {
        var frame = Assert.Single(await Read(
            "   3.250000 1  ErrorFrame Flags = 0x1 CodeExt = 0x20a2 Code = 0x82 ID = 0 DLC = 0 Position = 5 Length = 11300\n"));
        Assert.True(frame.IsError);
        Assert.Equal(3_250_000_000, frame.TimestampNanoseconds);
    }

    [Fact]
    public async Task CanFdErrorFrameIsFlaggedAsFd()
    {
        var frame = Assert.Single(await Read("   4.000000 CANFD   1 Rx ErrorFrame ECC: 01000000\n"));
        Assert.True(frame.IsError);
        Assert.True(frame.Flags.HasFlag(CanFrameFlags.FlexibleDataRate));
        Assert.Equal(CanErrorCodes.FormError, frame.ErrorCode);
    }

    [Fact]
    public async Task ErrorFramesAreCountedAndInterleavedWithData()
    {
        var health = new TraceImportHealth();
        var frames = await Read(
            "   1.000000 1  100  Rx   d 1 01\n" +
            "   1.100000 1  ErrorFrame\n" +
            "   1.200000 1  101  Rx   d 1 02\n" +
            "   1.300000 2  ErrorFrame ECC: 10100010\n", health);
        Assert.Equal(new[] { false, true, false, true }, frames.Select(f => f.IsError));
        Assert.Equal(2, health.Snapshot().Channels.Sum(c => c.ErrorFrames));
        Assert.Equal(0, health.Snapshot().RejectedRecords);
    }

    [Fact]
    public async Task StatusLineWithCountersIsLoggedMetadataNotAFrame()
    {
        var health = new TraceImportHealth();
        var frames = await Read("   0.200000 CAN 1 Status:chip status error passive - TxErr: 132 RxErr: 7\n" +
                                "   0.300000 1  200  Rx   d 1 05\n", health);
        Assert.Single(frames);
        var logged = health.Snapshot().LoggedControllerStatuses!.Single();
        Assert.Equal(132, logged.TxErrorCounter);
        Assert.Equal(7, logged.RxErrorCounter);
    }

    [Fact]
    public async Task LowercaseErrorFrameKeywordIsAccepted()
    {
        Assert.True(Assert.Single(await Read("   1.000000 1  errorframe\n")).IsError);
    }
}
