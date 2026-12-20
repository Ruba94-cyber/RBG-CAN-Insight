using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B3.B3TestSupport;

namespace RbgCanInsight.Tests.Events.B3;

public sealed class SecurityAccessAnalyzerTests
{
    // Synthetic dummy values only; the analyzer never needs a real algorithm.
    private static readonly byte[] SeedA = [0x01, 0x02, 0x03, 0x04];
    private static readonly byte[] SeedB = [0x0A, 0x0B, 0x0C, 0x0D];
    private static readonly byte[] Key = [0xF1, 0xF2, 0xF3, 0xF4];

    private static TraceBuilder Seed(TraceBuilder t, byte level = 1, byte[]? seed = null, uint req = Req, uint resp = Resp) =>
        t.UdsExchange(req, resp, [0x27, level], [0x67, level, .. (seed ?? SeedA)]).Advance(30);

    private static TraceBuilder SeedNrc(TraceBuilder t, byte level, byte nrc, uint req = Req, uint resp = Resp) =>
        t.UdsNegative(req, resp, [0x27, level], nrc).Advance(30);

    private static TraceBuilder SendKey(TraceBuilder t, byte level = 1, uint req = Req, uint resp = Resp) =>
        t.UdsExchange(req, resp, [0x27, (byte)(level + 1), .. Key], [0x67, (byte)(level + 1)]).Advance(30);

    private static TraceBuilder SendKeyNrc(TraceBuilder t, byte nrc, byte level = 1, uint req = Req, uint resp = Resp) =>
        t.UdsNegative(req, resp, [0x27, (byte)(level + 1), .. Key], nrc).Advance(30);

    private static SecurityAccessReport Analyze(TraceBuilder t) => SecurityAccessAnalyzer.Analyze(Transactions(t));
    private static string[] Rules(SecurityAccessReport r) => r.Findings.Select(f => f.RuleId).ToArray();

    [Fact]
    public void SuccessfulUnlockIsOneAttemptWithTimings()
    {
        var t = new TraceBuilder().At(0);
        SendKey(Seed(t));
        var r = Analyze(t);
        var a = Assert.Single(r.Attempts);
        Assert.Equal(SecurityAttemptOutcome.Unlocked, a.Outcome);
        Assert.Equal(1, a.Level);
        Assert.Equal(4, a.SeedLength);
        Assert.Equal(4, a.KeyLength);
        Assert.False(a.SeedAllZero);
        Assert.True(a.SeedToKeyMilliseconds > 0);
        Assert.True(a.VerifyMilliseconds >= 0);
        Assert.Empty(r.Findings);
        var s = Assert.Single(r.Summaries);
        Assert.Equal(1, s.Unlocks);
        Assert.Equal(1, s.KeyAttempts);
    }

    [Fact]
    public void InvalidKeyCountsConsecutiveFailures()
    {
        var t = new TraceBuilder().At(0);
        SendKeyNrc(Seed(t, seed: SeedA), 0x35);
        SendKeyNrc(Seed(t, seed: SeedB), 0x35);
        var r = Analyze(t);
        Assert.Equal(2, r.Attempts.Count);
        Assert.Equal([SecurityAttemptOutcome.InvalidKey, SecurityAttemptOutcome.InvalidKey], r.Attempts.Select(a => a.Outcome).ToArray());
        Assert.Equal(2, r.Attempts[1].ConsecutiveFailures);
        Assert.Equal(["SEC-001", "SEC-001"], Rules(r));
        Assert.Equal(2, r.Summaries[0].MaxConsecutiveFailures);
    }

    [Fact]
    public void SuccessResetsTheFailureCounter()
    {
        var t = new TraceBuilder().At(0);
        SendKeyNrc(Seed(t, seed: SeedA), 0x35);
        SendKey(Seed(t, seed: SeedB));
        SendKeyNrc(Seed(t, seed: [9, 9, 9, 9]), 0x35);
        var r = Analyze(t);
        Assert.Equal(1, r.Attempts[^1].ConsecutiveFailures);
    }

    [Fact]
    public void ExceededAttemptsIsAnErrorAndLockoutIsCounted()
    {
        var t = new TraceBuilder().At(0);
        SendKeyNrc(Seed(t, seed: SeedA), 0x35);
        SendKeyNrc(Seed(t, seed: SeedB), 0x35);
        SendKeyNrc(Seed(t, seed: [7, 7, 7, 7]), 0x36);
        var r = Analyze(t);
        var f = Assert.Single(r.Findings, x => x.RuleId == "SEC-002");
        Assert.Equal(DiagnosticTimingSeverity.Error, f.Severity);
        Assert.Contains("3 consecutive", f.Message);
        Assert.Equal(1, r.Summaries[0].Lockouts);
        Assert.Equal(SecurityAttemptOutcome.ExceededAttempts, r.Attempts[^1].Outcome);
    }

    [Fact]
    public void DelayRefusalThenAcceptanceReportsObservedDelay()
    {
        var t = new TraceBuilder().At(0);
        SendKeyNrc(Seed(t, seed: SeedA), 0x36);
        t.Advance(1000);
        SeedNrc(t, 1, 0x37);
        t.Advance(9000);
        Seed(t, seed: SeedB);
        var r = Analyze(t);
        Assert.Contains("SEC-003", Rules(r));
        var delay = Assert.Single(r.Findings, x => x.RuleId == "SEC-008");
        Assert.Equal(DiagnosticTimingSeverity.Information, delay.Severity);
        Assert.InRange(r.Summaries[0].ObservedDelayMilliseconds!.Value, 9000, 12000);
        Assert.Equal(1, r.Summaries[0].DelayRefusals);
    }

    [Fact]
    public void SeedRequestRefusedWithDelayIsRecorded()
    {
        var t = new TraceBuilder().At(0);
        SeedNrc(t, 1, 0x37);
        var r = Analyze(t);
        Assert.Equal(["SEC-003"], Rules(r));
        Assert.Equal(SecurityAttemptOutcome.SeedRefused, Assert.Single(r.Attempts).Outcome);
    }

    [Fact]
    public void SeedRequestRefusedWithExceededAttemptsIsAnError()
    {
        var t = new TraceBuilder().At(0);
        SeedNrc(t, 1, 0x36);
        Assert.Equal(["SEC-002"], Rules(Analyze(t)));
    }

    [Fact]
    public void AllZeroSeedIsInformation()
    {
        var t = new TraceBuilder().At(0);
        Seed(t, seed: [0, 0, 0, 0]);
        var r = Analyze(t);
        var f = Assert.Single(r.Findings);
        Assert.Equal("SEC-004", f.RuleId);
        Assert.Equal(DiagnosticTimingSeverity.Information, f.Severity);
        Assert.True(r.Attempts[0].SeedAllZero);
    }

    [Fact]
    public void RepeatedSeedIsReportedOnceWithoutPrintingTheSeed()
    {
        var t = new TraceBuilder().At(0);
        Seed(t, seed: SeedA); Seed(t, seed: SeedA); Seed(t, seed: SeedA);
        var r = Analyze(t);
        var f = Assert.Single(r.Findings, x => x.RuleId == "SEC-005");
        Assert.DoesNotContain("01020304", f.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0x01, 0x02", f.Message);
    }

    [Fact]
    public void DistinctSeedsAreNotRepeated()
    {
        var t = new TraceBuilder().At(0);
        Seed(t, seed: SeedA); Seed(t, seed: SeedB);
        Assert.DoesNotContain("SEC-005", Rules(Analyze(t)));
    }

    [Fact]
    public void RepeatedSeedOnDifferentLevelsIsNotRepeated()
    {
        var t = new TraceBuilder().At(0);
        Seed(t, 1, SeedA); Seed(t, 3, SeedA);
        Assert.DoesNotContain("SEC-005", Rules(Analyze(t)));
    }

    [Fact]
    public void SeedsAreNeverExposedInTheReport()
    {
        var t = new TraceBuilder().At(0);
        SendKey(Seed(t));
        var r = Analyze(t);
        var text = string.Join("|", r.Findings.Select(f => f.Message)) + string.Join("|", r.Attempts.Select(a => a.ToString()));
        Assert.DoesNotContain("F1F2F3F4", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("01020304", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void KeyWithoutSeedAfterOtherTrafficIsWarning()
    {
        var t = new TraceBuilder().At(0);
        SendKey(Seed(t));
        SendKey(t);
        var f = Assert.Single(Analyze(t).Findings, x => x.RuleId == "SEC-006");
        Assert.Equal(DiagnosticTimingSeverity.Warning, f.Severity);
    }

    [Fact]
    public void KeyAsFirstEverFrameIsOnlyInformation()
    {
        var t = new TraceBuilder().At(0);
        SendKey(t);
        var f = Assert.Single(Analyze(t).Findings);
        Assert.Equal("SEC-006", f.RuleId);
        Assert.Equal(DiagnosticTimingSeverity.Information, f.Severity);
    }

    [Fact]
    public void KeyLevelNotMatchingSeedIsFlagged()
    {
        var t = new TraceBuilder().At(0);
        Seed(t, 1, SeedA);
        t.UdsExchange(Req, Resp, [0x27, 0x04, .. Key], [0x67, 0x04]);
        Assert.Contains("SEC-007", Rules(Analyze(t)));
    }

    [Fact]
    public void SequenceErrorNrcIsReported()
    {
        var t = new TraceBuilder().At(0);
        Seed(t);
        SendKeyNrc(t, 0x24);
        var r = Analyze(t);
        Assert.Contains("SEC-009", Rules(r));
        Assert.Equal(SecurityAttemptOutcome.SequenceError, r.Attempts[0].Outcome);
    }

    [Fact]
    public void OtherNrcAndNoResponseAreClassified()
    {
        var t = new TraceBuilder().At(0);
        SendKeyNrc(Seed(t), 0x22);
        Seed(t, seed: SeedB);
        t.UdsExchange(Req, Resp, [0x27, 0x02, .. Key], null).Advance(30);
        var r = Analyze(t);
        Assert.Equal(SecurityAttemptOutcome.OtherNegative, r.Attempts[0].Outcome);
        Assert.Equal(SecurityAttemptOutcome.NoResponse, r.Attempts[1].Outcome);
    }

    [Fact]
    public void SeedWithoutKeyIsSeedOnly()
    {
        var t = new TraceBuilder().At(0);
        Seed(t);
        var a = Assert.Single(Analyze(t).Attempts);
        Assert.Equal(SecurityAttemptOutcome.SeedOnly, a.Outcome);
        Assert.Null(a.KeyTimestampNanoseconds);
    }

    [Fact]
    public void SecondSeedRequestAbandonsFirst()
    {
        var t = new TraceBuilder().At(0);
        Seed(t, seed: SeedA);
        SendKey(Seed(t, seed: SeedB));
        var r = Analyze(t);
        Assert.Equal([SecurityAttemptOutcome.SeedOnly, SecurityAttemptOutcome.Unlocked], r.Attempts.Select(a => a.Outcome).ToArray());
    }

    [Fact]
    public void MultipleLevelsAreSummarisedSeparately()
    {
        var t = new TraceBuilder().At(0);
        SendKey(Seed(t, 1));
        SendKey(Seed(t, 3, SeedB), 3);
        var r = Analyze(t);
        Assert.Equal([1, 3], r.Summaries.Select(s => s.Level).ToArray());
        Assert.All(r.Summaries, s => Assert.Equal(1, s.Unlocks));
    }

    [Fact]
    public void MultiEcuInterleavingKeepsAttemptsApart()
    {
        var t = new TraceBuilder().At(0);
        Seed(t, 1, SeedA, Req, Resp);
        Seed(t, 1, SeedB, Req2, Resp2);
        SendKey(t, 1, Req, Resp);
        SendKeyNrc(t, 0x35, 1, Req2, Resp2);
        var r = Analyze(t);
        Assert.Equal(2, r.Attempts.Count);
        Assert.Equal(2, r.Summaries.Count);
        Assert.NotEqual(r.Attempts[0].Ecu, r.Attempts[1].Ecu);
        Assert.Equal(1, r.Attempts.Single(a => a.Outcome == SecurityAttemptOutcome.Unlocked).Level);
        Assert.Single(r.Findings, f => f.RuleId == "SEC-001");
    }

    [Fact]
    public void NoSecurityTrafficYieldsEmptyReport()
    {
        var r = Analyze(new TraceBuilder().At(0).UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41]));
        Assert.Empty(r.Attempts); Assert.Empty(r.Findings); Assert.Empty(r.Summaries);
        Assert.Empty(SecurityAccessAnalyzer.Analyze([]).Attempts);
    }

    [Fact]
    public void TruncatedAndSubFunctionZeroRequestsDoNotThrow()
    {
        var t = new TraceBuilder().At(0);
        t.UdsExchange(Req, Resp, [0x27], [0x67]).Advance(10);
        t.UdsExchange(Req, Resp, [0x27, 0x00], [0x67, 0x00]).Advance(10);
        t.UdsExchange(Req, Resp, [0x27, 0x01], [0x67, 0x01]).Advance(10);
        t.UdsExchange(Req, Resp, [0x27, 0x02], [0x67, 0x02]);
        _ = Analyze(t);
    }

    [Fact]
    public void SuppressBitInSubFunctionIsMasked()
    {
        var t = new TraceBuilder().At(0);
        t.UdsExchange(Req, Resp, [0x27, 0x81], [0x67, 0x01, 1, 2, 3, 4]).Advance(10);
        Assert.Equal(1, Assert.Single(Analyze(t).Attempts).Level);
    }

    [Fact]
    public void CancellationIsHonoured()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var t = new TraceBuilder().At(0);
        SendKey(Seed(t));
        Assert.Throws<OperationCanceledException>(() => SecurityAccessAnalyzer.Analyze(Transactions(t), cts.Token));
    }

    // ------------------------------------------------------------------- detector
    [Fact]
    public void DetectorEmitsUnlockAndLockoutEvents()
    {
        var t = new TraceBuilder().At(0);
        SendKey(Seed(t));
        SendKeyNrc(Seed(t, seed: SeedB), 0x35);
        SendKeyNrc(Seed(t, seed: [5, 5, 5, 5]), 0x36);
        var events = Run(new SecurityAccessDetector(), t);
        Assert.Contains(events, e => e.KindId == SecurityAccessDetector.UnlockedKind);
        Assert.Contains(events, e => e.KindId == "security.sec-001");
        var lockout = Assert.Single(events, e => e.KindId == "security.sec-002");
        Assert.Equal(VehicleEventSeverity.Error, lockout.Severity);
        Assert.All(events, e => Assert.Equal(VehicleEventCategory.DiagnosticState, e.Category));
        Assert.All(events, e => Assert.DoesNotContain("F1F2F3F4", e.Description, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DetectorIsQuietWithoutSecurityTraffic()
    {
        Assert.Empty(Run(new SecurityAccessDetector(), new TraceBuilder()));
        Assert.Empty(Run(new SecurityAccessDetector(), new TraceBuilder().At(0).Periodic(0x100, [1, 2], 5, 10)));
    }

    [Fact]
    public void DetectorIsRegisteredDeterministicAndCancellable()
    {
        var t = new TraceBuilder().At(0);
        SendKey(Seed(t));
        AssertRegistered<SecurityAccessDetector>(VehicleEventSlots.SecurityAccess);
        AssertDeterministic(new SecurityAccessDetector(), t);
        AssertCancellable(new SecurityAccessDetector(), t);
    }
}
