using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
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
    public void TheFormatLearnedFromOneEcuIsNotAppliedToTheSameIdOnAnotherChannel()
    {
        var trace = new TraceBuilder().At(1)
            .UdsExchange(0x7E0, 0x7E8, [0x19, 0x01, 0xFF], [0x59, 0x01, 0xFF, 0x02, 0x00, 0x01]).Advance(100)
            .OnChannel(1)
            .UdsExchange(0x7E0, 0x7E8, [0x19, 0x04, 0x6E, 0x00, 0x03, 0xFF], [0x59, 0x04, 0x6E, 0x00, 0x03, 0x09, 0x01, 0x00]);
        var transactions = UdsTransactionAnalyzer.Analyze(trace.ToFrames());
        Assert.Equal(2, transactions.Count);
        Assert.Equal(transactions[0].Endpoint.Ecu, transactions[1].Endpoint.Ecu); // same label, different ECUs
        Assert.Equal("0x6E0003", Assert.Single(transactions[1].Decoded.DtcRecords).DtcText);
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

public sealed class AmbiguousDtcLayoutTests
{
    private static RbgCanInsight.DiagData.DiagnosticFieldDefinition Field(string name) =>
        new(name, name, "", 0, 8, "A_UINT8", "", null, null, 1, 0, false, "BIG_ENDIAN");

    [Fact]
    public void SeveralUndeclaredLayoutsAreNotGuessed_ASingleOneStillApplies()
    {
        var one = new RbgCanInsight.DiagData.DiagnosticTroubleCode(0x123456, "T", "", "", "ECM", "f.cdd",
            [Field("A")]) { Records = [new(RbgCanInsight.DiagData.DtcLayoutKind.Snapshot, 1, false, [Field("A")])] };
        Assert.Single(DtcRecordDecoder.DeclaredFields(one, RbgCanInsight.DiagData.DtcLayoutKind.Snapshot, 7));

        var two = one with
        {
            Records = [new(RbgCanInsight.DiagData.DtcLayoutKind.Snapshot, 1, false, [Field("A")]),
                       new(RbgCanInsight.DiagData.DtcLayoutKind.Snapshot, 2, false, [Field("B")])]
        };
        Assert.Empty(DtcRecordDecoder.DeclaredFields(two, RbgCanInsight.DiagData.DtcLayoutKind.Snapshot, 7));
    }
}
