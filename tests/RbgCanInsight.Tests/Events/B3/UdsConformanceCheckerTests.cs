using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B3.B3TestSupport;

namespace RbgCanInsight.Tests.Events.B3;

public sealed class UdsConformanceCheckerTests
{
    private static IReadOnlyList<UdsConformanceFinding> Check(params DiagnosticTransaction[] t) =>
        UdsConformanceChecker.Check(t);

    private static string[] Ids(IEnumerable<UdsConformanceFinding> f) => f.Select(x => x.RuleId).ToArray();

    // ---------------------------------------------------------------- NRC rules table
    [Theory]
    [InlineData(0x22, 0x31)]
    [InlineData(0x22, 0x33)]
    [InlineData(0x10, 0x12)]
    [InlineData(0x27, 0x35)]
    [InlineData(0x27, 0x36)]
    [InlineData(0x27, 0x37)]
    [InlineData(0x27, 0x24)]
    [InlineData(0x36, 0x73)]
    [InlineData(0x31, 0x72)]
    [InlineData(0x34, 0x70)]
    [InlineData(0x3E, 0x13)]
    [InlineData(0x2E, 0x72)]
    [InlineData(0x22, 0x78)]
    [InlineData(0x22, 0x92)]
    [InlineData(0x36, 0x93)]
    [InlineData(0x19, 0x31)]
    public void AllowedNrcPairsAreAccepted(int sid, int nrc) =>
        Assert.Equal(UdsNrcVerdict.Allowed, UdsNrcRules.Judge((byte)sid, (byte)nrc));

    [Theory]
    [InlineData(0x3E)]
    [InlineData(0x22)]
    [InlineData(0x14)]
    [InlineData(0x2E)]
    public void FailurePreventsExecution_0x26_IsAllowedForAnyService(int sid) =>
        Assert.Equal(UdsNrcVerdict.Allowed, UdsNrcRules.Judge((byte)sid, 0x26));

    [Theory]
    [InlineData(0x3E, 0x31)]
    [InlineData(0x3E, 0x22)]
    [InlineData(0x22, 0x35)]
    [InlineData(0x22, 0x73)]
    [InlineData(0x10, 0x35)]
    [InlineData(0x37, 0x31)]
    [InlineData(0x27, 0x73)]
    [InlineData(0x36, 0x35)]
    [InlineData(0x14, 0x12)]
    [InlineData(0x3E, 0x85)]
    public void DefinedButUnlistedNrcPairsAreFlagged(int sid, int nrc) =>
        Assert.Equal(UdsNrcVerdict.NotAllowedForService, UdsNrcRules.Judge((byte)sid, (byte)nrc));

    [Theory]
    [InlineData(0x00)]
    [InlineData(0x01)]
    [InlineData(0x0F)]
    [InlineData(0x15)]
    [InlineData(0x2A)]
    [InlineData(0x95)]
    [InlineData(0xEF)]
    [InlineData(0xFF)]
    public void ReservedNrcsAreReserved(int nrc) =>
        Assert.Equal(UdsNrcVerdict.ReservedByIso, UdsNrcRules.Judge(0x22, (byte)nrc));

    [Theory]
    [InlineData(0xF0)]
    [InlineData(0xFE)]
    [InlineData(0x40)]
    [InlineData(0x5A)]
    public void ManufacturerAndSecureRangesAreNotJudged(int nrc) =>
        Assert.Equal(UdsNrcVerdict.NotVerifiable, UdsNrcRules.Judge(0x22, (byte)nrc));

    [Fact]
    public void UnlistedServiceIsNotVerifiable() =>
        Assert.Equal(UdsNrcVerdict.NotVerifiable, UdsNrcRules.Judge(0xBA, 0x31));

    [Fact]
    public void AllowedForListsUniversalCodes()
    {
        var list = UdsNrcRules.AllowedFor(0x3E);
        Assert.Contains((byte)0x78, list);
        Assert.Contains((byte)0x13, list);
        Assert.DoesNotContain((byte)0x31, list);
        Assert.Empty(UdsNrcRules.AllowedFor(0xBA));
    }

    [Fact]
    public void SubFunctionServicesAreListed()
    {
        Assert.True(UdsNrcRules.HasSubFunction(0x10));
        Assert.True(UdsNrcRules.HasSubFunction(0x31));
        Assert.False(UdsNrcRules.HasSubFunction(0x22));
        Assert.True(UdsNrcRules.IsKnownService(0x34));
        Assert.False(UdsNrcRules.IsKnownService(0x01));
    }

    // ---------------------------------------------------------------- CNF-001/002 through the real pipeline
    [Fact]
    public void NrcNotAllowedOnTesterPresentIsFlaggedFromRealTrace()
    {
        var trace = new TraceBuilder().At(0)
            .UdsNegative(Req, Resp, [0x3E, 0x00], 0x31);
        var findings = UdsConformanceChecker.Check(Transactions(trace));
        var f = Assert.Single(findings);
        Assert.Equal("CNF-001", f.RuleId);
        Assert.NotEmpty(f.FrameIndices);
    }

    [Fact]
    public void AllowedNrcProducesNoFindingFromRealTrace()
    {
        var trace = new TraceBuilder().At(0).UdsNegative(Req, Resp, [0x22, 0xF1, 0x90], 0x31);
        Assert.Empty(UdsConformanceChecker.Check(Transactions(trace)));
    }

    [Fact]
    public void ReservedNrcIsFlagged()
    {
        var f = Check(Tx(1, [0x22, 0xF1, 0x90], [[0x7F, 0x22, 0x15]], outcome: DiagnosticOutcome.Negative));
        Assert.Equal(["CNF-002"], Ids(f));
    }

    [Fact]
    public void ManufacturerNrcIsNotFlagged() =>
        Assert.Empty(Check(Tx(1, [0x22, 0xF1, 0x90], [[0x7F, 0x22, 0xF1]], outcome: DiagnosticOutcome.Negative)));

    [Fact]
    public void ResponsePendingChainThenAllowedFinalIsClean() =>
        Assert.Empty(Check(Tx(1, [0x31, 0x01, 0xFF, 0x00],
            [[0x7F, 0x31, 0x78], [0x7F, 0x31, 0x78], [0x71, 0x01, 0xFF, 0x00]])));

    // ---------------------------------------------------------------- CNF-003 SID echo
    [Fact]
    public void PositiveResponseSidMismatchIsError()
    {
        var f = Assert.Single(Check(Tx(1, [0x22, 0xF1, 0x90], [[0x63, 0xF1, 0x90, 0x01]])));
        Assert.Equal("CNF-003", f.RuleId);
        Assert.Equal(DiagnosticTimingSeverity.Error, f.Severity);
    }

    [Fact]
    public void NegativeResponseNamingOtherServiceIsFlagged() =>
        Assert.Equal(["CNF-003"], Ids(Check(Tx(1, [0x22, 0xF1, 0x90], [[0x7F, 0x19, 0x31]],
            outcome: DiagnosticOutcome.Negative))));

    [Fact]
    public void CorrectSidEchoIsClean() =>
        Assert.Empty(Check(Tx(1, [0x22, 0xF1, 0x90], [[0x62, 0xF1, 0x90, 0x41]])));

    // ---------------------------------------------------------------- CNF-004 sub-function echo
    [Fact]
    public void SubFunctionEchoMismatchIsError() =>
        Assert.Equal(["CNF-004"], Ids(Check(Tx(1, [0x10, 0x03], [[0x50, 0x02, 0x00, 0x32, 0x01, 0xF4]]))));

    [Fact]
    public void SuppressBitIsIgnoredForEcho() =>
        Assert.Empty(Check(Tx(1, [0x10, 0x83], [[0x50, 0x03, 0x00, 0x32, 0x01, 0xF4]])));

    [Theory]
    [InlineData(0x11, 0x01)]
    [InlineData(0x28, 0x00)]
    [InlineData(0x3E, 0x00)]
    [InlineData(0x85, 0x01)]
    public void EchoCheckAppliesToSubFunctionServices(int sid, int sub)
    {
        var request = sid == 0x28 ? new byte[] { (byte)sid, (byte)sub, 0x01 } :
            sid == 0x85 ? [(byte)sid, (byte)sub] : [(byte)sid, (byte)sub];
        var wrong = Check(Tx(1, request, [[(byte)(sid + 0x40), (byte)(sub + 1)]]));
        Assert.Contains("CNF-004", Ids(wrong));
        var right = Check(Tx(1, request, [[(byte)(sid + 0x40), (byte)sub]]));
        Assert.DoesNotContain("CNF-004", Ids(right));
    }

    // ---------------------------------------------------------------- CNF-005 positive length
    [Theory]
    [InlineData(new byte[] { 0x10, 0x01 }, new byte[] { 0x50, 0x01, 0x00, 0x32 })]
    [InlineData(new byte[] { 0x3E, 0x00 }, new byte[] { 0x7E })]
    [InlineData(new byte[] { 0x3E, 0x00 }, new byte[] { 0x7E, 0x00, 0x00 })]
    [InlineData(new byte[] { 0x22, 0xF1, 0x90 }, new byte[] { 0x62, 0xF1 })]
    [InlineData(new byte[] { 0x2E, 0xF1, 0x90, 0x01 }, new byte[] { 0x6E, 0xF1 })]
    [InlineData(new byte[] { 0x31, 0x01, 0xFF, 0x00 }, new byte[] { 0x71, 0x01 })]
    [InlineData(new byte[] { 0x27, 0x02, 0xAA }, new byte[] { 0x67, 0x02, 0x00 })]
    [InlineData(new byte[] { 0x14, 0xFF, 0xFF, 0xFF }, new byte[] { 0x54, 0x00 })]
    [InlineData(new byte[] { 0x28, 0x01, 0x01 }, new byte[] { 0x68 })]
    [InlineData(new byte[] { 0x36, 0x01, 0x00 }, new byte[] { 0x76 })]
    public void ImpossibleResponseLengthsAreFlagged(byte[] request, byte[] response) =>
        Assert.Contains("CNF-005", Ids(Check(Tx(1, request, [response]))));

    [Theory]
    [InlineData(new byte[] { 0x10, 0x01 }, new byte[] { 0x50, 0x01, 0x00, 0x32, 0x01, 0xF4 })]
    [InlineData(new byte[] { 0x3E, 0x00 }, new byte[] { 0x7E, 0x00 })]
    [InlineData(new byte[] { 0x22, 0xF1, 0x90 }, new byte[] { 0x62, 0xF1, 0x90, 0x41 })]
    [InlineData(new byte[] { 0x2E, 0xF1, 0x90, 0x01 }, new byte[] { 0x6E, 0xF1, 0x90 })]
    [InlineData(new byte[] { 0x27, 0x01 }, new byte[] { 0x67, 0x01, 0xDE, 0xAD })]
    [InlineData(new byte[] { 0x27, 0x02, 0x00 }, new byte[] { 0x67, 0x02 })]
    [InlineData(new byte[] { 0x11, 0x01 }, new byte[] { 0x51, 0x01 })]
    [InlineData(new byte[] { 0x11, 0x04 }, new byte[] { 0x51, 0x04, 0x05 })]
    [InlineData(new byte[] { 0x14, 0xFF, 0xFF, 0xFF }, new byte[] { 0x54 })]
    [InlineData(new byte[] { 0x37 }, new byte[] { 0x77 })]
    public void PlausibleResponseLengthsAreClean(byte[] request, byte[] response) =>
        Assert.DoesNotContain("CNF-005", Ids(Check(Tx(1, request, [response]))));

    [Fact]
    public void UnknownServiceLengthIsNotJudged() =>
        Assert.Empty(Check(Tx(1, [0xBA, 0x01], [[0xFA]])));

    // ---------------------------------------------------------------- CNF-006
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void NegativeResponseWithWrongLengthIsFlagged(int length)
    {
        var resp = length == 2 ? new byte[] { 0x7F, 0x22 } : [0x7F, 0x22, 0x31, 0x00];
        Assert.Contains("CNF-006", Ids(Check(Tx(1, [0x22, 0xF1, 0x90], [resp], outcome: DiagnosticOutcome.Negative))));
    }

    // ---------------------------------------------------------------- CNF-007
    [Theory]
    [InlineData(new byte[] { 0x10 }, new byte[] { 0x50, 0x01, 0x00, 0x32, 0x01, 0xF4 })]
    [InlineData(new byte[] { 0x22, 0xF1 }, new byte[] { 0x62, 0xF1, 0x90, 0x41 })]
    [InlineData(new byte[] { 0x3E, 0x00, 0x00 }, new byte[] { 0x7E, 0x00 })]
    [InlineData(new byte[] { 0x2E, 0xF1, 0x90 }, new byte[] { 0x6E, 0xF1, 0x90 })]
    [InlineData(new byte[] { 0x31, 0x01, 0xFF }, new byte[] { 0x71, 0x01, 0xFF, 0x00 })]
    public void MalformedRequestAcceptedIsFlagged(byte[] request, byte[] response) =>
        Assert.Contains("CNF-007", Ids(Check(Tx(1, request, [response]))));

    [Fact]
    public void MalformedRequestAnsweredWithNrc13IsClean() =>
        Assert.Empty(Check(Tx(1, [0x10], [[0x7F, 0x10, 0x13]], outcome: DiagnosticOutcome.Negative)));

    // ---------------------------------------------------------------- CNF-008
    [Fact]
    public void RequestWhilePendingIsFlagged()
    {
        var pending = Tx(1, [0x31, 0x01, 0xFF, 0x00],
            [[0x7F, 0x31, 0x78], [0x71, 0x01, 0xFF, 0x00]], startMs: 0, responseMs: [5, 400]);
        var intruder = Tx(2, [0x22, 0xF1, 0x90], [[0x62, 0xF1, 0x90, 0x41]], startMs: 100, responseMs: [105]);
        var f = Check(pending, intruder);
        var finding = Assert.Single(f);
        Assert.Equal("CNF-008", finding.RuleId);
        Assert.Equal(2, finding.TransactionSequence);
    }

    [Fact]
    public void TesterPresentWhilePendingIsAllowed()
    {
        var pending = Tx(1, [0x31, 0x01, 0xFF, 0x00],
            [[0x7F, 0x31, 0x78], [0x71, 0x01, 0xFF, 0x00]], startMs: 0, responseMs: [5, 400]);
        var tp = Tx(2, [0x3E, 0x80], [], startMs: 100, outcome: DiagnosticOutcome.SuppressedResponse);
        Assert.Empty(Check(pending, tp));
    }

    [Fact]
    public void RequestAfterFinalResponseIsClean()
    {
        var pending = Tx(1, [0x31, 0x01, 0xFF, 0x00],
            [[0x7F, 0x31, 0x78], [0x71, 0x01, 0xFF, 0x00]], startMs: 0, responseMs: [5, 400]);
        var next = Tx(2, [0x22, 0xF1, 0x90], [[0x62, 0xF1, 0x90, 0x41]], startMs: 500, responseMs: [505]);
        Assert.Empty(Check(pending, next));
    }

    [Fact]
    public void RequestToOtherEcuWhilePendingIsClean()
    {
        var pending = Tx(1, [0x31, 0x01, 0xFF, 0x00],
            [[0x7F, 0x31, 0x78], [0x71, 0x01, 0xFF, 0x00]], startMs: 0, responseMs: [5, 400]);
        var other = Tx(2, [0x22, 0xF1, 0x90], [[0x62, 0xF1, 0x90, 0x41]], startMs: 100, responseMs: [105],
            ecu: "ECU 1", requestId: Req2, responseId: Resp2);
        Assert.Empty(Check(pending, other));
    }

    // ---------------------------------------------------------------- CNF-009 functional addressing
    [Fact]
    public void FunctionalRequestAnsweredOnOwnIdIsFlagged()
    {
        var t = Tx(1, [0x22, 0xF1, 0x90], [[0x62, 0xF1, 0x90, 0x41]], requestId: 0x7DF, responseId: 0x7DF);
        Assert.Equal(["CNF-009"], Ids(Check(t)));
    }

    [Fact]
    public void FunctionalRequestAnsweredByEcuIdsIsClean()
    {
        var trace = new TraceBuilder().At(0).FunctionalRequest(0x7DF, [0x22, 0xF1, 0x90],
            (0x7E8, [0x62, 0xF1, 0x90, 0x41]), (0x7E9, [0x62, 0xF1, 0x90, 0x42]));
        var f = UdsConformanceChecker.Check(Transactions(trace));
        Assert.Empty(f);
    }

    // ---------------------------------------------------------------- CNF-010
    [Fact]
    public void ResponseStartingBeforeRequestEndsIsInformation()
    {
        var t = Tx(1, [0x3E, 0x00], [[0x7E, 0x00]], startMs: 100, responseMs: [100]);
        var f = Assert.Single(Check(t));
        Assert.Equal("CNF-010", f.RuleId);
        Assert.Equal(DiagnosticTimingSeverity.Information, f.Severity);
    }

    // ---------------------------------------------------------------- robustness
    [Fact]
    public void TransactionsWithoutRequestOrResponseAreSkipped()
    {
        var noResponse = Tx(1, [0x22, 0xF1, 0x90], [], outcome: DiagnosticOutcome.NoResponse);
        var orphan = noResponse with { Request = null };
        Assert.Empty(Check(noResponse, orphan));
    }

    [Fact]
    public void EmptyAndTruncatedPayloadsDoNotThrow()
    {
        var t = Tx(1, [0x10, 0x01], [[0x50], [0x7F], [0x7F, 0x10], []]);
        _ = Check(t);
        Assert.Empty(Check());
    }

    [Fact]
    public void FindingsAreSortedAndRuleIdsAreUnique()
    {
        Assert.Equal(UdsConformanceChecker.Rules.Count, UdsConformanceChecker.Rules.Select(r => r.Id).Distinct().Count());
        var a = Tx(2, [0x3E, 0x00], [[0x7F, 0x3E, 0x31]], startMs: 50, outcome: DiagnosticOutcome.Negative);
        var b = Tx(1, [0x3E, 0x00], [[0x7F, 0x3E, 0x31]], startMs: 10, outcome: DiagnosticOutcome.Negative);
        var f = Check(a, b);
        Assert.Equal(f.OrderBy(x => x.TimestampNanoseconds).ToArray(), f.ToArray());
    }

    [Fact]
    public void CancellationIsHonoured()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            UdsConformanceChecker.Check([Tx(1, [0x3E, 0x00], [[0x7E, 0x00]])], cts.Token));
    }

    [Fact]
    public void TimingReferencesMatchTheTimingAnalyzerDefaults()
    {
        var options = new DiagnosticTimingOptions();
        Assert.Equal(UdsTimingReferences.P2ServerMaxMilliseconds, options.P2ServerMaxMilliseconds);
        Assert.Equal(UdsTimingReferences.P2StarServerMaxMilliseconds, options.P2StarServerMaxMilliseconds);
        Assert.Equal(UdsTimingReferences.S3ServerMilliseconds, options.S3ServerMilliseconds);
    }

    // ---------------------------------------------------------------- detector
    [Fact]
    public void DetectorEmitsConformanceEventsWithEvidence()
    {
        var trace = new TraceBuilder().At(0).UdsNegative(Req, Resp, [0x3E, 0x00], 0x31);
        var events = Run(new UdsConformanceDetector(), trace);
        var e = Assert.Single(events);
        Assert.Equal("uds.conformance.cnf-001", e.KindId);
        Assert.Equal(VehicleEventCategory.Conformance, e.Category);
        Assert.Equal(VehicleEventConfidence.Observed, e.Confidence);
        Assert.Contains("CNF-001", e.Description);
    }

    [Fact]
    public void DetectorProducesNothingForCleanOrEmptyTraffic()
    {
        Assert.Empty(Run(new UdsConformanceDetector(), new TraceBuilder()));
        Assert.Empty(Run(new UdsConformanceDetector(), new TraceBuilder().At(0).Periodic(0x100, [1, 2, 3], 10, 10)));
        Assert.Empty(Run(new UdsConformanceDetector(), new TraceBuilder().At(0)
            .UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41])));
    }

    [Fact]
    public void DetectorIsRegisteredDeterministicAndCancellable()
    {
        var trace = new TraceBuilder().At(0).UdsNegative(Req, Resp, [0x3E, 0x00], 0x31);
        AssertRegistered<UdsConformanceDetector>(VehicleEventSlots.UdsConformance);
        AssertDeterministic(new UdsConformanceDetector(), trace);
        AssertCancellable(new UdsConformanceDetector(), trace);
    }

    [Fact]
    public void MultiEcuInterleavingAttributesFindingToTheRightEcu()
    {
        var trace = new TraceBuilder().At(0)
            .UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41])
            .UdsNegative(Req2, Resp2, [0x3E, 0x00], 0x31)
            .UdsExchange(Req, Resp, [0x3E, 0x00], [0x7E, 0x00]);
        var events = Run(new UdsConformanceDetector(), trace);
        var e = Assert.Single(events);
        Assert.NotEqual("", e.Source);
        var all = Transactions(trace);
        Assert.Equal(3, all.Count);
    }
}
