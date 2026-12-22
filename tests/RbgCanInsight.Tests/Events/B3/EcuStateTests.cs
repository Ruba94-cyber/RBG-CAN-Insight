using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B3.B3TestSupport;

namespace RbgCanInsight.Tests.Events.B3;

public sealed class EcuStateTests
{
    private static readonly byte[] SessionOk3 = [0x50, 0x03, 0x00, 0x32, 0x01, 0xF4];
    private static readonly byte[] SessionOk1 = [0x50, 0x01, 0x00, 0x32, 0x01, 0xF4];

    private static TraceBuilder Extended(TraceBuilder t, uint req = Req, uint resp = Resp) =>
        t.UdsExchange(req, resp, [0x10, 0x03], SessionOk3);

    private static DiagnosticSessionStateTracker Track(TraceBuilder t, DiagnosticStateOptions? o = null) =>
        DiagnosticSessionStateTracker.Reconstruct(Transactions(t), o ?? new DiagnosticStateOptions());

    private static string EcuOf(TraceBuilder t) => Transactions(t)[0].Endpoint.Ecu;

    // ----------------------------------------------------------------- 0x28 / 0x85 / 0x86
    [Fact]
    public void CommunicationControlIsTracked()
    {
        var t = new TraceBuilder().At(0);
        t.UdsExchange(Req, Resp, [0x28, 0x03, 0x01], [0x68, 0x03]).Advance(500);
        t.UdsExchange(Req, Resp, [0x28, 0x00, 0x01], [0x68, 0x00]);
        var tracker = Track(t);
        var ecu = EcuOf(t);
        Assert.Equal(3, tracker.StateAt(ecu, 400 * Ms).CommunicationControl);
        Assert.Equal(0, tracker.StateAt(ecu, 5_000 * Ms).CommunicationControl);
        Assert.Equal(2, tracker.Changes.Count(c => c.Kind == DiagnosticStateChangeKind.CommunicationControlChanged));
    }

    [Fact]
    public void DtcSettingOffAndOnIsTracked()
    {
        var t = new TraceBuilder().At(0);
        t.UdsExchange(Req, Resp, [0x85, 0x02], [0xC5, 0x02]).Advance(500);
        t.UdsExchange(Req, Resp, [0x85, 0x01], [0xC5, 0x01]);
        var tracker = Track(t);
        var ecu = EcuOf(t);
        Assert.False(tracker.StateAt(ecu, 400 * Ms).DtcSettingOn);
        Assert.True(tracker.StateAt(ecu, 5_000 * Ms).DtcSettingOn);
    }

    [Fact]
    public void NegativeResponsesDoNotChangeState()
    {
        var t = new TraceBuilder().At(0);
        t.UdsNegative(Req, Resp, [0x28, 0x03, 0x01], 0x22).Advance(50);
        t.UdsNegative(Req, Resp, [0x85, 0x02], 0x22).Advance(50);
        t.UdsNegative(Req, Resp, [0x10, 0x03], 0x22);
        var tracker = Track(t);
        Assert.Empty(tracker.Changes);
        Assert.False(tracker.StateAt(EcuOf(t), 10_000 * Ms).Known);
    }

    [Fact]
    public void ResetRestoresCommunicationAndDtcSetting()
    {
        var t = new TraceBuilder().At(0);
        t.UdsExchange(Req, Resp, [0x28, 0x03, 0x01], [0x68, 0x03]).Advance(50);
        t.UdsExchange(Req, Resp, [0x85, 0x02], [0xC5, 0x02]).Advance(50);
        t.UdsExchange(Req, Resp, [0x11, 0x01], [0x51, 0x01]);
        var tracker = Track(t);
        var after = tracker.StateAt(EcuOf(t), 10_000 * Ms);
        Assert.Equal(0, after.CommunicationControl);
        Assert.True(after.DtcSettingOn);
        Assert.Contains(tracker.Changes, c => c.Kind == DiagnosticStateChangeKind.CommunicationRestored);
        Assert.Contains(tracker.Changes, c => c.Kind == DiagnosticStateChangeKind.DtcSettingRestored);
    }

    [Fact]
    public void ReturnToDefaultSessionRestoresDtcSetting()
    {
        var t = new TraceBuilder().At(0);
        Extended(t).Advance(50);
        t.UdsExchange(Req, Resp, [0x85, 0x02], [0xC5, 0x02]).Advance(50);
        t.UdsExchange(Req, Resp, [0x10, 0x01], SessionOk1);
        var tracker = Track(t);
        Assert.True(tracker.StateAt(EcuOf(t), 10_000 * Ms).DtcSettingOn);
    }

    [Fact]
    public void RestoreWithoutPriorChangeAddsNoNoise()
    {
        var t = new TraceBuilder().At(0);
        Extended(t).Advance(50);
        t.UdsExchange(Req, Resp, [0x11, 0x01], [0x51, 0x01]);
        var tracker = Track(t);
        Assert.DoesNotContain(tracker.Changes, c => c.Kind is DiagnosticStateChangeKind.CommunicationRestored or DiagnosticStateChangeKind.DtcSettingRestored);
    }

    [Fact]
    public void RapidPowerShutdownResetDoesNotRestore()
    {
        var t = new TraceBuilder().At(0);
        t.UdsExchange(Req, Resp, [0x85, 0x02], [0xC5, 0x02]).Advance(50);
        t.UdsExchange(Req, Resp, [0x11, 0x04], [0x51, 0x04, 0x05]);
        Assert.False(Track(t).StateAt(EcuOf(t), 10_000 * Ms).DtcSettingOn);
    }

    [Fact]
    public void ResponseOnEventIsRecorded()
    {
        var t = new TraceBuilder().At(0);
        t.UdsExchange(Req, Resp, [0x86, 0x01, 0x08, 0x01], [0xC6, 0x01, 0x00, 0x00]);
        Assert.Single(Track(t).Changes, c => c.Kind == DiagnosticStateChangeKind.ResponseOnEventChanged);
    }

    [Fact]
    public void LegacyApiStillReportsOnlyProvenChanges()
    {
        var t = new TraceBuilder().At(0);
        Extended(t);
        t.Advance(60_000);
        t.UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41]);
        var tracker = DiagnosticSessionStateTracker.Reconstruct(Transactions(t));
        Assert.DoesNotContain(tracker.Changes, c => c.Inferred);
        Assert.Equal(3, tracker.StateAt(EcuOf(t), long.MaxValue).Session);
    }

    // ----------------------------------------------------------------- S3
    [Fact]
    public void S3ExpiryIsInferredWhenNoRequestFollowsInTime()
    {
        var t = new TraceBuilder().At(0);
        Extended(t).Advance(8_000);
        t.UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41]);
        var tracker = Track(t, new DiagnosticStateOptions { InferS3Expiry = true });
        var fall = Assert.Single(tracker.Changes, c => c.Kind == DiagnosticStateChangeKind.SessionFallbackInferred);
        Assert.True(fall.Inferred);
        Assert.Contains("inferred", fall.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, tracker.StateAt(EcuOf(t), long.MaxValue).Session);
        Assert.Equal(3, tracker.StateAt(EcuOf(t), 2_000 * Ms).Session);
    }

    [Fact]
    public void RequestsWithinS3KeepTheSessionAlive()
    {
        var t = new TraceBuilder().At(0);
        Extended(t);
        for (var i = 0; i < 6; i++)
            t.Advance(2_000).UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41]);
        var tracker = Track(t, new DiagnosticStateOptions { InferS3Expiry = true });
        Assert.DoesNotContain(tracker.Changes, c => c.Inferred);
    }

    [Fact]
    public void SuppressedTesterPresentStreamKeepsTheSessionAlive()
    {
        var t = new TraceBuilder().At(0);
        Extended(t);
        for (var i = 0; i < 8; i++) t.Advance(2_000).TesterPresent(Req);
        var tracker = Track(t, new DiagnosticStateOptions { InferS3Expiry = true });
        Assert.DoesNotContain(tracker.Changes, c => c.Kind == DiagnosticStateChangeKind.SessionFallbackInferred);
    }

    [Fact]
    public void TesterPresentStopsThenS3ExpiryIsInferred()
    {
        var t = new TraceBuilder().At(0);
        Extended(t);
        for (var i = 0; i < 3; i++) t.Advance(2_000).TesterPresent(Req);
        t.Advance(9_000).UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41]);
        var tracker = Track(t, new DiagnosticStateOptions { InferS3Expiry = true });
        var fall = Assert.Single(tracker.Changes, c => c.Kind == DiagnosticStateChangeKind.SessionFallbackInferred);
        // Expiry is placed S3 after the last TesterPresent, not after the session change.
        Assert.True(fall.TimestampNanoseconds > 8_000 * Ms);
    }

    [Fact]
    public void FunctionalTesterPresentKeepsEveryEcuAlive()
    {
        var t = new TraceBuilder().At(0);
        Extended(t, Req, Resp);
        Extended(t, Req2, Resp2);
        for (var i = 0; i < 8; i++) t.Advance(2_000).IsoTp(0x7DF, 0x7DF, [0x3E, 0x80]);
        var tracker = Track(t, new DiagnosticStateOptions { InferS3Expiry = true });
        Assert.DoesNotContain(tracker.Changes, c => c.Kind == DiagnosticStateChangeKind.SessionFallbackInferred);
    }

    [Fact]
    public void TraceEndAfterLongSilenceInfersExpiry()
    {
        var t = new TraceBuilder().At(0);
        Extended(t);
        var end = 20_000 * Ms;
        var withEnd = Track(t, new DiagnosticStateOptions { InferS3Expiry = true, TraceEndNanoseconds = end });
        Assert.Single(withEnd.Changes, c => c.Kind == DiagnosticStateChangeKind.SessionFallbackInferred);
        var shortEnd = Track(t, new DiagnosticStateOptions { InferS3Expiry = true, TraceEndNanoseconds = 3_000 * Ms });
        Assert.DoesNotContain(shortEnd.Changes, c => c.Inferred);
        var noEnd = Track(t, new DiagnosticStateOptions { InferS3Expiry = true });
        Assert.DoesNotContain(noEnd.Changes, c => c.Inferred);
    }

    [Fact]
    public void DefaultSessionNeverExpires()
    {
        var t = new TraceBuilder().At(0);
        t.UdsExchange(Req, Resp, [0x10, 0x01], SessionOk1).Advance(30_000);
        t.UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41]);
        Assert.DoesNotContain(Track(t, new DiagnosticStateOptions { InferS3Expiry = true }).Changes, c => c.Inferred);
    }

    [Fact]
    public void CustomS3IsHonoured()
    {
        var t = new TraceBuilder().At(0);
        Extended(t).Advance(3_000);
        t.UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41]);
        Assert.DoesNotContain(Track(t, new DiagnosticStateOptions { InferS3Expiry = true }).Changes, c => c.Inferred);
        Assert.Contains(Track(t, new DiagnosticStateOptions { InferS3Expiry = true, S3ServerMilliseconds = 1000 }).Changes, c => c.Inferred);
    }

    [Fact]
    public void ExpiryLocksSecurityAndResetsInferredState()
    {
        var t = new TraceBuilder().At(0);
        Extended(t).Advance(50);
        t.UdsExchange(Req, Resp, [0x27, 0x01], [0x67, 0x01, 1, 2, 3, 4]).Advance(20);
        t.UdsExchange(Req, Resp, [0x27, 0x02, 9, 9, 9, 9], [0x67, 0x02]).Advance(20_000);
        t.UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41]);
        var tracker = Track(t, new DiagnosticStateOptions { InferS3Expiry = true });
        var ecu = EcuOf(t);
        Assert.Equal(1, tracker.StateAt(ecu, 1_000 * Ms).SecurityLevel);
        Assert.Equal(0, tracker.StateAt(ecu, 30_000 * Ms).SecurityLevel);
    }

    [Fact]
    public void S3IsPerEcu()
    {
        var t = new TraceBuilder().At(0);
        Extended(t, Req, Resp);
        Extended(t, Req2, Resp2);
        for (var i = 0; i < 6; i++) t.Advance(2_000).UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41]);
        var tracker = Track(t, new DiagnosticStateOptions { InferS3Expiry = true, TraceEndNanoseconds = 13_000 * Ms });
        var fall = Assert.Single(tracker.Changes, c => c.Kind == DiagnosticStateChangeKind.SessionFallbackInferred);
        Assert.NotEqual(EcuOf(t), fall.Ecu);
    }

    // ----------------------------------------------------------------- lanes
    [Fact]
    public void LanesFormSegmentsAndStartOnlyAtObservations()
    {
        var t = new TraceBuilder().At(0);
        Extended(t).Advance(100);
        t.UdsExchange(Req, Resp, [0x28, 0x03, 0x01], [0x68, 0x03]).Advance(100);
        t.UdsExchange(Req, Resp, [0x11, 0x01], [0x51, 0x01]);
        var segments = EcuStateLanes.Build(Track(t).Changes);
        var session = segments.Where(s => s.Lane == EcuStateLaneKind.Session).ToList();
        Assert.Equal(2, session.Count);
        Assert.Contains("Extended", session[0].State);
        Assert.NotNull(session[0].EndNanoseconds);
        Assert.Null(session[1].EndNanoseconds);
        var comm = segments.Where(s => s.Lane == EcuStateLaneKind.Communication).ToList();
        Assert.Equal(2, comm.Count);
        Assert.Equal("Rx and Tx disabled", comm[0].State);
        Assert.Equal("Rx and Tx enabled", comm[1].State);
        Assert.DoesNotContain(segments, s => s.Lane == EcuStateLaneKind.DtcSetting);
    }

    [Fact]
    public void InferredFallbackAppearsAsInferredSegment()
    {
        var t = new TraceBuilder().At(0);
        Extended(t).Advance(9_000);
        t.UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41]);
        var segments = EcuStateLanes.Build(Track(t, new DiagnosticStateOptions { InferS3Expiry = true }).Changes);
        Assert.Contains(segments, s => s.Lane == EcuStateLaneKind.Session && s.Inferred && s.State.StartsWith("Default"));
    }

    [Fact]
    public void EmptyChangesProduceNoSegments() => Assert.Empty(EcuStateLanes.Build([]));

    [Fact]
    public void LaneNamesAreStable()
    {
        Assert.Equal("Programming session (0x02)", EcuStateLanes.SessionName(2));
        Assert.Equal("Session 0x40", EcuStateLanes.SessionName(0x40));
        Assert.Equal("Rx enabled, Tx disabled", EcuStateLanes.CommunicationState(1));
    }

    // ----------------------------------------------------------------- detector
    [Fact]
    public void DetectorEmitsTheStateTimeline()
    {
        var t = new TraceBuilder().At(0);
        Extended(t).Advance(50);
        t.UdsExchange(Req, Resp, [0x27, 0x01], [0x67, 0x01, 1, 2, 3, 4]).Advance(20);
        t.UdsExchange(Req, Resp, [0x27, 0x02, 9, 9, 9, 9], [0x67, 0x02]).Advance(50);
        t.UdsExchange(Req, Resp, [0x28, 0x03, 0x01], [0x68, 0x03]).Advance(50);
        t.UdsExchange(Req, Resp, [0x85, 0x02], [0xC5, 0x02]).Advance(50);
        t.UdsExchange(Req, Resp, [0x11, 0x01], [0x51, 0x01]);
        var events = Run(new EcuStateDetector(), t);
        var kinds = events.Select(e => e.KindId).ToList();
        foreach (var expected in new[]
                 {
                     EcuStateDetector.SessionKind, EcuStateDetector.SecurityUnlockedKind, EcuStateDetector.CommunicationKind,
                     EcuStateDetector.DtcSettingKind, EcuStateDetector.ResetKind, EcuStateDetector.SecurityLockedKind,
                     EcuStateDetector.CommunicationRestoredKind, EcuStateDetector.DtcSettingRestoredKind
                 })
            Assert.Contains(expected, kinds);
        Assert.All(events, e => Assert.Equal(VehicleEventCategory.DiagnosticState, e.Category));
        Assert.All(events.Where(e => e.KindId != EcuStateDetector.S3ExpiredKind), e => Assert.False(e.IsInferred));
    }

    [Fact]
    public void DetectorMarksS3ExpiryAsInferred()
    {
        var t = new TraceBuilder().At(0);
        Extended(t).Advance(9_000);
        t.UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41]);
        var e = Assert.Single(Run(new EcuStateDetector(), t), x => x.KindId == EcuStateDetector.S3ExpiredKind);
        Assert.Equal(VehicleEventConfidence.Inferred, e.Confidence);
        Assert.Contains("inferred", e.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DetectorDoesNotReportLockWhenNeverUnlocked()
    {
        var t = new TraceBuilder().At(0);
        Extended(t).Advance(50);
        t.UdsExchange(Req, Resp, [0x11, 0x01], [0x51, 0x01]);
        var events = Run(new EcuStateDetector(), t);
        Assert.DoesNotContain(events, e => e.KindId == EcuStateDetector.SecurityLockedKind);
    }

    [Fact]
    public void DetectorIsQuietWithoutDiagnosticTraffic()
    {
        Assert.Empty(Run(new EcuStateDetector(), new TraceBuilder()));
        Assert.Empty(Run(new EcuStateDetector(), new TraceBuilder().At(0).Periodic(0x100, [1], 5, 10)));
    }

    [Fact]
    public void DetectorIsRegisteredDeterministicAndCancellable()
    {
        var t = new TraceBuilder().At(0);
        Extended(t);
        AssertRegistered<EcuStateDetector>(VehicleEventSlots.EcuState);
        AssertDeterministic(new EcuStateDetector(), t);
        AssertCancellable(new EcuStateDetector(), t);
    }

    [Fact]
    public void MultiEcuStatesAreIndependent()
    {
        var t = new TraceBuilder().At(0);
        Extended(t, Req, Resp);
        t.Advance(10).UdsExchange(Req2, Resp2, [0x10, 0x02], [0x50, 0x02, 0x00, 0x32, 0x01, 0xF4]);
        var tracker = Track(t);
        var all = Transactions(t);
        var a = all[0].Endpoint.Ecu;
        var b = all[1].Endpoint.Ecu;
        Assert.NotEqual(a, b);
        Assert.Equal(3, tracker.StateAt(a, long.MaxValue).Session);
        Assert.Equal(2, tracker.StateAt(b, long.MaxValue).Session);
    }
}
