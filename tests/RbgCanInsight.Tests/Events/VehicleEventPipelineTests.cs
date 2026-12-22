using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.Events;

public sealed class VehicleEventPipelineTests
{
    private sealed class Fixed(params VehicleEvent[] events) : IVehicleEventDetector
    {
        public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken) => events;
    }

    private sealed class Throwing(Exception ex) : IVehicleEventDetector
    {
        public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken) => throw ex;
    }

    private sealed class Lambda(Func<VehicleEventContext, CancellationToken, IEnumerable<VehicleEvent>> f) : IVehicleEventDetector
    {
        public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken) => f(context, cancellationToken);
    }

    private static VehicleEventStage Stage(string slot, IVehicleEventDetector detector) =>
        new(VehicleEventSlots.Find(slot)!, detector);

    private static VehicleEvent Ev(long t, string kind = "t.k", VehicleEventCategory cat = VehicleEventCategory.BusState,
        int frame = 0, string desc = "e", string source = "") =>
        new(t, kind, cat, VehicleEventSeverity.Info, desc, [frame], source);

    private static VehicleEventContext Ctx(int frames = 4) =>
        new(new TraceBuilder().Periodic(0x100, [1], frames, 1).ToFrames(), []);

    [Fact]
    public void EmptyPipeline_GivesNoEvents() =>
        Assert.Empty(new VehicleEventPipeline(Array.Empty<VehicleEventStage>()).Run(Ctx()));

    [Fact]
    public void Events_AreSortedByTime()
    {
        var p = new VehicleEventPipeline([Stage(VehicleEventSlots.BusError, new Fixed(Ev(30), Ev(10), Ev(20)))]);
        Assert.Equal([10L, 20, 30], p.Run(Ctx()).Select(e => e.TimestampNanoseconds));
    }

    [Fact]
    public void SameTime_OrdersByCategoryThenFrame()
    {
        var p = new VehicleEventPipeline([Stage(VehicleEventSlots.BusError, new Fixed(
            Ev(5, cat: VehicleEventCategory.Conformance, frame: 0),
            Ev(5, cat: VehicleEventCategory.BusState, frame: 3),
            Ev(5, cat: VehicleEventCategory.BusState, frame: 1),
            Ev(5, cat: VehicleEventCategory.Nrc, frame: 2)))]);
        var result = p.Run(Ctx());
        Assert.Equal([VehicleEventCategory.Nrc, VehicleEventCategory.BusState, VehicleEventCategory.BusState,
            VehicleEventCategory.Conformance], result.Select(e => e.Category));
        Assert.Equal([1, 3], result.Where(e => e.Category == VehicleEventCategory.BusState).Select(e => e.PrimaryFrameIndex));
    }

    [Fact]
    public void FullTies_KeepSlotThenEmissionOrder()
    {
        var p = new VehicleEventPipeline([
            Stage(VehicleEventSlots.BusError, new Fixed(Ev(5, "a.one", desc: "A1"), Ev(5, "a.two", desc: "A2"))),
            Stage(VehicleEventSlots.PowerState, new Fixed(Ev(5, "b.one", desc: "B1")))]);
        Assert.Equal(["A1", "A2", "B1"], p.Run(Ctx()).Select(e => e.Description));
    }

    [Fact]
    public void Output_IsDeterministicAcrossRuns()
    {
        var p = new VehicleEventPipeline([Stage(VehicleEventSlots.BusError, new Fixed(Ev(3), Ev(1), Ev(2)))]);
        Assert.Equal(p.Run(Ctx()), p.Run(Ctx()));
    }

    [Fact]
    public void DetectorId_IsStampedWhenEmpty()
    {
        var p = new VehicleEventPipeline([Stage(VehicleEventSlots.BusError, new Fixed(Ev(1)))]);
        Assert.Equal(VehicleEventSlots.BusError, p.Run(Ctx()).Single().DetectorId);
    }

    [Fact]
    public void DetectorId_SetByTheDetectorIsKept()
    {
        var p = new VehicleEventPipeline([Stage(VehicleEventSlots.BusError, new Fixed(Ev(1) with { DetectorId = "custom" }))]);
        Assert.Equal("custom", p.Run(Ctx()).Single().DetectorId);
    }

    [Fact]
    public void IdenticalEventsFromTwoDetectors_AreReducedToTheEarlierSlot()
    {
        var p = new VehicleEventPipeline([
            Stage(VehicleEventSlots.BusError, new Fixed(Ev(1))),
            Stage(VehicleEventSlots.PowerState, new Fixed(Ev(1)))]);
        Assert.Equal(VehicleEventSlots.BusError, p.Run(Ctx()).Single().DetectorId);
    }

    [Fact]
    public void RepeatsInsideOneDetector_AreKept()
    {
        var p = new VehicleEventPipeline([Stage(VehicleEventSlots.BusError, new Fixed(Ev(1), Ev(1)))]);
        Assert.Equal(2, p.Run(Ctx()).Count);
    }

    [Fact]
    public void EventsThatDifferInAnyKeyField_AreNotDeduplicated()
    {
        var p = new VehicleEventPipeline([
            Stage(VehicleEventSlots.BusError, new Fixed(Ev(1))),
            Stage(VehicleEventSlots.PowerState, new Fixed(Ev(1, "t.other"), Ev(1, desc: "x"), Ev(1, source: "s"), Ev(1, frame: 2), Ev(2)))]);
        Assert.Equal(6, p.Run(Ctx()).Count);
    }

    [Fact]
    public void FailingDetector_IsIsolatedAndReported()
    {
        var p = new VehicleEventPipeline([
            Stage(VehicleEventSlots.BusError, new Throwing(new InvalidOperationException("boom"))),
            Stage(VehicleEventSlots.PowerState, new Fixed(Ev(1)))]);
        var result = p.RunDetailed(Ctx());
        Assert.Single(result.Events);
        var failure = Assert.Single(result.Failures);
        Assert.Equal(VehicleEventSlots.BusError, failure.SlotId);
        Assert.Equal("boom", failure.Message);
    }

    [Fact]
    public void LazyEnumerationFailure_IsIsolatedToo()
    {
        static IEnumerable<VehicleEvent> Bad() { yield return Ev(1); throw new InvalidOperationException("late"); }
        var p = new VehicleEventPipeline([Stage(VehicleEventSlots.BusError, new Lambda((_, _) => Bad()))]);
        var result = p.RunDetailed(Ctx());
        Assert.Empty(result.Events);
        Assert.Single(result.Failures);
    }

    [Fact]
    public void Cancellation_IsNotSwallowed()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var p = new VehicleEventPipeline([Stage(VehicleEventSlots.BusError, new Fixed(Ev(1)))]);
        Assert.Throws<OperationCanceledException>(() => p.Run(Ctx(), cts.Token));
    }

    [Fact]
    public void CancellationInsideADetector_Propagates()
    {
        using var cts = new CancellationTokenSource();
        var p = new VehicleEventPipeline([Stage(VehicleEventSlots.BusError,
            new Lambda((_, ct) => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return []; }))]);
        Assert.Throws<OperationCanceledException>(() => p.Run(Ctx(), cts.Token));
    }

    [Fact]
    public void NullEventsFromADetector_AreIgnored()
    {
        var p = new VehicleEventPipeline([Stage(VehicleEventSlots.BusError, new Lambda((_, _) => new VehicleEvent[] { null!, Ev(1) }))]);
        Assert.Single(p.Run(Ctx()));
    }

    [Fact]
    public void DetectorsReceiveTheContextAndServices()
    {
        VehicleEventContext? seen = null;
        var p = new VehicleEventPipeline([Stage(VehicleEventSlots.BusError, new Lambda((c, _) => { seen = c; return []; }))]);
        var ctx = new VehicleEventContext([], [], services: VehicleEventServices.Empty.With("db"));
        p.Run(ctx);
        Assert.Same(ctx, seen);
        Assert.Equal("db", seen!.Services.Get<string>());
    }

    [Fact]
    public void StubStages_AreSkipped()
    {
        var p = new VehicleEventPipeline([new VehicleEventStage(VehicleEventSlots.Find(VehicleEventSlots.BusError)!, null),
            Stage(VehicleEventSlots.PowerState, new Fixed(Ev(1)))]);
        Assert.Single(p.Stages);
    }

    [Fact]
    public void Null_IsRejected()
    {
        Assert.Throws<ArgumentNullException>(() => new VehicleEventPipeline((VehicleEventDetectorRegistry)null!));
        Assert.Throws<ArgumentNullException>(() => new VehicleEventPipeline((IEnumerable<VehicleEventStage>)null!));
        Assert.Throws<ArgumentNullException>(() => VehicleEventPipeline.Default.Run(null!));
    }

    [Fact]
    public void RegistryPipeline_RunsFakeDetectorsClaimedByAttribute()
    {
        var registry = VehicleEventDetectorRegistry.FromTypes([typeof(VehicleEventRegistryTests.ClaimsBusError)]);
        var pipeline = new VehicleEventPipeline(registry);
        Assert.Single(pipeline.Stages);
        Assert.Empty(pipeline.Run(Ctx()));
    }

    [Fact]
    public void CorePipeline_ContainsOnlyCoreStages() =>
        Assert.All(VehicleEventPipeline.Core.Stages, s => Assert.True(s.Slot.IsCore));

    [Fact]
    public void DefaultPipeline_StartsWithTheCoreStages() =>
        Assert.Equal(VehicleEventPipeline.Core.Stages.Select(s => s.Slot.Id),
            VehicleEventPipeline.Default.Stages.Take(3).Select(s => s.Slot.Id));

    [Fact]
    public void DefaultPipeline_EmptyTrace_GivesNoEvents() =>
        Assert.Empty(VehicleEventPipeline.Default.Run(new VehicleEventContext([], [])));

    [Fact]
    public void LargeInput_StaysBoundedAndCancellable()
    {
        var frames = new TraceBuilder().Periodic(0x100, [1, 2], 50_000, 1).ToFrames();
        var result = VehicleEventPipeline.Core.Run(new VehicleEventContext(frames, []));
        Assert.Empty(result);
    }
}
