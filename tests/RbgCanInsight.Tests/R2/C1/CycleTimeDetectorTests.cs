using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Dbc;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B1.B1TestSupport;

namespace RbgCanInsight.Tests.R2.C1;

public sealed class CycleTimeDetectorTests
{
    private static readonly CycleTimeDetector Detector = new();
    private static readonly byte[] Payload = [1, 2, 3, 4, 5, 6, 7, 8];

    private static VehicleEventServices Dbc(int? cycleMs, uint id = 0x100, string? timeout = null, int? channel = null)
    {
        var attributes = timeout is null ? null : new[] { new DbcSourceAttribute("GenMsgTimeout", timeout) };
        var message = new DbcMessage(id, "Speed", 8, "ECM", false, [], NominalCycleTimeMilliseconds: cycleMs,
            Attributes: attributes);
        var db = new DbcDatabase("Synthetic", new Dictionary<uint, DbcMessage> { [id] = message });
        return VehicleEventServices.Empty.With(new VehicleEventDatabases([db]));
    }

    private static VehicleEventServices Learn(CycleTimingSettings? s = null) =>
        VehicleEventServices.Empty.With(s ?? new CycleTimingSettings { LearnPeriods = true });

    private static List<CanFrame> Periodic(int count, double period = 10, double start = 0) =>
        new TraceBuilder().At(start).Periodic(0x100, Payload, count, period).ToFrames();

    [Fact]
    public void Registered() => AssertRegistered<CycleTimeDetector>(VehicleEventSlots.CycleTiming);

    [Fact]
    public void EmptyTrace_NoEvents() => Assert.Empty(Run(Detector, [], Dbc(10)));

    [Fact]
    public void NoDatabaseAndNoLearning_NoEvents() =>
        Assert.Empty(Run(Detector, new TraceBuilder().At(0).Periodic(0x100, Payload, 10, 10).Silence(500)
            .Periodic(0x100, Payload, 3, 10).ToFrames()));

    [Fact]
    public void PeriodicWithJitter_NoEvents()
    {
        var b = new TraceBuilder().At(0);
        var jitter = new[] { 0.0, 1.5, -1.0, 1.9, -1.9, 0.5 };
        for (var i = 0; i < 60; i++) b.Frame(0x100, Payload).Advance(10 + jitter[i % jitter.Length]);
        Assert.Empty(Run(Detector, b.ToFrames(), Dbc(10)));
    }

    [Fact]
    public void LateFrame_ProducesOneLateEvent()
    {
        var frames = new TraceBuilder().At(0).Periodic(0x100, Payload, 5, 10).Advance(15).Periodic(0x100, Payload, 5, 10).ToFrames();
        var e = Assert.Single(Run(Detector, frames, Dbc(10)));
        Assert.Equal(CycleTimeDetector.LateKind, e.KindId);
        Assert.Equal(VehicleEventCategory.BusState, e.Category);
        Assert.Equal(VehicleEventSeverity.Warning, e.Severity);
        Assert.Equal(VehicleEventConfidence.Observed, e.Confidence);
        Assert.Equal(5, e.PrimaryFrameIndex);
        Assert.Contains("Speed", e.Description);
    }

    [Fact]
    public void Dropout_YieldsTimeoutAndReappearanceWithOutage()
    {
        var frames = new TraceBuilder().At(0).Periodic(0x100, Payload, 5, 10).Advance(200).Periodic(0x100, Payload, 5, 10).ToFrames();
        var events = Run(Detector, frames, Dbc(10));
        Assert.Equal([CycleTimeDetector.TimeoutKind, CycleTimeDetector.ReappearKind], events.Select(e => e.KindId));
        Assert.Equal(40_000_000L + 30_000_000L, events[0].TimestampNanoseconds); // last frame at 40 ms + 3 cycles
        Assert.Equal(VehicleEventSeverity.Error, events[0].Severity);
        Assert.Contains("210", events[1].Description);
        Assert.Equal(5, events[1].PrimaryFrameIndex);
    }

    [Fact]
    public void DeadMessage_YieldsOnlyOneTimeoutEvent()
    {
        // Another message keeps the channel alive for 2 s while 0x100 stops after 5 frames.
        var b = new TraceBuilder().At(0).Periodic(0x100, Payload, 5, 10);
        b.At(0).Periodic(0x200, Payload, 200, 10);
        var events = Run(Detector, b.ToFrames(), Dbc(10));
        var e = Assert.Single(events);
        Assert.Equal(CycleTimeDetector.TimeoutKind, e.KindId);
        Assert.Contains("never reappeared", e.Description);
    }

    [Fact]
    public void DeadMessage_AtOwnTraceEnd_NoTimeoutBelowThreshold()
    {
        var frames = new TraceBuilder().At(0).Periodic(0x100, Payload, 5, 10).ToFrames();
        Assert.Empty(Run(Detector, frames, Dbc(10)));
    }

    [Fact]
    public void Burst_ProducesOneEarlyEventPerBurst()
    {
        var b = new TraceBuilder().At(0).Periodic(0x100, Payload, 5, 10);
        b.Periodic(0x100, Payload, 8, 2).Periodic(0x100, Payload, 5, 10).Periodic(0x100, Payload, 8, 2);
        var early = Run(Detector, b.ToFrames(), Dbc(10)).Where(e => e.KindId == CycleTimeDetector.EarlyKind).ToList();
        Assert.Equal(2, early.Count);
    }

    [Fact]
    public void ShortEarlyRun_BelowBurstMinimum_NoEvent()
    {
        var b = new TraceBuilder().At(0).Periodic(0x100, Payload, 5, 10).Periodic(0x100, Payload, 2, 2)
            .Periodic(0x100, Payload, 5, 10);
        Assert.DoesNotContain(Run(Detector, b.ToFrames(), Dbc(10)), e => e.KindId == CycleTimeDetector.EarlyKind);
    }

    [Fact]
    public void EarlyReporting_CanBeDisabled()
    {
        var b = new TraceBuilder().At(0).Periodic(0x100, Payload, 5, 10).Periodic(0x100, Payload, 8, 2);
        var services = Dbc(10).With(new CycleTimingSettings { ReportEarly = false });
        Assert.Empty(Run(Detector, b.ToFrames(), services));
    }

    [Fact]
    public void DbcTimeoutAttribute_OverridesFactor()
    {
        // A 25 ms interval is late with the default 3 x 10 ms timeout, but a timeout with GenMsgTimeout = 20 ms.
        var frames = new TraceBuilder().At(0).Periodic(0x100, Payload, 5, 10).Advance(15).Periodic(0x100, Payload, 3, 10).ToFrames();
        var withAttribute = Run(Detector, frames, Dbc(10, timeout: "20"));
        Assert.Contains(withAttribute, e => e.KindId == CycleTimeDetector.TimeoutKind);
        var without = Run(Detector, frames, Dbc(10));
        Assert.DoesNotContain(without, e => e.KindId == CycleTimeDetector.TimeoutKind);
        Assert.Contains(without, e => e.KindId == CycleTimeDetector.LateKind);
    }

    [Fact]
    public void LearnedPeriod_FlagsAndInfersEvents()
    {
        var frames = new TraceBuilder().At(0).Periodic(0x100, Payload, 20, 10).Advance(100).Periodic(0x100, Payload, 5, 10).ToFrames();
        var events = Run(Detector, frames, Learn());
        Assert.Equal([CycleTimeDetector.TimeoutKind, CycleTimeDetector.ReappearKind], events.Select(e => e.KindId));
        Assert.All(events, e => Assert.Equal(VehicleEventConfidence.Inferred, e.Confidence));
        Assert.All(events, e => Assert.Contains("inferred from the first frames", e.Description));
    }

    [Fact]
    public void LearnedPeriod_RejectedForEventTriggeredMessage()
    {
        var b = new TraceBuilder().At(0);
        var gaps = new[] { 3.0, 80, 7, 250, 12, 41, 5, 130, 9, 300, 60, 2, 500 };
        foreach (var g in gaps) b.Frame(0x100, Payload).Advance(g);
        Assert.Empty(Run(Detector, b.ToFrames(), Learn()));
    }

    [Fact]
    public void DbcMessageWithoutCycle_IsEventTriggered()
    {
        var b = new TraceBuilder().At(0).Periodic(0x100, Payload, 5, 10).Advance(900).Periodic(0x100, Payload, 5, 10);
        Assert.Empty(Run(Detector, b.ToFrames(), Dbc(null)));
    }

    [Fact]
    public void Channels_AreIsolated()
    {
        var b = new TraceBuilder().At(0).OnChannel(0).Periodic(0x100, Payload, 30, 10);
        b.At(0).OnChannel(1).Periodic(0x100, Payload, 5, 10).Advance(150).Periodic(0x100, Payload, 5, 10);
        var events = Run(Detector, b.ToFrames(), Dbc(10));
        Assert.All(events, e => Assert.Contains("CAN 2", e.Source));
        Assert.Contains(events, e => e.KindId == CycleTimeDetector.TimeoutKind);
    }

    [Fact]
    public void AmbiguousDatabases_StaySilent()
    {
        var one = ((VehicleEventDatabases)Dbc(10).Get<VehicleEventDatabases>()!).Databases[0];
        var two = Dbc(20).Get<VehicleEventDatabases>()!.Databases[0];
        var services = VehicleEventServices.Empty.With(new VehicleEventDatabases([one, two]));
        var frames = new TraceBuilder().At(0).Periodic(0x100, Payload, 5, 10).Advance(500).Periodic(0x100, Payload, 3, 10).ToFrames();
        Assert.Empty(Run(Detector, frames, services));
    }

    [Fact]
    public void ErrorAndRemoteFrames_Ignored()
    {
        var b = new TraceBuilder().At(0).Periodic(0x100, Payload, 5, 10);
        b.ErrorFrame().Advance(10).Periodic(0x100, Payload, 5, 10);
        // The error frame is skipped: only the 20 ms interval around it is late, nothing else is reported.
        var e = Assert.Single(Run(Detector, b.ToFrames(), Dbc(10)));
        Assert.Equal(CycleTimeDetector.LateKind, e.KindId);
    }

    [Fact]
    public void EventBudget_CapsEventsButCountersStayComplete()
    {
        var b = new TraceBuilder().At(0);
        for (var i = 0; i < 40; i++) b.Frame(0x100, Payload).Advance(i % 2 == 0 ? 10 : 15);
        var services = Dbc(10).With(new CycleTimingSettings { MaxEventsPerMessage = 5 });
        var events = Run(Detector, b.ToFrames(), services);
        Assert.Equal(5, events.Count);
        var report = CycleTimeDetector.Analyze(Context(b.ToFrames(), services), CancellationToken.None);
        var counters = Assert.Single(report.Counters);
        Assert.Equal(19, counters.LateCount);
        Assert.Equal(14, counters.SuppressedEvents);
        Assert.Equal(40, counters.FrameCount);
    }

    [Fact]
    public void Counters_ReportOutage()
    {
        var frames = new TraceBuilder().At(0).Periodic(0x100, Payload, 5, 10).Advance(200).Periodic(0x100, Payload, 5, 10).ToFrames();
        var counters = Assert.Single(CycleTimeDetector.Analyze(Context(frames, Dbc(10)), CancellationToken.None).Counters);
        Assert.Equal(1, counters.TimeoutCount);
        Assert.Equal(210, counters.LongestOutageMilliseconds, 3);
        Assert.False(counters.Learned);
    }

    [Fact]
    public void DisabledOrInvalidSettings_Silent()
    {
        var frames = new TraceBuilder().At(0).Periodic(0x100, Payload, 5, 10).Advance(200).Periodic(0x100, Payload, 5, 10).ToFrames();
        Assert.Empty(Run(Detector, frames, Dbc(10).With(new CycleTimingSettings { Enabled = false })));
        Assert.Empty(Run(Detector, frames, Dbc(10).With(new CycleTimingSettings { TimeoutFactor = 0.5 })));
    }

    [Fact]
    public void Cancellation_Honoured() => AssertCancellable(Detector, Periodic(20000), Dbc(10));

    [Fact]
    public void Deterministic() =>
        AssertDeterministic(Detector,
            new TraceBuilder().At(0).Periodic(0x100, Payload, 5, 10).Advance(200).Periodic(0x100, Payload, 5, 10).ToFrames(), Dbc(10));

    [Fact]
    public void DefaultPipeline_RunsIt()
    {
        var frames = new TraceBuilder().At(0).Periodic(0x100, Payload, 5, 10).Advance(200).Periodic(0x100, Payload, 5, 10).ToFrames();
        var result = VehicleEventPipeline.Default.Run(Context(frames, Dbc(10)), CancellationToken.None);
        Assert.Contains(result, e => e.KindId == CycleTimeDetector.TimeoutKind && e.DetectorId == VehicleEventSlots.CycleTiming);
    }

    [Fact]
    public void Composer_AddsDefaultsAndProjectRoundTripsBackwardCompatible()
    {
        var services = VehicleEventServicesComposer.Compose(null, null, null, null);
        Assert.NotNull(services.Get<CycleTimingSettings>());

        var custom = new VehicleEventSettings { CycleTiming = new CycleTimingSettings { TimeoutFactor = 5, LearnPeriods = true } };
        var stored = ProjectVehicleEventSettings.FromSettings(custom);
        var back = ProjectVehicleEventSettings.ToSettings(stored);
        Assert.Equal(5, back.CycleTiming.TimeoutFactor);
        Assert.True(back.CycleTiming.LearnPeriods);

        // Old project (no cycle timing block) and invalid stored value both give defaults.
        Assert.Equal(new CycleTimingSettings(), ProjectVehicleEventSettings.ToSettings(new ProjectVehicleEventSettings()).CycleTiming);
        var bad = new ProjectVehicleEventSettings { CycleTiming = new ProjectCycleTimingSettings { TimeoutFactor = -3 } };
        Assert.Equal(new CycleTimingSettings(), ProjectVehicleEventSettings.ToSettings(bad).CycleTiming);
    }
}
