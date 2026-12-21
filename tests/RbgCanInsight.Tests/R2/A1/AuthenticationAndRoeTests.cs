using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B3.B3TestSupport;

namespace RbgCanInsight.Tests.R2.A1;

public sealed class AuthenticationAndRoeTests
{
    private static byte[] H(string hex) => UdsServiceParametersTests.H(hex);
    private static TraceBuilder T() => new TraceBuilder().At(0);

    private static TraceBuilder Ex(TraceBuilder t, string req, string? resp, uint rq = Req, uint rs = Resp) =>
        t.UdsExchange(rq, rs, H(req), resp is null ? null : H(resp)).Advance(20);

    private static AuthenticationReport Auth(TraceBuilder t) => AuthenticationAnalyzer.Analyze(Transactions(t));

    [Fact]
    public void BidirectionalSuccessPathEndsAuthenticated()
    {
        var t = T();
        Ex(t, "29 02 00 01 00 00 01 00", "69 02 11 00 04 AA BB CC DD");   // certificate verified, ownership needed
        Ex(t, "29 03 00 02 AB CD", "69 03 00 00");                          // proofOfOwnership step, accepted
        Ex(t, "29 07 00 02 12 34", "69 07 12 00 00");                      // ownership verified, complete
        var report = Auth(t);
        Assert.Equal(3, report.Rows.Count);
        Assert.Equal(AuthenticationState.CertificateVerifiedOwnershipPending, report.Rows[0].StateAfter);
        Assert.Equal(AuthenticationState.Authenticated, report.Rows[2].StateAfter);
        Assert.Equal(new[] { 1, 3 }, report.StateChanges.Select(c => c.Value!.Value).ToArray());
        Assert.Empty(report.Findings);
        Assert.True(report.Rows[0].RequestParameterBytes > 0);
        Assert.True(report.Rows[0].ResponseDataBytes > 0);
        Assert.Contains("response", report.Rows[0].Summary);
    }

    [Fact]
    public void FailureWithInvalidKeyIsCountedAndReported()
    {
        var t = T();
        t.UdsNegative(Req, Resp, H("29 01 00 00 00 00 00"), 0x35).Advance(20);
        t.UdsNegative(Req, Resp, H("29 01 00 00 00 00 00"), 0x35).Advance(20);
        t.UdsNegative(Req, Resp, H("29 01 00 00 00 00 00"), 0x36).Advance(20);
        var report = Auth(t);
        Assert.Equal(new[] { 1, 2, 3 }, report.Rows.Select(r => r.ConsecutiveFailures).ToArray());
        Assert.Equal((byte)0x35, report.Rows[0].Nrc);
        Assert.Contains(report.Findings, f => f.RuleId == "AUTH-001");
        Assert.Contains(report.Findings, f => f.RuleId == "AUTH-002" && f.Message.Contains("3"));
        Assert.Empty(report.StateChanges);
    }

    [Fact]
    public void SuccessResetsTheFailureCounter()
    {
        var t = T();
        t.UdsNegative(Req, Resp, H("29 01 00 00 00 00 00"), 0x35).Advance(20);
        Ex(t, "29 01 00 00 00 00 00", "69 01 13 00 00");
        t.UdsNegative(Req, Resp, H("29 01 00 00 00 00 00"), 0x35).Advance(20);
        var rows = Auth(t).Rows;
        Assert.Equal(1, rows[2].ConsecutiveFailures);
        Assert.Equal(AuthenticationState.CertificateVerified, rows[1].StateAfter);
    }

    [Fact]
    public void SessionChangeDeauthenticatesAndIsRecorded()
    {
        var t = T();
        Ex(t, "29 01 00 00 00 00 00", "69 01 11 00 00");
        Ex(t, "29 06 00 00 00", "69 06 12");
        Ex(t, "10 01", "50 01 00 32 01 F4");
        var report = Auth(t);
        Assert.Equal(AuthenticationState.DeAuthenticated, (AuthenticationState)report.StateChanges[^1].Value!.Value);
        Assert.Contains("session change", report.StateChanges[^1].Description);
        // The tracker exposes the same change through StateAt and the lane.
        var tracker = DiagnosticSessionStateTracker.Reconstruct(Transactions(t));
        Assert.Equal(AuthenticationState.DeAuthenticated, tracker.StateAt("ECU 0", long.MaxValue).Authentication);
        var lanes = EcuStateLanes.Build(tracker.Changes).Where(s => s.Lane == EcuStateLaneKind.Authentication).ToArray();
        Assert.Equal(3, lanes.Length);
        Assert.Equal("Authentication complete", lanes[1].State);
        Assert.Equal("De-authenticated", lanes[2].State);
    }

    [Fact]
    public void ExplicitDeauthenticateAndEcuReset()
    {
        var t = T();
        Ex(t, "29 06 00 00 00", "69 06 12");
        Ex(t, "29 00", "69 00 10");
        Ex(t, "29 06 00 00 00", "69 06 12");
        Ex(t, "11 01", "51 01");
        var changes = Auth(t).StateChanges;
        Assert.Equal(new[] { 3, 0, 3, 0 }, changes.Select(c => c.Value!.Value).ToArray());
        Assert.Contains("ECU reset", changes[^1].Description);
    }

    [Fact]
    public void RapidPowerShutdownDoesNotDeauthenticate()
    {
        var t = T();
        Ex(t, "29 06 00 00 00", "69 06 12");
        Ex(t, "11 04", "51 04 05");
        Assert.Single(Auth(t).StateChanges);
    }

    [Fact]
    public void AuthenticationRequiredFromAnotherServiceIsAFinding()
    {
        var t = T();
        t.UdsNegative(Req, Resp, H("2E F1 90 41"), 0x34).Advance(20);
        var f = Assert.Single(Auth(t).Findings);
        Assert.Equal("AUTH-003", f.RuleId);
    }

    [Fact]
    public void ProofWithoutCertificateAndGeneralRejectAreFlagged()
    {
        var t = T();
        Ex(t, "29 03 00 01 AA", "69 03 00");
        Ex(t, "29 01 00 00 00 00 00", "69 01 01");
        var rules = Auth(t).Findings.Select(f => f.RuleId).ToArray();
        Assert.Contains("AUTH-004", rules);
        Assert.Contains("AUTH-005", rules);
    }

    [Fact]
    public void EcusAreTrackedIndependently()
    {
        var t = T();
        Ex(t, "29 06 00 00 00", "69 06 12");
        Ex(t, "29 01 00 00 00 00 00", "69 01 13 00", Req2, Resp2);
        Ex(t, "10 01", "50 01 00 32 01 F4", Req2, Resp2);
        var changes = Auth(t).StateChanges;
        Assert.Contains(changes, c => c.Ecu == "ECU 0" && c.Value == 3);
        Assert.Contains(changes, c => c.Ecu == "ECU 1" && c.Value == 0);
        Assert.DoesNotContain(changes, c => c.Ecu == "ECU 0" && c.Value == 0);
    }

    [Fact]
    public void MalformedInputNeverThrows()
    {
        var t = T();
        Ex(t, "29", null);
        Ex(t, "29 01", "69 01");
        Ex(t, "29 FF 01", "69 FF");
        Ex(t, "29 00", "69");
        Assert.Null(Record.Exception(() => Auth(t)));
    }

    [Fact]
    public void AnalyzerIsCancellable()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var t = T();
        Ex(t, "29 06 00 00 00", "69 06 12");
        Assert.Throws<OperationCanceledException>(() => AuthenticationAnalyzer.Analyze(Transactions(t), cts.Token));
    }

    // ---- ResponseOnEvent ----

    private static TraceBuilder RoeSetup(TraceBuilder t)
    {
        Ex(t, "86 01 02 08 19 02 08", "C6 01 01 02 08 19 02 08");   // onDTCStatusChange, infinite window, respond with 0x19
        Ex(t, "86 05 02", "C6 05 00 02");                           // startResponseOnEvent
        return t;
    }

    [Fact]
    public void SetupThreeSpontaneousFramesAndStopAreLinked()
    {
        var t = T();
        RoeSetup(t);
        for (var i = 0; i < 3; i++)
            t.IsoTp(Resp, Req, H("59 02 FF 12 34 56 29")).Advance(50);
        Ex(t, "86 00 02", "C6 00 00 02");
        t.IsoTp(Resp, Req, H("59 02 FF 12 34 56 29")).Advance(50);   // after stop
        var report = ResponseOnEventTracker.Analyze(Transactions(t));
        var setup = Assert.Single(report.Setups);
        Assert.Equal(RoeSetupState.Stopped, setup.State);
        Assert.Equal(3, setup.LinkedEvents);
        Assert.Equal((byte)0x19, setup.ServiceToRespondTo);
        Assert.Equal(4, report.Events.Count);
        Assert.Equal(3, report.Events.Count(e => e.Status == RoeLinkStatus.Linked));
        Assert.Equal(RoeLinkStatus.OrphanAfterStop, report.Events[^1].Status);
    }

    [Fact]
    public void UnsolicitedFrameWithoutSetupStaysOrphan()
    {
        var t = T();
        t.IsoTp(Resp, Req, H("59 02 FF 12 34 56 29")).Advance(50);
        var report = ResponseOnEventTracker.Analyze(Transactions(t));
        Assert.Empty(report.Setups);
        var e = Assert.Single(report.Events);
        Assert.Equal(RoeLinkStatus.Orphan, e.Status);
        Assert.Null(e.SetupId);
        Assert.DoesNotContain(Run(new EcuStateDetector(), t), x => x.KindId == EcuStateDetector.RoeEventKind);
    }

    [Fact]
    public void ResponseOfADifferentServiceIsNotLinked()
    {
        var t = T();
        RoeSetup(t);
        t.IsoTp(Resp, Req, H("62 F1 90 41")).Advance(50);
        Assert.Equal(RoeLinkStatus.Orphan, Assert.Single(ResponseOnEventTracker.Analyze(Transactions(t)).Events).Status);
    }

    [Fact]
    public void StoredEventSetupKeepsItsEventType()
    {
        // storageState (bit 6) is not part of the eventType: 0x41 is onDTCStatusChange stored, 0x45 is startResponseOnEvent stored.
        var t = T();
        Ex(t, "86 41 02 08 19 02 08", "C6 41 01 02 08 19 02 08");
        Ex(t, "86 45 02", "C6 45 00 02");
        t.IsoTp(Resp, Req, H("59 02 FF 12 34 56 29")).Advance(50);
        var report = ResponseOnEventTracker.Analyze(Transactions(t));
        var setup = Assert.Single(report.Setups);
        Assert.Equal((byte)0x01, setup.EventType);
        Assert.Equal(RoeSetupState.Active, setup.State);
        Assert.Equal(RoeLinkStatus.Linked, Assert.Single(report.Events).Status);
        Assert.Contains("onDTCStatusChange", UdsServiceParameters.DescribeRequest(0x86, H("86 41 02 08 19 02 08"), out _));
        Assert.Contains("startResponseOnEvent", UdsServiceParameters.DescribeRequest(0x86, H("86 45 02"), out _));
    }

    [Fact]
    public void SetupWithoutStartIsLinkedWithANote()
    {
        var t = T();
        Ex(t, "86 03 02 F1 90 22 F1 90", "C6 03 01 02 F1 90 22 F1 90");
        t.IsoTp(Resp, Req, H("62 F1 90 41")).Advance(50);
        var e = Assert.Single(ResponseOnEventTracker.Analyze(Transactions(t)).Events);
        Assert.Equal(RoeLinkStatus.LinkedStartNotObserved, e.Status);
        Assert.Contains("not observed", e.Description);
    }

    [Fact]
    public void ClearRemovesTheSetupAndOtherEcusDoNotMatch()
    {
        var t = T();
        RoeSetup(t);
        t.IsoTp(Resp2, Req2, H("59 02 FF 12 34 56 29")).Advance(50);   // other ECU: no setup there
        Ex(t, "86 06 02", "C6 06 00 02");
        var report = ResponseOnEventTracker.Analyze(Transactions(t));
        Assert.Equal(RoeSetupState.Cleared, report.Setups[0].State);
        Assert.Equal(RoeLinkStatus.Orphan, Assert.Single(report.Events).Status);
    }

    [Fact]
    public void LaneShowsConfiguredActiveAndStopped()
    {
        var t = T();
        RoeSetup(t);
        Ex(t, "86 00 02", "C6 00 00 02");
        var lanes = EcuStateLanes.Build(DiagnosticSessionStateTracker.Reconstruct(Transactions(t)).Changes)
            .Where(s => s.Lane == EcuStateLaneKind.ResponseOnEvent).Select(s => s.State).ToArray();
        Assert.Equal(["Response on event configured", "Response on event active", "Response on event stopped"], lanes);
    }

    [Fact]
    public void DetectorEmitsAuthenticationAndRoeEvents()
    {
        var t = T();
        Ex(t, "29 01 00 00 00 00 00", "69 01 11 00 00");
        Ex(t, "29 06 00 00 00", "69 06 12");
        t.UdsNegative(Req, Resp, H("29 01 00 00 00 00 00"), 0x35).Advance(20);
        Ex(t, "10 01", "50 01 00 32 01 F4");
        RoeSetup(t);
        t.IsoTp(Resp, Req, H("59 02 FF 12 34 56 29")).Advance(50);
        var events = Run(new EcuStateDetector(), t);
        Assert.Equal(2, events.Count(e => e.KindId == EcuStateDetector.AuthenticationKind));
        Assert.Single(events, e => e.KindId == EcuStateDetector.AuthenticationLostKind);
        Assert.Contains(events, e => e.KindId.StartsWith(EcuStateDetector.AuthenticationFindingPrefix, StringComparison.Ordinal));
        Assert.Single(events, e => e.KindId == EcuStateDetector.RoeEventKind);
        for (var i = 1; i < events.Count; i++) Assert.True(events[i].TimestampNanoseconds >= events[i - 1].TimestampNanoseconds);
    }
}
