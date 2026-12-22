using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using Xunit;
using static RbgCanInsight.Tests.ImporterTestSupport;

namespace RbgCanInsight.Tests;

/// <summary>X1: BLF error objects (CAN_ERROR, CAN_ERROR_EXT, CAN_DRIVER_ERROR(_EXT), CAN_FD_ERROR_64).</summary>
public sealed class BlfErrorObjectTests
{
    [Fact]
    public async Task CanErrorObjectIsAnErrorFrameWithoutIdentifier()
    {
        var frames = await ReadBytesAsync(BuildBlf(BlfCanError(2, 1_000_000)), ".blf");
        var frame = Assert.Single(frames);
        Assert.True(frame.IsError);
        Assert.Equal(1, frame.Channel);
        Assert.Equal(1_000_000, frame.TimestampNanoseconds);
        Assert.Equal(0, frame.ErrorCode);
    }

    [Theory]
    [InlineData((byte)0x00, CanErrorCodes.BitError)]   // code 00: bit error
    [InlineData((byte)0x05, CanErrorCodes.BitError)]
    [InlineData((byte)0x40, CanErrorCodes.FormError)]
    [InlineData((byte)0x82, CanErrorCodes.StuffError)]
    [InlineData((byte)0xC8, CanErrorCodes.CrcError)]   // other, CRC sequence
    [InlineData((byte)0xD8, CanErrorCodes.CrcError)]   // other, CRC delimiter
    [InlineData((byte)0xD9, CanErrorCodes.AckError)]   // other, ACK slot
    [InlineData((byte)0xDB, CanErrorCodes.AckError)]   // other, ACK delimiter
    [InlineData((byte)0xC1, CanErrorCodes.Unspecified)] // other, unmapped segment
    public async Task ErrorExtEccIsMappedToErrorType(byte ecc, byte expected)
    {
        var frames = await ReadBytesAsync(BuildBlf(BlfCanErrorExt(1, 500, 0x123, ecc, eccValid: true)), ".blf");
        var frame = Assert.Single(frames);
        Assert.True(frame.IsError);
        Assert.Equal(0x123u, frame.Identifier);
        Assert.Equal(expected, frame.ErrorCode);
    }

    [Fact]
    public async Task ErrorExtWithoutValidEccLeavesTypeUnspecified()
    {
        var frames = await ReadBytesAsync(BuildBlf(BlfCanErrorExt(1, 500, 0x123, 0x82, eccValid: false)), ".blf");
        Assert.Equal(0, Assert.Single(frames).ErrorCode);
    }

    [Fact]
    public async Task ErrorExtKeepsExtendedIdentifierAndPayload()
    {
        var frames = await ReadBytesAsync(BuildBlf(
            BlfCanErrorExt(1, 500, 0x8000_0000u | 0x18DAF110, 0x82, true, [1, 2, 3])), ".blf");
        var frame = Assert.Single(frames);
        Assert.True(frame.IsExtended);
        Assert.Equal(0x18DAF110u, frame.Identifier);
        Assert.Equal(new byte[] { 1, 2, 3 }, frame.GetPayload());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DriverErrorCarriesTecAndRec(bool extended)
    {
        var frames = await ReadBytesAsync(BuildBlf(BlfDriverError(1, 7_000, 140, 9, extended)), ".blf");
        var frame = Assert.Single(frames);
        Assert.True(frame.IsError);
        Assert.True(frame.IsDriverReport);
        Assert.Equal((byte?)140, frame.TransmitErrorCount);
        Assert.Equal((byte?)9, frame.ReceiveErrorCount);
        Assert.Equal(0, frame.Channel);
    }

    [Fact]
    public async Task DriverErrorTooShortIsRejectedNotInvented()
    {
        var health = new TraceImportHealth();
        var tiny = WrapObject(31, ObjectBody(10, [1, 0, 0]), 32);
        var frames = await ReadBytesAsync(BuildBlf(tiny), ".blf", health);
        Assert.Empty(frames);
        Assert.True(health.Snapshot().RejectedRecords >= 1);
    }

    [Fact]
    public async Task FdError64DecodesIdEccAndFdFlags()
    {
        var frames = await ReadBytesAsync(BuildBlf(
            BlfFdError64(1, 4_000, 0x456, 0xC8, flags: 0x1000 | 0x2000 | 0x4000, data: [9, 8, 7, 6, 5, 4, 3, 2, 1, 0, 1, 2])), ".blf");
        var frame = Assert.Single(frames);
        Assert.True(frame.IsError);
        Assert.Equal(0x456u, frame.Identifier);
        Assert.Equal(CanErrorCodes.CrcError, frame.ErrorCode);
        Assert.True(frame.Flags.HasFlag(CanFrameFlags.FlexibleDataRate));
        Assert.True(frame.Flags.HasFlag(CanFrameFlags.BitRateSwitch));
        Assert.True(frame.IsCanFdErrorPassive);
        Assert.Equal(12, frame.DataLength);
    }

    [Fact]
    public async Task FdError64WithoutFdFlagIsClassic()
    {
        var frames = await ReadBytesAsync(BuildBlf(BlfFdError64(2, 4_000, 0x10, 0, 0, [1, 2])), ".blf");
        var frame = Assert.Single(frames);
        Assert.False(frame.Flags.HasFlag(CanFrameFlags.FlexibleDataRate));
        Assert.Equal(0, frame.ErrorCode);
        Assert.Equal(1, frame.Channel);
    }

    [Fact]
    public async Task ErrorObjectsInsideCompressedContainerAreRead()
    {
        var container = ZlibContainer(
            BlfCanMessage(1, 0x100, 1_000, [1]),
            BlfCanErrorExt(1, 2_000, 0x100, 0x82, true),
            BlfDriverError(1, 3_000, 96, 0, true),
            BlfCanMessage(1, 0x101, 4_000, [2]));
        var frames = await ReadBytesAsync(BuildBlf(container), ".blf");
        Assert.Equal(new[] { false, true, true, false }, frames.Select(f => f.IsError));
        Assert.Equal((byte?)96, frames[2].TransmitErrorCount);
        Assert.Equal(new long[] { 1, 2, 3, 4 }, frames.Select(f => f.Sequence));
    }

    [Fact]
    public async Task ErrorCountersFlowIntoImportHealthAsErrorFrames()
    {
        var health = new TraceImportHealth();
        await ReadBytesAsync(BuildBlf(BlfCanError(1, 1), BlfCanErrorExt(1, 2, 0, 0, false)), ".blf", health);
        Assert.Equal(2, health.Snapshot().Channels.Sum(c => c.ErrorFrames));
    }

    [Fact]
    public async Task TruncatedFdErrorBodyIsRejectedWithoutThrowing()
    {
        var shortBody = WrapObject(104, ObjectBody(1, new byte[10]), 32);
        var health = new TraceImportHealth();
        var frames = await ReadBytesAsync(BuildBlf(shortBody, BlfCanMessage(1, 0x1, 2, [1])), ".blf", health);
        Assert.Single(frames);
        Assert.True(health.Snapshot().RejectedRecords >= 1);
    }

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)0x3F)]
    [InlineData((byte)0x7F)]
    [InlineData((byte)0xFF)]
    public void EccMappingNeverThrowsAndStaysInRange(byte ecc)
    {
        var code = BlfImporter.ErrorCodeFromEcc(ecc);
        Assert.InRange(code, CanErrorCodes.Unspecified, CanErrorCodes.AckError);
    }
}
