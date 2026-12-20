using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Dbc;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B1.B1TestSupport;

namespace RbgCanInsight.Tests.Events.B1;

public sealed class PowerStateDetectorTests
{
    private static readonly PowerStateDetector Detector = new();

    internal static (IReadOnlyList<SignalTimeline> Timelines, DbcSignal Signal) Timelines(
        IReadOnlyList<CanFrame> frames, string signalName = "IgnitionStatus", string messageName = "Body",
        bool enumerated = true, double factor = 1)
    {
        var signal = new DbcSignal(signalName, 0, 8, DbcByteOrder.Intel, false, factor, 0, 0, 255, "", "ECM",
            ValueDescriptions: enumerated
                ? new Dictionary<long, string> { [0] = "Off", [1] = "Accessory", [2] = "On", [3] = "Start" }
                : null);
        var message = new DbcMessage(0x321, messageName, 8, "BCM", false, [signal]);
        var db = new DbcDatabase("Synthetic", new Dictionary<uint, DbcMessage> { [0x321] = message });
        return (SignalTimelineBuilder.Build(frames, [db]), signal);
    }

    private static List<CanFrame> IgnitionTrace(params byte[] values)
    {
        var b = new TraceBuilder().At(0);
        foreach (var v in values) b.Frame(0x321, [v, 0, 0, 0, 0, 0, 0, 0]).Advance(100);
        return b.ToFrames();
    }

    private static VehicleEventServices With(PowerStateSettings s) => VehicleEventServices.Empty.With(s);

    [Fact]
    public void Registered() => AssertRegistered<PowerStateDetector>(VehicleEventSlots.PowerState);

    [Fact]
    public void EmptyTrace_NoEvents() => Assert.Empty(Run(Detector, []));

    [Fact]
    public void ContinuousTraffic_NoEvents() =>
        Assert.Empty(Run(Detector, new TraceBuilder().At(0).Periodic(0x100, [1], 500, 10).ToFrames()));

    [Fact]
    public void Silence_ProducesInferredSleepAndWake()
    {
        var frames = new TraceBuilder().At(0).Periodic(0x100, [1], 10, 10).Silence(30_000).Periodic(0x200, [1], 5, 10)
            .ToFrames();
        var events = Run(Detector, frames);
        Assert.Equal([PowerStateDetector.BusSleepKind, PowerStateDetector.WakeUpKind], events.Select(e => e.KindId));
        Assert.All(events, e => Assert.Equal(VehicleEventConfidence.Inferred, e.Confidence));
        Assert.All(events, e => Assert.Contains("inferred", e.Description));
        Assert.Equal([9, 10], events[0].FrameIndices);
        Assert.Equal([10, 9], events[1].FrameIndices);
        Assert.Contains("id 0x200", events[1].Description);
        Assert.True(events[1].TimestampNanoseconds > events[0].TimestampNanoseconds);
    }

    [Fact]
    public void Silence_BoundaryAtThreshold()
    {
        var below = new TraceBuilder().At(0).Frame(0x100, [1]).Advance(4999).Frame(0x100, [1]).ToFrames();
        Assert.Empty(Run(Detector, below));
        var at = new TraceBuilder().At(0).Frame(0x100, [1]).Advance(5000).Frame(0x100, [1]).ToFrames();
        Assert.Equal(2, Run(Detector, at).Count);
    }

    [Fact]
    public void CustomSilenceThreshold_AndDisable()
    {
        var frames = new TraceBuilder().At(0).Frame(0x100, [1]).Advance(1500).Frame(0x100, [1]).ToFrames();
        Assert.Equal(2, Run(Detector, frames, With(new PowerStateSettings { BusSilenceNanoseconds = 1_000_000_000 })).Count);
        Assert.Empty(Run(Detector, frames, With(new PowerStateSettings { BusSilenceNanoseconds = 0 })));
    }

    [Fact]
    public void MultipleSleepWakeCycles_AreAllReported()
    {
        var b = new TraceBuilder().At(0);
        for (var cycle = 0; cycle < 3; cycle++) b.Periodic(0x100, [1], 5, 10).Silence(20_000);
        b.Periodic(0x100, [1], 5, 10);
        Assert.Equal(6, Run(Detector, b.ToFrames()).Count);
    }

    [Fact]
    public void MinutesAreFormatted()
    {
        var frames = new TraceBuilder().At(0).Frame(0x100, [1]).Advance(180_000).Frame(0x100, [1]).ToFrames();
        Assert.Contains("3.0 min", Run(Detector, frames)[0].Description);
    }

    [Fact]
    public void StateSignal_ValueChanges_UseEnumNames()
    {
        var frames = IgnitionTrace(0, 0, 1, 2, 2, 3, 2, 0);
        var (timelines, _) = Timelines(frames);
        var events = Run(Detector, frames, With(new PowerStateSettings { StateSignals = timelines }))
            .Where(e => e.KindId == PowerStateDetector.StateChangeKind).ToList();
        Assert.Equal(
            ["IgnitionStatus: Off (0) -> Accessory (1)", "IgnitionStatus: Accessory (1) -> On (2)",
             "IgnitionStatus: On (2) -> Start (3)", "IgnitionStatus: Start (3) -> On (2)", "IgnitionStatus: On (2) -> Off (0)"],
            events.Select(e => e.Description));
        Assert.All(events, e => Assert.Equal(VehicleEventConfidence.Observed, e.Confidence));
        Assert.Equal([2, 1], events[0].FrameIndices);
        Assert.Equal("IgnitionStatus", events[0].Source);
    }

    [Fact]
    public void StateSignal_WithoutEnum_FallsBackToNumbers()
    {
        var frames = IgnitionTrace(0, 5);
        var (timelines, _) = Timelines(frames, enumerated: false);
        var e = Assert.Single(Run(Detector, frames, With(new PowerStateSettings { StateSignals = timelines })));
        Assert.Equal("IgnitionStatus: 0 -> 5", e.Description);
    }

    [Fact]
    public void StateSignal_WithScaling_MapsBackToRawForNames()
    {
        var frames = IgnitionTrace(0, 2);
        var (timelines, _) = Timelines(frames, factor: 0.5);
        var e = Assert.Single(Run(Detector, frames, With(new PowerStateSettings { StateSignals = timelines })));
        Assert.Equal("IgnitionStatus: Off (0) -> On (1)", e.Description);
    }

    [Fact]
    public void StateSignal_Constant_NoEvents()
    {
        var frames = IgnitionTrace(2, 2, 2, 2);
        var (timelines, _) = Timelines(frames);
        Assert.Empty(Run(Detector, frames, With(new PowerStateSettings { StateSignals = timelines })));
    }

    [Fact]
    public void SignalsNotConfirmed_AreNeverUsed_EvenWhenNamedLikeIgnition()
    {
        var frames = IgnitionTrace(0, 2, 0);
        Assert.Empty(Run(Detector, frames));
        Assert.Empty(Run(Detector, frames, With(new PowerStateSettings())));
    }

    [Fact]
    public void StateSignal_ChangeCapIsHonoured()
    {
        var values = Enumerable.Range(0, 50).Select(i => (byte)(i % 2)).ToArray();
        var frames = IgnitionTrace(values);
        var (timelines, _) = Timelines(frames);
        var events = Run(Detector, frames,
            With(new PowerStateSettings { StateSignals = timelines, MaxChangesPerSignal = 10 }));
        Assert.Equal(10, events.Count);
    }

    // ---------------------------------------------------------------------------------------- diagnostics

    private static VehicleEventContext DiagContext(IReadOnlyList<CanFrame> frames, VehicleEventServices? services = null) =>
        new(frames, EventScenarios.Conversations(frames), null, VehicleEventContext.DefaultGapThresholdNanoseconds, services);

    private static List<VehicleEvent> RunDiag(IReadOnlyList<CanFrame> frames, VehicleEventServices? services = null)
    {
        var events = Detector.Detect(DiagContext(frames, services), CancellationToken.None).ToList();
        Assert.Empty(VehicleEventValidator.Validate(events, frames.Count));
        return events;
    }

    [Fact]
    public void Diagnostic_EcuReset_PositiveResponse()
    {
        var frames = new TraceBuilder().At(1).UdsExchange(0x7E0, 0x7E8, [0x11, 0x01], [0x51, 0x01]).ToFrames();
        var e = Assert.Single(RunDiag(frames));
        Assert.Equal(PowerStateDetector.EcuResetKind, e.KindId);
        Assert.Contains("hard reset", e.Description);
        Assert.Equal(VehicleEventConfidence.Observed, e.Confidence);
        Assert.Equal(VehicleEventCategory.PowerState, e.Category);
    }

    [Fact]
    public void Diagnostic_CommunicationControl_AndDtcSetting()
    {
        var frames = new TraceBuilder().At(1)
            .UdsExchange(0x7E0, 0x7E8, [0x28, 0x03, 0x01], [0x68, 0x03]).Advance(20)
            .UdsExchange(0x7E0, 0x7E8, [0x85, 0x02], [0xC5, 0x02]).ToFrames();
        var events = RunDiag(frames);
        Assert.Equal([PowerStateDetector.CommunicationControlKind, PowerStateDetector.DtcSettingKind],
            events.Select(e => e.KindId));
        Assert.Contains("disable Rx and Tx", events[0].Description);
        Assert.Contains("DTC setting off", events[1].Description);
    }

    [Fact]
    public void Diagnostic_NegativeResponse_IsNotAStateChange()
    {
        var frames = new TraceBuilder().At(1).UdsNegative(0x7E0, 0x7E8, [0x11, 0x01], 0x22).ToFrames();
        Assert.Empty(RunDiag(frames));
    }

    [Fact]
    public void Diagnostic_UnansweredReset_IsNotReported()
    {
        var frames = new TraceBuilder().At(1).UdsExchange(0x7E0, 0x7E8, [0x11, 0x01], null).ToFrames();
        Assert.Empty(RunDiag(frames));
    }

    [Fact]
    public void Diagnostic_OtherServices_Ignored()
    {
        var frames = new TraceBuilder().At(1).UdsExchange(0x7E0, 0x7E8, [0x10, 0x03], [0x50, 0x03, 0, 0x32, 1, 0xF4]).ToFrames();
        Assert.Empty(RunDiag(frames));
    }

    [Fact]
    public void Diagnostic_CanBeSwitchedOff()
    {
        var frames = new TraceBuilder().At(1).UdsExchange(0x7E0, 0x7E8, [0x11, 0x01], [0x51, 0x01]).ToFrames();
        Assert.Empty(RunDiag(frames, With(new PowerStateSettings { IncludeDiagnosticPowerEvents = false })));
    }

    [Fact]
    public void Diagnostic_UnknownSubFunction_IsShownAsHex()
    {
        var frames = new TraceBuilder().At(1).UdsExchange(0x7E0, 0x7E8, [0x11, 0x40], [0x51, 0x40]).ToFrames();
        Assert.Contains("0x40", Assert.Single(RunDiag(frames)).Description);
    }

    [Fact]
    public void RealisticKeyCycle_ResetThenSilenceThenWake()
    {
        var b = new TraceBuilder().At(1).Periodic(0x100, [1], 20, 10);
        b.UdsExchange(0x7E0, 0x7E8, [0x11, 0x02], [0x51, 0x02]);
        b.Silence(12_000).Periodic(0x100, [1], 20, 10);
        var kinds = RunDiag(b.ToFrames()).OrderBy(e => e.TimestampNanoseconds).Select(e => e.KindId).ToList();
        Assert.Equal(3, kinds.Count);
        Assert.Equal(PowerStateDetector.WakeUpKind, kinds[^1]);
        Assert.Contains(PowerStateDetector.EcuResetKind, kinds);
        Assert.Contains(PowerStateDetector.BusSleepKind, kinds);
    }

    [Fact]
    public void Deterministic() => AssertDeterministic(Detector,
        new TraceBuilder().At(0).Frame(0x100, [1]).Advance(9000).Frame(0x100, [1]).ToFrames());

    [Fact]
    public void Cancellable_Silence() => AssertCancellable(Detector,
        new TraceBuilder().At(0).Frame(0x100, [1]).Advance(9000).Frame(0x100, [1]).ToFrames());

    [Fact]
    public void Cancellable_StateSignals()
    {
        var frames = IgnitionTrace(0, 1, 0);
        var (timelines, _) = Timelines(frames);
        AssertCancellable(Detector, frames, With(new PowerStateSettings { StateSignals = timelines }));
    }

    [Fact]
    public void Pipeline_StampsSlot()
    {
        var frames = new TraceBuilder().At(0).Frame(0x100, [1]).Advance(9000).Frame(0x100, [1]).ToFrames();
        Assert.Contains(VehicleEventPipeline.Default.Run(Context(frames)), e => e.DetectorId == VehicleEventSlots.PowerState);
    }
}

public sealed class PowerSignalNameHintsTests
{
    private static IReadOnlyList<SignalTimeline> Named(params (string Signal, string Message)[] names) =>
        names.Select(n =>
        {
            var signal = new DbcSignal(n.Signal, 0, 8, DbcByteOrder.Intel, false, 1, 0, 0, 255, "", "X");
            return new SignalTimeline(new DbcMessage(0x100, n.Message, 8, "X", false, [signal]), signal, "db", 0);
        }).ToArray();

    [Theory]
    [InlineData("IgnitionStatus", "Body")]
    [InlineData("KL15_State", "Body")]
    [InlineData("PowerMode", "Gateway")]
    [InlineData("Status", "Terminal15Info")]
    [InlineData("key_position", "Body")]
    public void Suggests_PowerLikeNames(string signal, string message) =>
        Assert.Single(PowerSignalNameHints.Suggest(Named((signal, message))));

    [Theory]
    [InlineData("VehicleSpeed", "Engine")]
    [InlineData("BatteryVoltage", "Power")]
    [InlineData("CoolantTemp", "Engine")]
    public void IgnoresOtherNames(string signal, string message) =>
        Assert.Empty(PowerSignalNameHints.Suggest(Named((signal, message))));

    [Fact]
    public void SuggestionsAreFlaggedAsUnverified()
    {
        var s = Assert.Single(PowerSignalNameHints.Suggest(Named(("IgnitionStatus", "Body"))));
        Assert.Contains("unverified", s.Reason);
        Assert.Contains("confirm", s.Reason);
    }

    [Fact]
    public void OrderIsDeterministic()
    {
        var timelines = Named(("PowerMode", "B"), ("IgnitionStatus", "A"), ("KL15", "C"));
        var a = PowerSignalNameHints.Suggest(timelines).Select(x => x.Timeline.Signal.Name).ToList();
        var b = PowerSignalNameHints.Suggest(timelines.Reverse()).Select(x => x.Timeline.Signal.Name).ToList();
        Assert.Equal(a, b);
    }

    [Fact]
    public void EmptyInput() => Assert.Empty(PowerSignalNameHints.Suggest([]));
}
