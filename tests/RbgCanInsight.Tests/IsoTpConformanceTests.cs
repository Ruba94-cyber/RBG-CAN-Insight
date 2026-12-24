using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class IsoTpConformanceTests
{
    private const uint Tester = 0x7E0;
    private const uint Ecu = 0x7E8;

    private static byte[] Ff(int length, params byte[] data) =>
        Pad([(byte)(0x10 | (length >> 8)), (byte)length, .. data]);

    private static byte[] Cf(int sn, params byte[] data) => Pad([(byte)(0x20 | (sn & 0xF)), .. data]);

    private static byte[] Fc(int fs, int bs, int st) => Pad([(byte)(0x30 | fs), (byte)bs, (byte)st]);

    private static byte[] Pad(byte[] data, byte filler = 0x55)
    {
        if (data.Length >= 8) return data;
        var padded = new byte[8];
        Array.Fill(padded, filler);
        data.CopyTo(padded, 0);
        return padded;
    }

    private static byte[] Bytes(int count, int start = 0) =>
        Enumerable.Range(start, count).Select(i => (byte)(i & 0xFF)).ToArray();

    /// <summary>A 20-byte message (0x62 ...) from the ECU: FF with 6 bytes then 2 CFs of 7 bytes.</summary>
    private static TraceBuilder Message20(TraceBuilder b, int stMin = 1, double fcDelay = 1, double cfGap = 1.0,
        uint id = Ecu, uint fcId = Tester)
    {
        b.Frame(id, Ff(20, 0x62, 0xF1, 0x90, 1, 2, 3)).Advance(fcDelay);
        b.Frame(fcId, Fc(0, 0, stMin)).Advance(cfGap);
        b.Frame(id, Cf(1, Bytes(7, 10))).Advance(cfGap);
        b.Frame(id, Cf(2, Bytes(7, 20))).Advance(1);
        return b;
    }

    private static IsoTpConformanceReport Run(TraceBuilder b, IsoTpConformanceOptions? options = null) =>
        IsoTpConformanceAnalyzer.Analyze(b.ToFrames(), options);

    private static IEnumerable<IsoTpFinding> Problems(IsoTpConformanceReport r) =>
        r.Findings.Where(f => f.Severity >= IsoTpFindingSeverity.Warning);

    private static void AssertRule(IsoTpConformanceReport r, string rule, int count = 1) =>
        Assert.Equal(count, r.Findings.Count(f => f.RuleId == rule));

    // ------------------------------------------------------------------------------ conformant flows

    [Fact]
    public void ConformantMultiFrameTransfer_HasNoFindings()
    {
        var r = Run(Message20(new TraceBuilder()));
        Assert.Empty(r.Findings);
        var s = Assert.Single(r.Statistics);
        Assert.Equal(1, s.MultiFrameMessages);
        Assert.Equal(1, s.CompletedMultiFrameMessages);
        Assert.Equal(2, s.ConsecutiveFrames);
        Assert.Equal(20, s.PayloadBytes);
        Assert.Equal(Tester, s.FlowControlIdentifier);
        Assert.Equal(1, s.FlowControlContinue);
    }

    [Fact]
    public void TraceBuilderGeneratedTransfers_AreConformant()
    {
        var b = new TraceBuilder()
            .UdsExchange(Tester, Ecu, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, .. Bytes(100)], stMinMilliseconds: 2, blockSize: 4)
            .Advance(50)
            .UdsExchange(Tester, Ecu, Bytes(40, 1).Prepend((byte)0x2E).ToArray(), [0x6E, 0xF1, 0x90]);
        Assert.Empty(Problems(Run(b)));
    }

    [Fact]
    public void BlockSizeTwo_WithNewFlowControlPerBlock_IsConformant()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(35, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 2, 1)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(1);
        b.Frame(Ecu, Cf(2, Bytes(7))).Advance(1);
        b.Frame(Tester, Fc(0, 2, 1)).Advance(1);
        b.Frame(Ecu, Cf(3, Bytes(7))).Advance(1);
        b.Frame(Ecu, Cf(4, Bytes(7))).Advance(1);
        b.Frame(Tester, Fc(0, 2, 1)).Advance(1);
        b.Frame(Ecu, Cf(5, Bytes(1))).Advance(1);
        var r = Run(b);
        Assert.Empty(r.Findings);
        Assert.Equal(1, Assert.Single(r.Statistics).CompletedMultiFrameMessages);
        Assert.Equal(3, r.Statistics.Single().FlowControlContinue);
    }

    [Fact]
    public void SequenceNumberWrapsAfterFifteen_WithoutFinding()
    {
        var length = 6 + 7 * 40;
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(length, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 0, 0)).Advance(1);
        for (var i = 1; i <= 40; i++) b.Frame(Ecu, Cf(i, Bytes(7))).Advance(0.2);
        Assert.Empty(Run(b).Findings);
    }

    // ------------------------------------------------------------------------------ sequence numbers

    [Fact]
    public void WrongSequenceNumber_IsReported_WithFrameEvidence()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 0, 0)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(1);
        b.Frame(Ecu, Cf(3, Bytes(7))).Advance(1);
        var r = Run(b);
        var f = Assert.Single(r.Findings, x => x.RuleId == IsoTpRules.SequenceNumber);
        Assert.Equal(IsoTpFindingSeverity.Error, f.Severity);
        Assert.Contains("expected 2, got 3", f.Message);
        Assert.Contains(3, f.FrameIndices);
    }

    [Fact]
    public void DuplicateConsecutiveFrame_IsASequenceError()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 0, 0)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(1);
        AssertRule(Run(b), IsoTpRules.SequenceNumber);
    }

    // ------------------------------------------------------------------------------ flow control / block size

    [Fact]
    public void ConsecutiveFrameBeforeFlowControl_IsReported()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(1);
        b.Frame(Ecu, Cf(2, Bytes(7))).Advance(1);
        var r = Run(b);
        AssertRule(r, IsoTpRules.ConsecutiveFrameWithoutFlowControl);
        Assert.DoesNotContain(r.Findings, f => f.RuleId == IsoTpRules.SequenceNumber);
    }

    [Fact]
    public void BlockSizeExceeded_IsReportedOnce()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(35, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 2, 0)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(1);
        b.Frame(Ecu, Cf(2, Bytes(7))).Advance(1);
        b.Frame(Ecu, Cf(3, Bytes(7))).Advance(1);
        b.Frame(Ecu, Cf(4, Bytes(7))).Advance(1);
        b.Frame(Ecu, Cf(5, Bytes(1))).Advance(1);
        var r = Run(b);
        AssertRule(r, IsoTpRules.BlockSizeExceeded);
        Assert.Single(r.Findings);
    }

    [Fact]
    public void FlowControlWait_ThenContinue_IsInfoOnly()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(1, 0, 0)).Advance(100);
        b.Frame(Tester, Fc(0, 0, 0)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(1);
        b.Frame(Ecu, Cf(2, Bytes(7))).Advance(1);
        var r = Run(b);
        Assert.Empty(Problems(r));
        AssertRule(r, IsoTpRules.FlowControlWait);
        Assert.Equal(1, r.Statistics.Single().FlowControlWait);
    }

    [Fact]
    public void TooManyWaitFrames_WarnsOnce()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        for (var i = 0; i < 12; i++) b.Frame(Tester, Fc(1, 0, 0)).Advance(100);
        b.Frame(Tester, Fc(0, 0, 0)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(1);
        b.Frame(Ecu, Cf(2, Bytes(7))).Advance(1);
        var r = Run(b, new IsoTpConformanceOptions { MaxWaitFrames = 10 });
        AssertRule(r, IsoTpRules.TooManyWaitFrames);
        AssertRule(r, IsoTpRules.FlowControlWait, 12);
    }

    [Fact]
    public void FlowControlOverflow_IsAnErrorAndTheTransferEnds()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(4000, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(2, 0, 0)).Advance(5000);
        var r = Run(b);
        var f = Assert.Single(r.Findings);
        Assert.Equal(IsoTpRules.FlowControlOverflow, f.RuleId);
        Assert.Equal(IsoTpFindingSeverity.Error, f.Severity);
        Assert.Equal(1, r.Statistics.Single().FlowControlOverflow);
    }

    [Fact]
    public void ConsecutiveFrameAfterOverflow_IsReported()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(100, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(2, 0, 0)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(1);
        var r = Run(b);
        AssertRule(r, IsoTpRules.FlowControlOverflow);
        AssertRule(r, IsoTpRules.FrameAfterOverflow);
    }

    [Fact]
    public void ReservedFlowStatus_IsReported()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(5, 0, 0)).Advance(1);
        AssertRule(Run(b), IsoTpRules.InvalidFlowStatus);
    }

    [Fact]
    public void FlowControlWithoutBsAndStMin_IsMalformed()
    {
        var b = new TraceBuilder().Padding(0, enabled: false);
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, [0x30]).Advance(1);
        AssertRule(Run(b), IsoTpRules.MalformedFlowControl);
    }

    [Fact]
    public void FlowControlWithoutFirstFrame_IsUnexpected()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Pad([0x03, 0x62, 0xF1, 0x90])).Advance(1);
        b.Frame(Ecu, Pad([0x03, 0x62, 0xF1, 0x91])).Advance(1);
        b.Frame(Tester, Fc(0, 0, 0)).Advance(1);
        AssertRule(Run(b), IsoTpRules.UnexpectedFlowControl);
    }

    [Fact]
    public void FlowControlInsideABlock_IsUnexpected()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(35, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 4, 0)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(1);
        b.Frame(Tester, Fc(0, 4, 0)).Advance(1);
        AssertRule(Run(b), IsoTpRules.UnexpectedFlowControl);
    }

    [Fact]
    public void OrphanConsecutiveFrame_IsReported()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Pad([0x03, 0x62, 0xF1, 0x90])).Advance(1);
        b.Frame(Ecu, Pad([0x03, 0x62, 0xF1, 0x91])).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(1);
        AssertRule(Run(b), IsoTpRules.OrphanConsecutiveFrame);
    }

    // ------------------------------------------------------------------------------ STmin

    [Fact]
    public void StMinMillisecondViolation_IsReported()
    {
        // STmin 5 ms announced, frames 1 ms apart.
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(27, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 0, 5)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(1);
        b.Frame(Ecu, Cf(2, Bytes(7))).Advance(1);
        b.Frame(Ecu, Cf(3, Bytes(7))).Advance(1);
        var r = Run(b);
        AssertRule(r, IsoTpRules.StMinViolation, 2);
        Assert.Contains("5000 us", r.Findings.First(f => f.RuleId == IsoTpRules.StMinViolation).Message);
    }

    [Fact]
    public void StMinRespected_NoFinding()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(27, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 0, 5)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(5);
        b.Frame(Ecu, Cf(2, Bytes(7))).Advance(5);
        b.Frame(Ecu, Cf(3, Bytes(7))).Advance(5);
        Assert.Empty(Run(b).Findings);
    }

    [Theory]
    [InlineData(0xF1, 0.1)]
    [InlineData(0xF5, 0.5)]
    [InlineData(0xF9, 0.9)]
    public void MicrosecondStMin_Respected_NoFinding(int raw, double gapMs)
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(27, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 0, raw)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(gapMs);
        b.Frame(Ecu, Cf(2, Bytes(7))).Advance(gapMs);
        b.Frame(Ecu, Cf(3, Bytes(7))).Advance(gapMs);
        Assert.Empty(Run(b).Findings);
    }

    [Theory]
    [InlineData(0xF9, 0.3)]
    [InlineData(0xF5, 0.1)]
    public void MicrosecondStMin_Violated_IsReported(int raw, double gapMs)
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(27, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 0, raw)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(gapMs);
        b.Frame(Ecu, Cf(2, Bytes(7))).Advance(gapMs);
        b.Frame(Ecu, Cf(3, Bytes(7))).Advance(gapMs);
        AssertRule(Run(b), IsoTpRules.StMinViolation, 2);
    }

    [Fact]
    public void StMinToleranceAbsorbsTimestampJitter()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 0, 0xF5)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(0.45); // 450 us against 500 us
        b.Frame(Ecu, Cf(2, Bytes(7))).Advance(1);
        Assert.Empty(Run(b).Findings);
        Assert.Single(Run(b, new IsoTpConformanceOptions { StMinToleranceNanoseconds = 0 }).Findings);
    }

    [Theory]
    [InlineData(0x80)]
    [InlineData(0xF0)]
    [InlineData(0xFA)]
    [InlineData(0xFF)]
    public void ReservedStMin_IsWarned(int raw)
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 0, raw)).Advance(200);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(200);
        b.Frame(Ecu, Cf(2, Bytes(7))).Advance(1);
        var r = Run(b);
        AssertRule(r, IsoTpRules.ReservedStMin);
        // The receiver fallback of 127 ms is respected by the 200 ms spacing.
        AssertRule(r, IsoTpRules.StMinViolation, 0);
    }

    [Fact]
    public void FirstConsecutiveFrameAfterFlowControl_IsNotSubjectToStMin()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 0, 50)).Advance(0.2);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(50);
        b.Frame(Ecu, Cf(2, Bytes(7))).Advance(1);
        Assert.Empty(Run(b).Findings);
    }

    // ------------------------------------------------------------------------------ timeouts

    [Fact]
    public void LateFlowControl_IsNBsTimeout()
    {
        var r = Run(Message20(new TraceBuilder(), fcDelay: 1500));
        var f = Assert.Single(r.Findings, x => x.RuleId == IsoTpRules.NBsTimeout);
        Assert.Contains("1500", f.Message);
        Assert.Equal(1_500_000_000L, r.Statistics.Single().MaxFlowControlLatencyNanoseconds);
    }

    [Fact]
    public void FlowControlWithinNBs_IsFine()
    {
        Assert.Empty(Run(Message20(new TraceBuilder(), fcDelay: 900)).Findings);
    }

    [Fact]
    public void NBsTimeoutIsAdjustableByOptions()
    {
        var b = Message20(new TraceBuilder(), fcDelay: 80);
        AssertRule(Run(b, new IsoTpConformanceOptions { NBsNanoseconds = 50_000_000 }), IsoTpRules.NBsTimeout);
    }

    [Fact]
    public void MissingFlowControl_WhenTheSenderGivesUp_IsNBsTimeout()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(2500);
        b.Frame(Ecu, Pad([0x03, 0x62, 0xF1, 0x90])).Advance(1);
        AssertRule(Run(b), IsoTpRules.NBsTimeout);
    }

    [Fact]
    public void SilentConsecutiveFrames_AreNCrTimeout()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 0, 0)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(1800);
        b.Frame(Ecu, Cf(2, Bytes(7))).Advance(1);
        AssertRule(Run(b), IsoTpRules.NCrTimeout);
    }

    [Fact]
    public void BlockEnd_FlowControlWaitIsNotAnNCrTimeout()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(35, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 1, 0)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(700);
        b.Frame(Tester, Fc(0, 1, 0)).Advance(1);
        b.Frame(Ecu, Cf(2, Bytes(7))).Advance(700);
        b.Frame(Tester, Fc(0, 1, 0)).Advance(1);
        b.Frame(Ecu, Cf(3, Bytes(7))).Advance(700);
        b.Frame(Tester, Fc(0, 1, 0)).Advance(1);
        b.Frame(Ecu, Cf(4, Bytes(7))).Advance(700);
        b.Frame(Tester, Fc(0, 1, 0)).Advance(1);
        b.Frame(Ecu, Cf(5, Bytes(1))).Advance(1);
        Assert.Empty(Run(b).Findings);
    }

    [Fact]
    public void AbandonedTransfer_ReplacedByNewMessageAfterTimeout_IsNCr()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 0, 0)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(3000);
        b.Frame(Ecu, Pad([0x03, 0x62, 0xF1, 0x90])).Advance(1);
        var r = Run(b);
        AssertRule(r, IsoTpRules.NCrTimeout);
        AssertRule(r, IsoTpRules.TransferInterrupted, 0);
    }

    [Fact]
    public void TraceEndingMidTransfer_IsInfoNotAViolation()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 0, 0)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(1);
        var r = Run(b);
        var f = Assert.Single(r.Findings);
        Assert.Equal(IsoTpRules.TruncatedTransfer, f.RuleId);
        Assert.Equal(IsoTpFindingSeverity.Info, f.Severity);
    }

    [Fact]
    public void TraceEndingLongAfterLastFrame_IsNCr()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 0, 0)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(5000);
        b.Frame(0x123, [1, 2, 3, 4, 5, 6, 7, 8]);
        AssertRule(Run(b), IsoTpRules.NCrTimeout);
    }

    [Fact]
    public void TraceEndingWithoutFlowControlAfterNBs_IsNBs()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(2000);
        b.Frame(0x123, [1, 2, 3, 4, 5, 6, 7, 8]);
        AssertRule(Run(b), IsoTpRules.NBsTimeout);
    }

    // ------------------------------------------------------------------------------ interruption

    [Fact]
    public void NewFirstFrameDuringTransfer_IsInterruption()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 0, 0)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(1);
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        AssertRule(Run(b), IsoTpRules.TransferInterrupted);
    }

    [Fact]
    public void SingleFrameDuringTransfer_IsInterruption()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 0, 0)).Advance(1);
        b.Frame(Ecu, Pad([0x03, 0x62, 0xF1, 0x90])).Advance(1);
        AssertRule(Run(b), IsoTpRules.TransferInterrupted);
    }

    // ------------------------------------------------------------------------------ frame shape

    [Fact]
    public void ShortConsecutiveFrameMidTransfer_IsWarned()
    {
        var b = new TraceBuilder().Padding(0, enabled: false);
        b.Frame(Ecu, Ff(21, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Fc(0, 0, 0)).Advance(1);
        b.Frame(Ecu, [0x21, 1, 2, 3, 4, 5]).Advance(1);
        b.Frame(Ecu, [0x22, 1, 2, 3, 4, 5, 6, 7]).Advance(1);
        b.Frame(Ecu, [0x23, 1, 2, 3]).Advance(1);
        AssertRule(Run(b), IsoTpRules.ShortConsecutiveFrame);
    }

    [Fact]
    public void ShorterLastConsecutiveFrame_IsFine()
    {
        var b = new TraceBuilder().Padding(0, enabled: false);
        b.Frame(Ecu, Ff(17, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, [0x30, 0, 0]).Advance(1);
        b.Frame(Ecu, [0x21, 1, 2, 3, 4, 5, 6, 7]).Advance(1);
        b.Frame(Ecu, [0x22, 1, 2, 3, 4]).Advance(1);
        Assert.Empty(Run(b).Findings);
    }

    [Fact]
    public void ClassicFirstFrameShorterThanEight_IsMalformed()
    {
        var b = new TraceBuilder().Padding(0, enabled: false);
        b.Frame(Ecu, [0x10, 20, 0x62, 1, 2]).Advance(1);
        AssertRule(Run(b), IsoTpRules.MalformedFrame);
    }

    [Fact]
    public void FirstFrameThatFitsInOneFrame_IsMalformed()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(5, 0x62, 1, 2, 3, 4)).Advance(1);
        AssertRule(Run(b), IsoTpRules.MalformedFrame);
    }

    [Fact]
    public void TruncatedSingleFrame_IsReported()
    {
        var b = new TraceBuilder().Padding(0, enabled: false);
        b.Frame(Ecu, [0x06, 0x62, 0xF1]).Advance(1);
        AssertRule(Run(b), IsoTpRules.TruncatedSingleFrame);
    }

    // ------------------------------------------------------------------------------ padding

    [Fact]
    public void ConsistentPadding_NoFinding()
    {
        var b = new TraceBuilder();
        b.UdsExchange(Tester, Ecu, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 1, 2, 3]);
        b.UdsExchange(Tester, Ecu, [0x3E, 0x00], [0x7E, 0x00]);
        Assert.Empty(Run(b).Findings);
    }

    [Fact]
    public void MixedPaddedAndUnpaddedFrames_AreWarned()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Pad([0x03, 0x62, 0xF1, 0x90])).Advance(5);
        b.Frame(Ecu, [0x03, 0x62, 0xF1, 0x91]).Advance(5);
        b.Frame(Ecu, Pad([0x03, 0x62, 0xF1, 0x92])).Advance(5);
        var f = Assert.Single(Run(b).Findings);
        Assert.Equal(IsoTpRules.InconsistentPadding, f.RuleId);
        Assert.Equal(2, f.FrameIndices.Count);
    }

    [Fact]
    public void ChangingPaddingByte_IsWarned()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Pad([0x03, 0x62, 0xF1, 0x90], 0xAA)).Advance(5);
        b.Frame(Ecu, Pad([0x03, 0x62, 0xF1, 0x91], 0x55)).Advance(5);
        var f = Assert.Single(Run(b).Findings);
        Assert.Equal(IsoTpRules.PaddingByteChanges, f.RuleId);
        Assert.Contains("0xAA", f.Message);
        Assert.Contains("0x55", f.Message);
    }

    [Fact]
    public void PaddingChecksCanBeDisabled()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Pad([0x03, 0x62, 0xF1, 0x90], 0xAA)).Advance(5);
        b.Frame(Ecu, [0x03, 0x62, 0xF1, 0x91]).Advance(5);
        Assert.Empty(Run(b, new IsoTpConformanceOptions { CheckPadding = false }).Findings);
    }

    [Fact]
    public void FlowControlPaddingIsTrackedPerSenderIdentifier()
    {
        var b = new TraceBuilder();
        // Data frames padded with 0x55, flow control padded with 0xCC: each identifier is consistent.
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Tester, Pad([0x30, 0, 0], 0xCC)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(1);
        b.Frame(Ecu, Cf(2, Bytes(7))).Advance(1);
        Assert.Empty(Run(b).Findings);
    }

    // ------------------------------------------------------------------------------ CAN FD

    private static byte[] FdPad(byte[] data, int dlc, byte filler = 0xCC)
    {
        var r = new byte[dlc];
        Array.Fill(r, filler);
        data.CopyTo(r, 0);
        return r;
    }

    [Fact]
    public void FdEscapeSingleFrame_IsConformant()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, FdPad([0x00, 20, .. Bytes(20, 0x62)], 24), fd: true).Advance(1);
        var r = Run(b);
        Assert.Empty(r.Findings);
        Assert.Equal(20, r.Statistics.Single().PayloadBytes);
    }

    [Fact]
    public void FdSingleFrameWithFourBitLengthInLongFrame_IsWarned()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, FdPad([0x05, 0x62, 1, 2, 3, 4], 12), fd: true).Advance(1);
        AssertRule(Run(b), IsoTpRules.SingleFrameEncoding);
    }

    [Fact]
    public void FdEscapeSingleFrameInEightByteFrame_IsWarned()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, [0x00, 4, 0x62, 1, 2, 3, 4, 5], fd: true).Advance(1);
        AssertRule(Run(b), IsoTpRules.SingleFrameEncoding);
    }

    [Fact]
    public void ClassicEscapeSingleFrame_IsAnError()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, [0x00, 4, 0x62, 1, 2, 3, 4, 5]).Advance(1);
        var f = Assert.Single(Run(b).Findings);
        Assert.Equal(IsoTpRules.SingleFrameEncoding, f.RuleId);
        Assert.Equal(IsoTpFindingSeverity.Error, f.Severity);
    }

    [Fact]
    public void FdEscapeSingleFrameWithTooLargeLength_IsTruncated()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, FdPad([0x00, 40, 0x62], 12), fd: true).Advance(1);
        AssertRule(Run(b), IsoTpRules.TruncatedSingleFrame);
    }

    [Fact]
    public void FdEscapeSingleFrameWithZeroLength_IsAnError()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, FdPad([0x00, 0, 0x62], 12), fd: true).Advance(1);
        AssertRule(Run(b), IsoTpRules.SingleFrameEncoding);
    }

    [Fact]
    public void FdLargeTransferWithEscapeFirstFrame_IsConformant()
    {
        const int total = 5000;
        var b = new TraceBuilder();
        // FF: 0x10 0x00 <32-bit length> then 58 data bytes in a 64-byte frame.
        b.Frame(Ecu, [0x10, 0x00, 0, 0, (byte)(total >> 8), unchecked((byte)total), 0x62, .. Bytes(57)], fd: true).Advance(1);
        b.Frame(Tester, FdPad([0x30, 0, 0], 8, 0xCC), fd: true).Advance(1);
        var sent = 58;
        var sn = 1;
        while (sent < total)
        {
            var take = Math.Min(63, total - sent);
            b.Frame(Ecu, FdPad([(byte)(0x20 | (sn & 0xF)), .. Bytes(take)], 64), fd: true).Advance(0.5);
            sent += take;
            sn++;
        }
        var r = Run(b);
        Assert.Empty(Problems(r));
        Assert.Equal(1, r.Statistics.Single(s => s.Identifier == Ecu).CompletedMultiFrameMessages);
        Assert.Equal(total, r.Statistics.Single(s => s.Identifier == Ecu).PayloadBytes);
    }

    [Fact]
    public void FdEscapeFirstFrame_ForShortLength_IsWarned()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, [0x10, 0x00, 0, 0, 0x01, 0x00, 0x62, .. Bytes(57)], fd: true).Advance(1);
        AssertRule(Run(b), IsoTpRules.FirstFrameLengthEncoding);
    }

    [Fact]
    public void EscapeFirstFrame_WithZeroOrHugeLength_IsMalformed()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, [0x10, 0x00, 0, 0, 0, 0, 0x62, 1], fd: false).Advance(1);
        b.Frame(Ecu, [0x10, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0x62, 1]).Advance(1);
        AssertRule(Run(b), IsoTpRules.MalformedFrame, 2);
    }

    [Fact]
    public void FdFrameWithInvalidDlc_IsReported()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, FdPad([0x00, 5, 0x62], 10), fd: true).Advance(1);
        AssertRule(Run(b), IsoTpRules.MalformedFrame);
    }

    // ------------------------------------------------------------------------------ addressing

    [Fact]
    public void ExtendedAddressing_ConformantTransfer_WithPrefixOption()
    {
        var b = new TraceBuilder();
        b.Frame(0x6A1, Pad([0xF1, 0x10, 20, 0x62, 1, 2, 3, 4])).Advance(1);
        b.Frame(0x6A2, Pad([0xE0, 0x30, 0, 2])).Advance(2);
        b.Frame(0x6A1, Pad([0xF1, 0x21, 1, 2, 3, 4, 5, 6])).Advance(2);
        b.Frame(0x6A1, Pad([0xF1, 0x22, 1, 2, 3, 4, 5, 6])).Advance(2);
        b.Frame(0x6A1, Pad([0xF1, 0x23, 1, 2, 3, 4, 5, 6])).Advance(2);
        var r = Run(b, new IsoTpConformanceOptions
        {
            AddressingPrefixBytes = 1,
            IsIsoTpIdentifier = (_, _, _) => true
        });
        Assert.Empty(r.Findings);
        Assert.Equal(1, r.Statistics.Single(s => s.Identifier == 0x6A1).CompletedMultiFrameMessages);
    }

    [Fact]
    public void ExtendedAddressing_StMinViolationIsDetected_WithPerKeyPrefix()
    {
        var b = new TraceBuilder();
        b.Frame(0x6A1, Pad([0xF1, 0x10, 20, 0x62, 1, 2, 3, 4])).Advance(1);
        b.Frame(0x6A2, Pad([0xE0, 0x30, 0, 10])).Advance(2);
        b.Frame(0x6A1, Pad([0xF1, 0x21, 1, 2, 3, 4, 5, 6])).Advance(1);
        b.Frame(0x6A1, Pad([0xF1, 0x22, 1, 2, 3, 4, 5, 6])).Advance(1);
        b.Frame(0x6A1, Pad([0xF1, 0x23, 1, 2, 3, 4, 5, 6])).Advance(1);
        var r = Run(b, new IsoTpConformanceOptions
        {
            PrefixByKey = new Dictionary<(int, uint, bool), int> { [(0, 0x6A1, false)] = 1, [(0, 0x6A2, false)] = 1 },
            IsIsoTpIdentifier = (_, _, _) => true
        });
        AssertRule(r, IsoTpRules.StMinViolation, 2);
    }

    [Fact]
    public void NormalFixedAddressing_PairsFlowControlBySwappedAddresses()
    {
        // Two ECUs transfer at the same time; each flow control must reach the right sender.
        const uint toA = 0x18DA10F1, fromA = 0x18DAF110;
        const uint toB = 0x18DA20F1, fromB = 0x18DAF120;
        var b = new TraceBuilder();
        b.Frame(fromA, Ff(20, 0x62, 1, 2, 3, 4, 5), extended: true).Advance(0.2);
        b.Frame(fromB, Ff(20, 0x62, 1, 2, 3, 4, 5), extended: true).Advance(0.2);
        b.Frame(toB, Fc(0, 0, 20), extended: true).Advance(0.2);
        b.Frame(toA, Fc(0, 0, 1), extended: true).Advance(1);
        b.Frame(fromA, Cf(1, Bytes(7)), extended: true).Advance(1);
        b.Frame(fromB, Cf(1, Bytes(7)), extended: true).Advance(19);
        b.Frame(fromA, Cf(2, Bytes(7)), extended: true).Advance(1);
        b.Frame(fromB, Cf(2, Bytes(7)), extended: true).Advance(20);
        var r = Run(b);
        Assert.Empty(Problems(r));
        Assert.Equal(toA, r.Statistics.Single(s => s.Identifier == fromA).FlowControlIdentifier);
        Assert.Equal(toB, r.Statistics.Single(s => s.Identifier == fromB).FlowControlIdentifier);
        Assert.Contains((byte)20, r.Statistics.Single(s => s.Identifier == fromB).StMinValues);
    }

    [Fact]
    public void NormalFixedAddressing_StMinViolationAttributedToTheRightSender()
    {
        const uint toA = 0x18DA10F1, fromA = 0x18DAF110;
        const uint toB = 0x18DA20F1, fromB = 0x18DAF120;
        var b = new TraceBuilder();
        b.Frame(fromA, Ff(20, 0x62, 1, 2, 3, 4, 5), extended: true).Advance(0.2);
        b.Frame(fromB, Ff(20, 0x62, 1, 2, 3, 4, 5), extended: true).Advance(0.2);
        b.Frame(toB, Fc(0, 0, 20), extended: true).Advance(0.2);
        b.Frame(toA, Fc(0, 0, 1), extended: true).Advance(1);
        b.Frame(fromB, Cf(1, Bytes(7)), extended: true).Advance(1);
        b.Frame(fromB, Cf(2, Bytes(7)), extended: true).Advance(1);
        b.Frame(fromA, Cf(1, Bytes(7)), extended: true).Advance(2);
        b.Frame(fromA, Cf(2, Bytes(7)), extended: true).Advance(2);
        var f = Assert.Single(Problems(Run(b)));
        Assert.Equal(IsoTpRules.StMinViolation, f.RuleId);
        Assert.Equal(fromB, f.Identifier);
    }

    // ------------------------------------------------------------------------------ isolation / scoping

    [Fact]
    public void InterleavedChannels_AreAnalysedIndependently()
    {
        var b = new TraceBuilder();
        b.OnChannel(0).Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(0.1);
        b.OnChannel(1).Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(0.1);
        b.OnChannel(0).Frame(Tester, Fc(0, 0, 0)).Advance(0.1);
        b.OnChannel(1).Frame(Tester, Fc(0, 0, 0)).Advance(0.1);
        b.OnChannel(0).Frame(Ecu, Cf(1, Bytes(7))).Advance(0.1);
        b.OnChannel(1).Frame(Ecu, Cf(1, Bytes(7))).Advance(0.1);
        b.OnChannel(0).Frame(Ecu, Cf(2, Bytes(7))).Advance(0.1);
        b.OnChannel(1).Frame(Ecu, Cf(3, Bytes(7))).Advance(0.1); // sequence error only on channel 1
        var r = Run(b);
        var f = Assert.Single(r.Findings);
        Assert.Equal(1, f.Channel);
        Assert.Equal(2, r.Statistics.Count);
        Assert.Equal(1, r.Statistics.Single(s => s.Channel == 0).CompletedMultiFrameMessages);
        Assert.Equal(0, r.Statistics.Single(s => s.Channel == 1).CompletedMultiFrameMessages);
    }

    [Fact]
    public void FlowControlOnAnotherChannel_DoesNotAnswerTheTransfer()
    {
        var b = new TraceBuilder();
        b.OnChannel(0).Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.OnChannel(1).Frame(Tester, Fc(0, 0, 0)).Advance(1);
        b.OnChannel(0).Frame(Ecu, Cf(1, Bytes(7))).Advance(1);
        var r = Run(b);
        AssertRule(r, IsoTpRules.UnexpectedFlowControl);
        AssertRule(r, IsoTpRules.ConsecutiveFrameWithoutFlowControl);
    }

    [Fact]
    public void CyclicSignalFrames_AreNotTreatedAsIsoTp()
    {
        var b = new TraceBuilder();
        // High nibbles 1/2/3 in the first byte look like FF/CF/FC but the identifier carries signals.
        for (var i = 0; i < 50; i++)
        {
            b.Frame(0x123, [(byte)(0x10 + i % 3 * 0x10), (byte)i, 0, 0, 0, 0, 0, 0]).Advance(10);
            b.Frame(0x321, [0x21, (byte)i, 9, 9, 9, 9, 9, 9]).Advance(10);
        }
        var r = Run(b);
        Assert.Empty(r.Findings);
        Assert.Empty(r.Statistics);
    }

    [Fact]
    public void LearnedIdentifier_OutsideDiagnosticRange_IsAnalysed()
    {
        var b = new TraceBuilder();
        b.Frame(0x3A0, Pad([0x03, 0x22, 0xF1, 0x90])).Advance(5);
        b.Frame(0x3A0, Pad([0x03, 0x22, 0xF1, 0x91])).Advance(5);
        b.Frame(0x3A0, Ff(20, 0x2E, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(0x3A1, Fc(0, 0, 0)).Advance(1);
        b.Frame(0x3A0, Cf(1, Bytes(7))).Advance(1);
        b.Frame(0x3A0, Cf(3, Bytes(7))).Advance(1);
        AssertRule(Run(b), IsoTpRules.SequenceNumber);
    }

    [Fact]
    public void RemoteAndErrorFramesAreIgnored()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.ErrorFrame();
        b.Advance(1).Frame(Tester, Fc(0, 0, 0)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(1);
        b.Frame(Ecu, Cf(2, Bytes(7))).Advance(1);
        Assert.Empty(Run(b).Findings);
    }

    [Fact]
    public void SourceAt_KeepsRecordingsApart()
    {
        // FF in recording 0 and CF in recording 1 on the same identifiers must not be joined.
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(20, 0x62, 1, 2, 3, 4, 5)).Advance(1);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(1);
        var frames = b.ToFrames();
        var r = IsoTpConformanceAnalyzer.Analyze(frames, new IsoTpConformanceOptions { SourceAt = i => i });
        AssertRule(r, IsoTpRules.OrphanConsecutiveFrame);
    }

    // ------------------------------------------------------------------------------ misc

    [Fact]
    public void Statistics_CollectBlockSizesStMinAndGaps()
    {
        var b = new TraceBuilder();
        b.Frame(Ecu, Ff(35, 0x62, 1, 2, 3, 4, 5)).Advance(0.5);
        b.Frame(Tester, Fc(0, 2, 2)).Advance(2);
        b.Frame(Ecu, Cf(1, Bytes(7))).Advance(2);
        b.Frame(Ecu, Cf(2, Bytes(7))).Advance(0.5);
        b.Frame(Tester, Fc(0, 4, 0xF3)).Advance(1);
        b.Frame(Ecu, Cf(3, Bytes(7))).Advance(0.3);
        b.Frame(Ecu, Cf(4, Bytes(7))).Advance(0.3);
        b.Frame(Ecu, Cf(5, Bytes(1))).Advance(1);
        var s = Run(b).Statistics.Single(x => x.Identifier == Ecu);
        Assert.Equal([2, 4], s.BlockSizes);
        Assert.Equal([(byte)2, (byte)0xF3], s.StMinValues);
        Assert.Equal(2, s.FlowControlContinue);
        Assert.Equal(300_000L, s.MinConsecutiveGapNanoseconds);
        Assert.Equal(2_000_000L, s.MaxConsecutiveGapNanoseconds);
        Assert.Equal(500_000L, s.MaxFlowControlLatencyNanoseconds);
    }

    [Fact]
    public void Findings_AreOrderedByTime_AndDeterministic()
    {
        var b = Message20(new TraceBuilder(), fcDelay: 1500);
        Message20(b.Advance(10), stMin: 50, id: 0x7E9);
        var a = Run(b);
        var c = Run(b);
        Assert.Equal(a.Findings.Select(f => (f.RuleId, f.TimestampNanoseconds)),
            c.Findings.Select(f => (f.RuleId, f.TimestampNanoseconds)));
        Assert.True(a.Findings.Zip(a.Findings.Skip(1)).All(p => p.First.TimestampNanoseconds <= p.Second.TimestampNanoseconds));
    }

    [Fact]
    public void Cancellation_IsHonoured()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var frames = Message20(new TraceBuilder()).ToFrames();
        Assert.Throws<OperationCanceledException>(() =>
            IsoTpConformanceAnalyzer.Analyze(frames, null, cts.Token));
    }

    [Fact]
    public void EmptyTraceAndInvalidPrefix()
    {
        var r = IsoTpConformanceAnalyzer.Analyze([]);
        Assert.Empty(r.Findings);
        Assert.Empty(r.Statistics);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            IsoTpConformanceAnalyzer.Analyze([], new IsoTpConformanceOptions { AddressingPrefixBytes = 2 }));
    }

    [Fact]
    public void TruncatedAndGarbageFrames_NeverThrow()
    {
        var rng = new Random(1234);
        var b = new TraceBuilder().Padding(0, enabled: false);
        for (var i = 0; i < 3000; i++)
        {
            var len = rng.Next(0, 9);
            var data = new byte[len];
            rng.NextBytes(data);
            if (len > 0 && rng.Next(3) == 0) data[0] = (byte)(rng.Next(4) << 4 | rng.Next(16));
            b.Frame(rng.Next(2) == 0 ? Ecu : Tester, data, fd: false).Advance(rng.NextDouble() * 20);
        }
        var r = Run(b);
        Assert.NotNull(r);
    }

    // ------------------------------------------------------------------------------ IsoTpTiming

    [Theory]
    [InlineData(0x00, 0L)]
    [InlineData(0x01, 1_000_000L)]
    [InlineData(0x7F, 127_000_000L)]
    [InlineData(0xF1, 100_000L)]
    [InlineData(0xF9, 900_000L)]
    public void StMinDecoding_DefinedValues(int raw, long ns)
    {
        Assert.Equal(ns, IsoTpTiming.DecodeStMinNanoseconds((byte)raw, out var reserved));
        Assert.False(reserved);
    }

    [Theory]
    [InlineData(0x80)]
    [InlineData(0xF0)]
    [InlineData(0xFA)]
    [InlineData(0xFF)]
    public void StMinDecoding_ReservedValuesFallBackTo127Ms(int raw)
    {
        Assert.Equal(127_000_000L, IsoTpTiming.DecodeStMinNanoseconds((byte)raw, out var reserved));
        Assert.True(reserved);
    }

    [Fact]
    public void StMinFormatting_IsReadable()
    {
        Assert.Equal("20 ms", IsoTpTiming.FormatStMin(20));
        Assert.Equal("300 us", IsoTpTiming.FormatStMin(0xF3));
        Assert.Contains("reserved", IsoTpTiming.FormatStMin(0x90));
        Assert.Equal("Wait", IsoTpTiming.FlowStatusName(1));
        Assert.Contains("invalid", IsoTpTiming.FlowStatusName(7));
        Assert.True(IsoTpTiming.IsValidCanFdLength(64));
        Assert.False(IsoTpTiming.IsValidCanFdLength(10));
    }

    [Fact]
    public void CyclicSignalFramesThatSometimesResembleARequestAreNotTransportFrames()
    {
        // 0x100 carries a counting signal: now and then its first bytes read like "2 bytes, service 0x10".
        var b = new TraceBuilder();
        for (var i = 0; i < 400; i++)
            b.Frame(0x100, [(byte)(i * 7), (byte)(i % 40), (byte)i, 0, 0, 0, 0, 0]).Advance(10);
        var report = IsoTpConformanceAnalyzer.Analyze(b.ToFrames());
        Assert.Empty(report.Findings);
    }
}
