using RbgCanInsight.Correlation;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Diagnostics.Obd;
using RbgCanInsight.Domain;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class DiagnosticRecognitionTests
{
    [Theory]
    [InlineData(0x18DA10F1u)]
    [InlineData(0x1CDA10F1u)]
    [InlineData(0x14DB33F1u)]
    [InlineData(0x18DB33F1u)]
    [InlineData(0x1CDAF110u)]
    [InlineData(0x00DA10F1u)]
    [InlineData(0x1EDAF1FAu)]
    public void ClassifyId_29BitAnyPriority_IsNormalFixed(uint id) =>
        Assert.Equal(RecognitionAddressing.NormalFixed, DiagnosticIdClassifier.ClassifyId(id, true));

    [Theory]
    [InlineData(0x700u)]
    [InlineData(0x7DFu)]
    [InlineData(0x7E0u)]
    [InlineData(0x7E8u)]
    [InlineData(0x7FFu)]
    public void ClassifyId_11Bit700Range_IsNormal(uint id) =>
        Assert.Equal(RecognitionAddressing.Normal, DiagnosticIdClassifier.ClassifyId(id, false));

    [Theory]
    [InlineData(0x0CF00400u)] // EEC1
    [InlineData(0x18FECA00u)] // DM1
    [InlineData(0x18EA00F1u)] // request PGN
    [InlineData(0x18DC10F1u)] // PF 0xDC is not diagnostic
    [InlineData(0x18D910F1u)]
    [InlineData(0x1CECFF00u)] // TP.CM
    public void ClassifyId_NonDiagnostic29Bit_IsNull(uint id) =>
        Assert.Null(DiagnosticIdClassifier.ClassifyId(id, true));

    [Theory]
    [InlineData(0x123u)]
    [InlineData(0x6FFu)]
    [InlineData(0x000u)]
    [InlineData(0x400u)]
    public void ClassifyId_NonDiagnostic11Bit_IsNull(uint id) =>
        Assert.Null(DiagnosticIdClassifier.ClassifyId(id, false));

    [Fact]
    public void ClassifyId_11BitValueInExtendedFrame_IsNotDiagnostic() =>
        Assert.Null(DiagnosticIdClassifier.ClassifyId(0x7E0u, true));

    [Fact]
    public void ClassifyId_29BitDaPatternInStandardFrame_IsNotDiagnostic() =>
        Assert.Null(DiagnosticIdClassifier.ClassifyId(0x18DA10F1u, false));

    [Theory]
    [InlineData(0x18DB33F1u, true)]
    [InlineData(0x1CDB33F1u, true)]
    [InlineData(0x18DA33F1u, false)]
    [InlineData(0x0CF00400u, false)]
    public void IsFunctional29Bit_DetectsPfDb(uint id, bool expected) =>
        Assert.Equal(expected, DiagnosticIdClassifier.IsFunctional29Bit(id));

    [Fact]
    public void ConfidenceOrdering_ConfirmedIsHighest()
    {
        Assert.True(RecognitionConfidence.Confirmed > RecognitionConfidence.Probable);
        Assert.True(RecognitionConfidence.Probable > RecognitionConfidence.Hypothetical);
    }

    private static CanFrame Std(uint id, byte[] data, long ms) => new(0, id, data, ms * 1_000_000, CanFrameFlags.None);
    private static CanFrame Ext(uint id, byte[] data, long ms) => new(0, id, data, ms * 1_000_000, CanFrameFlags.Extended);

    [Theory]
    [InlineData(0x18DA10F1u, true)]
    [InlineData(0x1CDA10F1u, true)]
    [InlineData(0x14DB33F1u, true)]
    [InlineData(0x0CF00400u, false)]
    [InlineData(0x18FECA00u, false)]
    public void LooksLikeDiagnosticId_29Bit(uint id, bool expected) =>
        Assert.Equal(expected, UdsFrameInterpreter.LooksLikeDiagnosticId(id, true));

    [Theory]
    [InlineData(0x7E0u, true)]
    [InlineData(0x123u, false)]
    public void LooksLikeDiagnosticId_11Bit(uint id, bool expected) =>
        Assert.Equal(expected, UdsFrameInterpreter.LooksLikeDiagnosticId(id, false));

    [Fact]
    public void Describe_Priority7PhysicalId_IsInterpretedAsUds() =>
        Assert.NotNull(UdsFrameInterpreter.Describe([0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0x1CDA10F1, true));

    [Fact]
    public void Analyze_Priority7PhysicalPair_IsOnePositiveTransaction()
    {
        var frames = new[]
        {
            Ext(0x1CDA10F1, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0),
            Ext(0x1CDAF110, [0x05, 0x62, 0xF1, 0x90, 0x41, 0x42, 0, 0], 5)
        };
        var t = Assert.Single(UdsTransactionAnalyzer.Analyze(frames));
        Assert.Equal(DiagnosticOutcome.Positive, t.Outcome);
    }

    [Theory]
    [InlineData(0x10u, 0x1Cu, 0x1Cu)]
    [InlineData(0x00u, 0x18u, 0x14u)]
    [InlineData(0x30u, 0x1Eu, 0x18u)]
    public void Analyze_MixedPrioritiesBetweenRequestAndResponse_StillPair(uint ecu, uint prioReq, uint prioRsp)
    {
        var req = (prioReq << 24) | 0x00DA0000u | (ecu << 8) | 0xF1u;
        var rsp = (prioRsp << 24) | 0x00DA0000u | (0xF1u << 8) | ecu;
        var frames = new[]
        {
            Ext(req, [0x02, 0x3E, 0x00, 0, 0, 0, 0, 0], 0),
            Ext(rsp, [0x02, 0x7E, 0x00, 0, 0, 0, 0, 0], 3)
        };
        var t = Assert.Single(UdsTransactionAnalyzer.Analyze(frames));
        Assert.Equal(DiagnosticOutcome.Positive, t.Outcome);
    }

    [Fact]
    public void Analyze_FunctionalPriority7Request_IsAnsweredByTwoEcus()
    {
        var frames = new[]
        {
            Ext(0x1CDB33F1, [0x02, 0x3E, 0x00, 0, 0, 0, 0, 0], 0),
            Ext(0x1CDAF110, [0x02, 0x7E, 0x00, 0, 0, 0, 0, 0], 2),
            Ext(0x18DAF120, [0x02, 0x7E, 0x00, 0, 0, 0, 0, 0], 3)
        };
        var result = UdsTransactionAnalyzer.Analyze(frames);
        Assert.Equal(2, result.Count(t => t.Outcome == DiagnosticOutcome.Positive));
    }

    [Fact]
    public void Analyze_NonDiagnostic29BitFrames_ProduceNoTransactions()
    {
        var frames = new[]
        {
            Ext(0x0CF00400, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0),
            Ext(0x18FEF100, [0x02, 0x3E, 0x00, 0, 0, 0, 0, 0], 10),
            Ext(0x0CF00400, [0x7F, 0x22, 0x31, 0, 0, 0, 0, 0], 20)
        };
        Assert.Empty(UdsTransactionAnalyzer.Analyze(frames));
    }

    [Fact]
    public void Analyze_NonDiagnostic11BitSignalTraffic_ProducesNoTransactions()
    {
        var frames = new[]
        {
            Std(0x123, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0),
            Std(0x321, [0x02, 0x3E, 0x00, 0, 0, 0, 0, 0], 1),
            Std(0x321, [0x10, 0x20, 0x62, 0xF1, 0x90, 1, 2, 3], 2)
        };
        Assert.Empty(UdsTransactionAnalyzer.Analyze(frames));
    }

    [Fact]
    public void Obd_Priority7PhysicalAddressing_IsDecoded()
    {
        var frames = new[]
        {
            Ext(0x1CDA10F1, [0x02, 0x01, 0x0C, 0, 0, 0, 0, 0], 0),
            Ext(0x1CDAF110, [0x04, 0x41, 0x0C, 0x1A, 0xF8, 0, 0, 0], 5)
        };
        var t = Assert.Single(ObdDecoder.Decode(frames));
        Assert.Equal(ObdOutcome.Positive, t.Outcome);
    }

    [Fact]
    public void Obd_FunctionalRequestAnyPriority_IsDecoded()
    {
        var frames = new[]
        {
            Ext(0x1CDB33F1, [0x02, 0x01, 0x0C, 0, 0, 0, 0, 0], 0),
            Ext(0x14DAF110, [0x04, 0x41, 0x0C, 0x1A, 0xF8, 0, 0, 0], 5)
        };
        var t = Assert.Single(ObdDecoder.Decode(frames));
        Assert.Equal(ObdOutcome.Positive, t.Outcome);
    }
}
