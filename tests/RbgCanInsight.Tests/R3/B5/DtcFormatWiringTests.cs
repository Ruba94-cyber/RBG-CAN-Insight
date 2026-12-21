using RbgCanInsight.Diagnostics;
using Xunit;

namespace RbgCanInsight.Tests.R3.B5;

public sealed class DtcFormatWiringTests
{
    private static IsoTpMessage Message(uint id, byte[] payload, long time = 0) =>
        new(0, id, false, time, time, [0], payload, true, string.Empty);

    [Fact]
    public void DecoderPassesTheLearnedFormatToTheRecordDecoder()
    {
        byte[] request = [0x19, 0x04, 0x6E, 0x00, 0x03, 0xFF];
        byte[] response = [0x59, 0x04, 0x6E, 0x00, 0x03, 0x05, 0x09, 0x01, 0x00];
        var learned = UdsServiceDecoder.Decode(Message(0x7E0, request), [Message(0x7E8, response, 1000)], [], null, DtcFormat.J1939);
        var record = Assert.Single(learned.DtcRecords);
        Assert.Equal("SPN 110 FMI 3 OC 5", record.DtcText);
        Assert.Equal((byte)0x09, record.Status);
    }

    [Fact]
    public void WithoutLearnedFormatTheThreeByteLayoutIsKept()
    {
        byte[] request = [0x19, 0x04, 0x6E, 0x00, 0x03, 0xFF];
        byte[] response = [0x59, 0x04, 0x6E, 0x00, 0x03, 0x09, 0x01, 0x00];
        var plain = UdsServiceDecoder.Decode(Message(0x7E0, request), [Message(0x7E8, response, 1000)], []);
        Assert.Equal("0x6E0003", Assert.Single(plain.DtcRecords).DtcText);
    }
}
