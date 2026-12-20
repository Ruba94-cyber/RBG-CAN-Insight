using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Dbc;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B1.B1TestSupport;

namespace RbgCanInsight.Tests.Events.B1;

public sealed class SignalRuleEventDetectorTests
{
    private static readonly SignalRuleEventDetector Detector = new();

    private sealed record Setup(IReadOnlyList<CanFrame> Frames, SignalTimeline Temp, SignalTimeline Volt);

    /// <summary>Temperature (0x200) and battery voltage (0x201), one frame each every <paramref name="periodMs"/> ms.</summary>
    private static Setup Build(byte[] temp, byte[]? volt = null, double periodMs = 100)
    {
        var b = new TraceBuilder().At(0);
        for (var i = 0; i < temp.Length; i++)
        {
            b.Frame(0x200, [temp[i], 0, 0, 0, 0, 0, 0, 0]);
            if (volt is not null) b.Advance(1).Frame(0x201, [volt[i], 0, 0, 0, 0, 0, 0, 0]);
            b.Advance(periodMs);
        }
        var tempSignal = new DbcSignal("CoolantTemp", 0, 8, DbcByteOrder.Intel, false, 1, 0, 0, 255, "degC", "ECM");
        var voltSignal = new DbcSignal("BatteryVoltage", 0, 8, DbcByteOrder.Intel, false, 0.1, 0, 0, 25, "V", "ECM");
        var db = new DbcDatabase("Synthetic", new Dictionary<uint, DbcMessage>
        {
            [0x200] = new(0x200, "Engine", 8, "ECM", false, [tempSignal]),
            [0x201] = new(0x201, "Power", 8, "BCM", false, [voltSignal])
        });
        var frames = b.ToFrames();
        var timelines = SignalTimelineBuilder.Build(frames, [db]);
        return new Setup(frames, timelines.Single(t => t.Signal.Name == "CoolantTemp"),
            volt is null ? timelines.First(t => t.Signal.Name == "CoolantTemp") : timelines.Single(t => t.Signal.Name == "BatteryVoltage"));
    }

    private static VehicleEventServices Inputs(Setup s, IReadOnlyList<SignalRuleDefinition>? rules = null,
        IReadOnlyList<SignalLevelRule>? levels = null, IReadOnlyList<SignalSequenceDefinition>? sequences = null) =>
        VehicleEventServices.Empty.With(new SignalRuleEventInputs([s.Temp, s.Volt], rules, levels, sequences));

    private static SignalRuleDefinition Above(Setup s, double threshold, string name = "Overtemp") =>
        new(name, new SignalTriggerRule(s.Temp.Key, SignalTriggerMode.CrossesAbove, threshold));

    [Fact]
    public void Registered() => AssertRegistered<SignalRuleEventDetector>(VehicleEventSlots.SignalRule);

    [Fact]
    public void WithoutInputs_NoEvents()
    {
        var s = Build([10, 20, 30]);
        Assert.Empty(Run(Detector, s.Frames));
    }

    [Fact]
    public void EmptyInputs_NoEvents()
    {
        var s = Build([10, 20, 30]);
        var empty = VehicleEventServices.Empty.With(new SignalRuleEventInputs([]));
        Assert.Empty(Run(Detector, s.Frames, empty));
        Assert.Empty(Run(Detector, s.Frames, Inputs(s)));
    }

    [Fact]
    public void EdgeRule_CrossesAbove_CarriesValuesAndFrames()
    {
        var s = Build([80, 85, 92, 95, 90]);
        var e = Assert.Single(Run(Detector, s.Frames, Inputs(s, [Above(s, 90)])));
        Assert.Equal(SignalRuleEventDetector.EdgeKind, e.KindId);
        Assert.Equal(VehicleEventCategory.SignalRule, e.Category);
        Assert.Equal("Overtemp: CoolantTemp rose above 90 (85 -> 92 degC, between two samples)", e.Description);
        Assert.Equal([2, 1], e.FrameIndices);
        Assert.Equal(s.Frames[2].TimestampNanoseconds, e.TimestampNanoseconds);
        Assert.Equal("CoolantTemp", e.Source);
        Assert.Equal(VehicleEventSeverity.Warning, e.Severity);
    }

    [Fact]
    public void EdgeRule_Boundary_EqualToThresholdDoesNotCross()
    {
        var s = Build([80, 90, 90]);
        Assert.Empty(Run(Detector, s.Frames, Inputs(s, [Above(s, 90)])));
        var s2 = Build([80, 91]);
        Assert.Single(Run(Detector, s2.Frames, Inputs(s2, [Above(s2, 90)])));
    }

    [Fact]
    public void EdgeRule_CrossesBelow_AndChanges()
    {
        var s = Build([50, 40, 10, 60]);
        var rules = new[]
        {
            new SignalRuleDefinition("Cold", new SignalTriggerRule(s.Temp.Key, SignalTriggerMode.CrossesBelow, 20),
                VehicleEventSeverity.Info),
            new SignalRuleDefinition("Jump", new SignalTriggerRule(s.Temp.Key, SignalTriggerMode.ChangesByMoreThan,
                ChangeTolerance: 35))
        };
        var events = Run(Detector, s.Frames, Inputs(s, rules));
        Assert.Equal(["Cold: CoolantTemp fell below 20 (40 -> 10 degC, between two samples)",
                "Jump: CoolantTemp changed by more than 35 (10 -> 60 degC, between two samples)"],
            events.Select(e => e.Description));
        Assert.Equal(VehicleEventSeverity.Info, events[0].Severity);
    }

    [Fact]
    public void MultipleRules_ProduceEventsForEach()
    {
        var s = Build([10, 50, 100, 50, 10]);
        var rules = new[] { Above(s, 40, "A"), Above(s, 90, "B") };
        var events = Run(Detector, s.Frames, Inputs(s, rules));
        Assert.Equal(["A", "B"], events.Select(e => e.Description[..1]));
    }

    [Fact]
    public void RuleForUnknownSignal_IsSkippedSilently()
    {
        var s = Build([10, 100]);
        var rule = new SignalRuleDefinition("X", new SignalTriggerRule("missing|key", SignalTriggerMode.CrossesAbove, 5));
        Assert.Empty(Run(Detector, s.Frames, Inputs(s, [rule])));
    }

    [Fact]
    public void InvalidRule_IsIsolatedAndOthersStillRun()
    {
        var s = Build([10, 100]);
        var bad = new SignalRuleDefinition("Bad", new SignalTriggerRule(s.Temp.Key, SignalTriggerMode.EntersNamedState));
        var events = Run(Detector, s.Frames, Inputs(s, [bad, Above(s, 50)]));
        Assert.Equal("Overtemp", events.Single().Description.Split(':')[0]);
    }

    [Fact]
    public void FromPreset_UsesPresetNameAndRule()
    {
        var s = Build([10, 100]);
        var preset = new SignalTriggerPreset("Preset rule", new SignalTriggerRule(s.Temp.Key, SignalTriggerMode.CrossesAbove, 50));
        var e = Assert.Single(Run(Detector, s.Frames, Inputs(s, [SignalRuleDefinition.FromPreset(preset, VehicleEventSeverity.Error)])));
        Assert.StartsWith("Preset rule:", e.Description);
        Assert.Equal(VehicleEventSeverity.Error, e.Severity);
    }

    [Fact]
    public void LevelRule_EntersAndClears_WithPeakAndDuration()
    {
        var s = Build([80, 95, 99, 97, 80, 70]);
        var level = new SignalLevelRule("Overtemp", s.Temp.Key, 90, SignalLevelDirection.Above, Hysteresis: 5);
        var events = Run(Detector, s.Frames, Inputs(s, levels: [level]));
        Assert.Equal([SignalRuleEventDetector.LevelEnteredKind, SignalRuleEventDetector.LevelClearedKind],
            events.Select(e => e.KindId));
        Assert.Equal("Overtemp: CoolantTemp above 90 degC (value 95, hysteresis 5)", events[0].Description);
        Assert.Equal([1, 0], events[0].FrameIndices);
        Assert.Contains("peak 99 degC", events[1].Description);
        Assert.Contains("after 300 ms", events[1].Description);
        Assert.Equal([4, 1], events[1].FrameIndices);
        Assert.Equal(VehicleEventSeverity.Info, events[1].Severity);
    }

    [Fact]
    public void LevelRule_Hysteresis_SuppressesChatterAroundThreshold()
    {
        // Jitters 89..92 around 90: without hysteresis many activations, with 5 degC exactly one.
        var values = new byte[] { 85, 91, 89, 92, 88, 91, 89, 92, 80 };
        var s = Build(values);
        var none = new SignalLevelRule("T", s.Temp.Key, 90, Hysteresis: 0);
        var with = new SignalLevelRule("T", s.Temp.Key, 90, Hysteresis: 5);
        Assert.True(Run(Detector, s.Frames, Inputs(s, levels: [none])).Count(e => e.KindId == SignalRuleEventDetector.LevelEnteredKind) >= 4);
        Assert.Equal(1, Run(Detector, s.Frames, Inputs(s, levels: [with])).Count(e => e.KindId == SignalRuleEventDetector.LevelEnteredKind));
    }

    [Fact]
    public void LevelRule_HysteresisBoundary_ClearsOnlyBelowThresholdMinusHysteresis()
    {
        var s = Build([80, 95, 85, 84]);
        var level = new SignalLevelRule("T", s.Temp.Key, 90, Hysteresis: 5);
        var events = Run(Detector, s.Frames, Inputs(s, levels: [level]));
        // 85 is not below 85, 84 is.
        Assert.Equal([3, 1], events.Single(e => e.KindId == SignalRuleEventDetector.LevelClearedKind).FrameIndices);
    }

    [Fact]
    public void LevelRule_Debounce_DropsShortActivations()
    {
        // Active for 100 ms (one sample interval) then clears; MinDuration 250 ms drops it, a longer one stays.
        var s = Build([80, 95, 80, 80, 95, 96, 97, 98, 80]);
        var level = new SignalLevelRule("T", s.Temp.Key, 90, MinDurationNanoseconds: 250_000_000);
        var events = Run(Detector, s.Frames, Inputs(s, levels: [level]));
        var entered = events.Where(e => e.KindId == SignalRuleEventDetector.LevelEnteredKind).ToList();
        Assert.Single(entered);
        Assert.Equal(s.Frames[4].TimestampNanoseconds, entered[0].TimestampNanoseconds);
    }

    [Fact]
    public void LevelRule_Debounce_DurationBoundaryIsInclusive()
    {
        var s = Build([80, 95, 80]);
        Assert.NotEmpty(Run(Detector, s.Frames, Inputs(s, levels: [new SignalLevelRule("T", s.Temp.Key, 90, MinDurationNanoseconds: 100_000_000)])));
        Assert.Empty(Run(Detector, s.Frames, Inputs(s, levels: [new SignalLevelRule("T", s.Temp.Key, 90, MinDurationNanoseconds: 100_000_001)])));
    }

    [Fact]
    public void LevelRule_Below_UsesThresholdPlusHysteresisToClear()
    {
        var s = Build([20, 9, 5, 12, 16, 25]);
        var level = new SignalLevelRule("Low", s.Temp.Key, 10, SignalLevelDirection.Below, Hysteresis: 5);
        var events = Run(Detector, s.Frames, Inputs(s, levels: [level]));
        Assert.Equal([SignalRuleEventDetector.LevelEnteredKind, SignalRuleEventDetector.LevelClearedKind],
            events.Select(e => e.KindId));
        Assert.Contains("below 10", events[0].Description);
        Assert.Contains("minimum 5", events[1].Description);
        Assert.Equal(4, events[1].FrameIndices[0]); // 16 > 15
    }

    [Fact]
    public void LevelRule_StillActiveAtEnd_HasNoClearEvent()
    {
        var s = Build([80, 95, 96, 97]);
        var events = Run(Detector, s.Frames, Inputs(s, levels: [new SignalLevelRule("T", s.Temp.Key, 90)]));
        Assert.Equal(SignalRuleEventDetector.LevelEnteredKind, Assert.Single(events).KindId);
    }

    [Fact]
    public void LevelRule_AlreadyAboveAtFirstSample_SaysSo()
    {
        var s = Build([95, 96, 70]);
        var events = Run(Detector, s.Frames, Inputs(s, levels: [new SignalLevelRule("T", s.Temp.Key, 90)]));
        Assert.Contains("already beyond the level at the first sample", events[0].Description);
        Assert.Equal([0], events[0].FrameIndices);
    }

    [Fact]
    public void LevelRule_EqualToThreshold_IsNotAbove()
    {
        var s = Build([80, 90, 90, 80]);
        Assert.Empty(Run(Detector, s.Frames, Inputs(s, levels: [new SignalLevelRule("T", s.Temp.Key, 90)])));
    }

    [Fact]
    public void LevelRule_Invalid_IsIgnored()
    {
        var s = Build([80, 95]);
        var rules = new[]
        {
            new SignalLevelRule("T", s.Temp.Key, double.NaN), new SignalLevelRule("T", s.Temp.Key, 90, Hysteresis: -1),
            new SignalLevelRule("", s.Temp.Key, 90), new SignalLevelRule("T", s.Temp.Key, 90, MinDurationNanoseconds: -5)
        };
        Assert.All(rules, r => Assert.False(r.IsValid));
        Assert.Empty(Run(Detector, s.Frames, Inputs(s, levels: rules)));
    }

    [Fact]
    public void LevelRule_UnknownSignal_Ignored()
    {
        var s = Build([80, 95]);
        Assert.Empty(Run(Detector, s.Frames, Inputs(s, levels: [new SignalLevelRule("T", "nope", 90)])));
    }

    [Fact]
    public void LevelRules_OnTwoSignals_AreIndependent()
    {
        var s = Build([80, 95, 80], [140, 100, 140]); // voltage 14.0 V -> 10.0 V -> 14.0 V
        var levels = new[]
        {
            new SignalLevelRule("Overtemp", s.Temp.Key, 90),
            new SignalLevelRule("Undervoltage", s.Volt.Key, 11, SignalLevelDirection.Below, Hysteresis: 1)
        };
        var events = Run(Detector, s.Frames, Inputs(s, levels: levels));
        Assert.Equal(2, events.Count(e => e.KindId == SignalRuleEventDetector.LevelEnteredKind));
        Assert.Contains(events, e => e.Description.StartsWith("Undervoltage: BatteryVoltage below 11 V (value 10"));
        Assert.Contains(events, e => e.Source == "CoolantTemp");
    }

    [Fact]
    public void Sequence_ThenWithin_ReportsPairAtSecondObservation()
    {
        var s = Build([80, 95, 95], [140, 140, 100]);
        var rule = new SignalTriggerSequenceRule(
            new SignalTriggerRule(s.Temp.Key, SignalTriggerMode.CrossesAbove, 90),
            new SignalTriggerRule(s.Volt.Key, SignalTriggerMode.CrossesBelow, 11),
            SignalTriggerSequenceMode.ThenWithin, 1, 1_000_000_000);
        var events = Run(Detector, s.Frames, Inputs(s, sequences: [new SignalSequenceDefinition("Heat then sag", rule)]));
        var e = Assert.Single(events);
        Assert.Equal(SignalRuleEventDetector.SequenceKind, e.KindId);
        Assert.StartsWith("Heat then sag: CoolantTemp (95) then BatteryVoltage (10)", e.Description);
        Assert.Equal(2, e.FrameIndices.Count);
        Assert.True(e.FrameIndices[0] > e.FrameIndices[1]);
    }

    [Fact]
    public void Sequence_OutsideWindow_NoEvent()
    {
        var s = Build([80, 95, 95], [140, 140, 100]);
        var rule = new SignalTriggerSequenceRule(
            new SignalTriggerRule(s.Temp.Key, SignalTriggerMode.CrossesAbove, 90),
            new SignalTriggerRule(s.Volt.Key, SignalTriggerMode.CrossesBelow, 11),
            SignalTriggerSequenceMode.ThenWithin, 1, 50_000_000);
        Assert.Empty(Run(Detector, s.Frames, Inputs(s, sequences: [new SignalSequenceDefinition("X", rule)])));
    }

    [Fact]
    public void Sequence_WithUnknownSignals_IsSkipped()
    {
        var s = Build([80, 95]);
        var rule = new SignalTriggerSequenceRule(
            new SignalTriggerRule("a", SignalTriggerMode.CrossesAbove, 1),
            new SignalTriggerRule("b", SignalTriggerMode.CrossesAbove, 1),
            SignalTriggerSequenceMode.ThenWithin, 1, 1000);
        Assert.Empty(Run(Detector, s.Frames, Inputs(s, sequences: [new SignalSequenceDefinition("X", rule)])));
    }

    [Fact]
    public void LevelEvaluator_ActivationsAreOrderedAndDeterministic()
    {
        var s = Build([95, 70, 95, 70, 95]);
        var level = new SignalLevelRule("T", s.Temp.Key, 90);
        var a = SignalLevelEvaluator.Evaluate(s.Temp, level);
        var b = SignalLevelEvaluator.Evaluate(s.Temp, level);
        Assert.Equal(3, a.Count);
        Assert.Equal(a.Select(x => x.Enter), b.Select(x => x.Enter));
        Assert.Equal(a.OrderBy(x => x.Enter.TimestampNanoseconds).Select(x => x.Enter), a.Select(x => x.Enter));
        Assert.Null(a[^1].Clear);
    }

    [Fact]
    public void Deterministic()
    {
        var s = Build([80, 95, 99, 80]);
        AssertDeterministic(Detector, s.Frames,
            Inputs(s, [Above(s, 90)], [new SignalLevelRule("T", s.Temp.Key, 90, Hysteresis: 3)]));
    }

    [Fact]
    public void Cancellable()
    {
        var s = Build([80, 95, 99, 80]);
        AssertCancellable(Detector, s.Frames, Inputs(s, [Above(s, 90)]));
    }

    [Fact]
    public void LevelEvaluator_Cancellable_OnLongTimeline()
    {
        var values = Enumerable.Range(0, 9000).Select(i => (byte)(i % 2 == 0 ? 80 : 95)).ToArray();
        var s = Build(values, periodMs: 1);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            SignalLevelEvaluator.Evaluate(s.Temp, new SignalLevelRule("T", s.Temp.Key, 90), cts.Token));
    }

    [Fact]
    public void Pipeline_StampsSlot_AndEventsAreValid()
    {
        var s = Build([80, 95, 99, 80]);
        var result = VehicleEventPipeline.Default.Run(Context(s.Frames, Inputs(s, [Above(s, 90)])));
        Assert.Contains(result, e => e.DetectorId == VehicleEventSlots.SignalRule);
        Assert.Empty(VehicleEventValidator.Validate(result.ToList(), s.Frames.Count));
    }
}
