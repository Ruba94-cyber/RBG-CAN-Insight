using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Dbc;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B1.B1TestSupport;

namespace RbgCanInsight.Tests.R2.C1;

public sealed class DriveCycleTests
{
    private static DbcDatabase Database() => new("Synthetic", new Dictionary<uint, DbcMessage>
    {
        [0x321] = new(0x321, "Body", 8, "BCM", false,
        [
            new DbcSignal("Ignition", 0, 8, DbcByteOrder.Intel, false, 1, 0, 0, 255, "", ""),
            new DbcSignal("EngineSpeed", 8, 16, DbcByteOrder.Intel, false, 1, 0, 0, 8000, "rpm", "")
        ])
    });

    /// <summary>One frame per step: (ignition value, rpm), 100 ms apart, starting at <paramref name="startMs"/>.</summary>
    private static TraceBuilder Steps(TraceBuilder b, params (byte Ignition, ushort Rpm)[] steps)
    {
        foreach (var (ign, rpm) in steps)
            b.Frame(0x321, [ign, (byte)rpm, (byte)(rpm >> 8), 0, 0, 0, 0, 0]).Advance(100);
        return b;
    }

    private static (IReadOnlyList<CanFrame> Frames, DriveCycleInputs Inputs, DriveCycleSettings Settings) Setup(
        TraceBuilder b, bool ignition = true, bool engine = true)
    {
        var frames = b.ToFrames();
        var timelines = SignalTimelineBuilder.Build(frames, [Database()]);
        var ign = timelines.Where(t => t.Signal.Name == "Ignition" && ignition).ToArray();
        var eng = timelines.Where(t => t.Signal.Name == "EngineSpeed" && engine).ToArray();
        return (frames, new DriveCycleInputs(ign, eng), new DriveCycleSettings());
    }

    private static TraceBuilder TwoCycleTrace()
    {
        var b = new TraceBuilder().At(0);
        Steps(b, (0, 0), (2, 0), (2, 0), (2, 800), (2, 850), (2, 0), (0, 0), (0, 0));      // cycle 1: ign on, engine run
        Steps(b, (0, 0), (2, 0), (2, 0), (0, 0));                                          // cycle 2: no engine
        return b;
    }

    [Fact]
    public void TwoIgnitionCycles_AreSegmentedWithEngineAndLookups()
    {
        var (frames, inputs, settings) = Setup(TwoCycleTrace());
        var model = DriveCycleSegmenter.Build(frames, [], settings, inputs);
        Assert.Equal(DriveCycleBasis.Ignition, model.Basis);
        Assert.Equal(2, model.Cycles.Count);
        var c1 = model.Cycles[0];
        Assert.Equal(1, c1.Number);
        Assert.True(c1.EngineRan);
        Assert.True(c1.EngineRunNanoseconds >= 100_000_000L);
        Assert.False(model.Cycles[1].EngineRan);
        Assert.False(c1.StartsBeforeTrace);
        Assert.False(c1.EndsAfterTrace);
        Assert.Equal(1, model.CycleNumberAt(3));
        Assert.Equal(0, model.CycleNumberAt(0));          // before ignition on
        Assert.Equal(2, model.CycleNumberAt(9));
        Assert.Equal(-1, model.CycleIndexAt(-5));
        Assert.Equal(1, model.CyclesAfter(c1.EndNanoseconds));
        Assert.Equal(0, model.CyclesAfter(c1.EndNanoseconds, engineRanOnly: true));
        Assert.Equal(1, model.CyclesAfter(-1, engineRanOnly: true));
    }

    [Fact]
    public void IgnitionOnAtTraceStartAndEnd_IsFlaggedTruncated()
    {
        var (frames, inputs, settings) = Setup(Steps(new TraceBuilder().At(0), (2, 0), (2, 0), (2, 0)));
        var cycle = Assert.Single(DriveCycleSegmenter.Build(frames, [], settings, inputs).Cycles);
        Assert.True(cycle.StartsBeforeTrace);
        Assert.True(cycle.EndsAfterTrace);
    }

    [Fact]
    public void EngineRunningAtItsFirstSample_IsFlaggedStartsBeforeTrace_EvenAfterTheFirstFrame()
    {
        // The trace starts with an unrelated frame; the engine signal appears 500 ms later already running.
        var b = new TraceBuilder().At(0).Frame(0x100, [1]).Advance(500);
        Steps(b, (0, 900), (0, 900), (0, 0));
        var (frames, inputs, settings) = Setup(b, ignition: false);
        var model = DriveCycleSegmenter.Build(frames, [], settings, inputs);
        Assert.Equal(DriveCycleBasis.Engine, model.Basis);
        Assert.True(Assert.Single(model.Cycles).StartsBeforeTrace);
    }

    [Fact]
    public void EngineOnly_ShortStallDoesNotSplitARun_AndLongOffDoes()
    {
        var b = new TraceBuilder().At(0);
        Steps(b, (0, 0), (0, 900), (0, 900), (0, 0), (0, 900), (0, 900), (0, 0));     // 100 ms dip: one run
        b.Advance(5000);
        Steps(b, (0, 900), (0, 900), (0, 0));
        var (frames, inputs, settings) = Setup(b, ignition: false);
        var model = DriveCycleSegmenter.Build(frames, [], settings, inputs);
        Assert.Equal(DriveCycleBasis.Engine, model.Basis);
        Assert.Equal(2, model.Cycles.Count);
        Assert.All(model.Cycles, c => Assert.True(c.EngineRan));
    }

    [Fact]
    public void NoSignals_FallsBackToBusSilence_Inferred()
    {
        var b = new TraceBuilder().At(0).Periodic(0x100, [1], 20, 10).Silence(20_000).Periodic(0x100, [1], 20, 10);
        var model = DriveCycleSegmenter.Build(b.ToFrames(), []);
        Assert.Equal(DriveCycleBasis.BusSilence, model.Basis);
        Assert.Equal(2, model.Cycles.Count);
        Assert.All(model.Cycles, c => Assert.True(c.IsInferred));
        Assert.True(model.Cycles[0].StartsBeforeTrace);
        Assert.True(model.Cycles[1].EndsAfterTrace);
    }

    [Fact]
    public void EmptyTrace_NoCycles()
    {
        Assert.Empty(DriveCycleSegmenter.Build([], []).Cycles);
        Assert.Equal(-1, DriveCycleModel.Empty.CycleIndexAt(0));
    }

    [Fact]
    public void TwoIgnitionSignals_OverlapIsOneCycle()
    {
        var frames = new TraceBuilder().At(0).Frame(0x321, [2, 0, 0, 0, 0, 0, 0, 0]).Advance(100)
            .Frame(0x321, [0, 0, 0, 0, 0, 0, 0, 0]).Advance(100).ToFrames();
        var timeline = SignalTimelineBuilder.Build(frames, [Database()]).First(t => t.Signal.Name == "Ignition");
        // The same signal twice (overlapping on-intervals) must not double count.
        var model = DriveCycleSegmenter.Build(frames, [], null, new DriveCycleInputs([timeline, timeline], []));
        Assert.Single(model.Cycles);
    }

    [Fact]
    public void ConversationAndErrorCounts_LandInTheirCycle()
    {
        var b = TwoCycleTrace();
        b.At(250).ErrorFrame();
        var (frames, inputs, settings) = Setup(b);
        var cycle1 = DriveCycleSegmenter.Build(frames, [], settings, inputs).Cycles[0];
        DiagnosticConversation Conv(long t, ConversationOutcomeKind kind, int dtcs) =>
            new(1, t, RecognitionProtocol.Uds, "ECU", "svc", "", "", default!, [], null, kind, DtcCount: dtcs);
        var convs = new[]
        {
            Conv(cycle1.StartNanoseconds + 1, ConversationOutcomeKind.Negative, 0),
            Conv(cycle1.StartNanoseconds + 2, ConversationOutcomeKind.Ok, 3),
            Conv(cycle1.EndNanoseconds + 50_000_000_000L, ConversationOutcomeKind.Negative, 0)
        };
        var model = DriveCycleSegmenter.Build(frames, convs, settings, inputs);
        Assert.Equal(2, model.Cycles[0].ConversationCount);
        Assert.Equal(1, model.Cycles[0].NrcCount);
        Assert.Equal(3, model.Cycles[0].DtcReported);
        Assert.Equal(1, model.Cycles[0].ErrorFrameCount);
        Assert.Equal(0, model.Cycles[1].NrcCount);
    }

    [Fact]
    public void Cancellation_IsHonoured()
    {
        var frames = new TraceBuilder().At(0).Periodic(0x100, [1], 9000, 10).ToFrames();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => DriveCycleSegmenter.Build(frames, [], cancellationToken: cts.Token));
    }

    // ------------------------------------------------------------------ detector

    private static readonly DriveCycleDetector Detector = new();

    [Fact]
    public void Detector_RegisteredAndEmitsStartEndForIgnitionCycles()
    {
        AssertRegistered<DriveCycleDetector>(VehicleEventSlots.DriveCycle);
        var (frames, inputs, settings) = Setup(TwoCycleTrace());
        var services = VehicleEventServices.Empty.With(settings).With(inputs);
        var events = Run(Detector, frames, services);
        Assert.Equal(4, events.Count);
        Assert.Equal([DriveCycleDetector.StartKind, DriveCycleDetector.EndKind, DriveCycleDetector.StartKind, DriveCycleDetector.EndKind],
            events.OrderBy(e => e.TimestampNanoseconds).Select(e => e.KindId));
        Assert.All(events, e => Assert.Equal(VehicleEventConfidence.Observed, e.Confidence));
        Assert.Contains("engine ran", events.First(e => e.KindId == DriveCycleDetector.EndKind).Description);
    }

    [Fact]
    public void Detector_SingleSilenceCycle_NoEvent_TwoCycles_InferredEvents()
    {
        Assert.Empty(Run(Detector, new TraceBuilder().At(0).Periodic(0x100, [1], 20, 10).ToFrames()));
        var two = new TraceBuilder().At(0).Periodic(0x100, [1], 5, 10).Silence(20_000).Periodic(0x100, [1], 5, 10).Silence(20_000)
            .Periodic(0x100, [1], 5, 10).ToFrames();
        var events = Run(Detector, two);
        Assert.NotEmpty(events);
        Assert.All(events, e => Assert.Equal(VehicleEventConfidence.Inferred, e.Confidence));
    }

    [Fact]
    public void Detector_EmptyAndCancelled()
    {
        Assert.Empty(Run(Detector, []));
        AssertCancellable(Detector, new TraceBuilder().At(0).Periodic(0x100, [1], 9000, 10).ToFrames());
    }

    // ------------------------------------------------------------------ DTC rows

    [Fact]
    public void DtcStoryRows_GetCycleAndObservedAgingHint()
    {
        var (frames, inputs, settings) = Setup(TwoCycleTrace());
        var model = DriveCycleSegmenter.Build(frames, [], settings, inputs);
        var step = new DtcStoryStep(model.Cycles[0].StartNanoseconds + 1, DtcStoryStepKind.Active, 0x09, "active", [3]);
        var story = new DtcStory(DtcProtocol.Uds, "ECU", 0x123456, "P1234", step.TimestampNanoseconds, step.TimestampNanoseconds,
            [step], 0, 0, false, 0x09);
        var plain = Assert.Single(DtcStoryRow.Build([story]));
        Assert.Equal(0, plain.CycleNumber);
        Assert.Equal("", plain.AgingHint);
        var row = Assert.Single(DtcStoryRow.Build([story], model));
        Assert.Equal(1, row.CycleNumber);
        Assert.Equal("cycle 1", row.CycleText);
        Assert.Equal(1, row.CyclesSinceLastReport);
        Assert.Equal(0, row.WarmUpCyclesSinceLastReport);
        Assert.Contains("observed only", row.AgingHint);
    }

    // ------------------------------------------------------------------ settings

    [Fact]
    public void Composer_ResolvesKeys_AndPersistenceRoundTrips()
    {
        var frames = TwoCycleTrace().ToFrames();
        var timelines = SignalTimelineBuilder.Build(frames, [Database()]);
        var ignKey = timelines.First(t => t.Signal.Name == "Ignition").Key;
        var settings = new VehicleEventSettings { DriveCycle = new DriveCycleSettings { IgnitionSignalKeys = [ignKey], EngineRunningThreshold = 500 } };
        var services = VehicleEventServicesComposer.Compose(settings, [Database()], null, timelines);
        Assert.Single(services.Get<DriveCycleInputs>()!.Ignition);
        Assert.Empty(services.Get<DriveCycleInputs>()!.Engine);
        Assert.Null(VehicleEventServicesComposer.Compose(null, null, null, null).Get<DriveCycleInputs>());

        var back = ProjectVehicleEventSettings.ToSettings(System.Text.Json.JsonSerializer.Deserialize<ProjectVehicleEventSettings>(
            System.Text.Json.JsonSerializer.Serialize(ProjectVehicleEventSettings.FromSettings(settings)))).DriveCycle;
        Assert.Equal([ignKey], back.IgnitionSignalKeys);
        Assert.Equal(500, back.EngineRunningThreshold);
        Assert.Equal(new DriveCycleSettings(), ProjectVehicleEventSettings.ToSettings(new ProjectVehicleEventSettings()).DriveCycle);
        var bad = new ProjectVehicleEventSettings { DriveCycle = new ProjectDriveCycleSettings { BusSilenceNanoseconds = 0, IgnitionSignalKeys = ["k"] } };
        var fixedUp = ProjectVehicleEventSettings.ToSettings(bad).DriveCycle;
        Assert.Equal(5_000_000_000L, fixedUp.BusSilenceNanoseconds);
        Assert.Equal(["k"], fixedUp.IgnitionSignalKeys);
    }
}
