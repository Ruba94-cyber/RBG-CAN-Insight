namespace RbgCanInsight.Analysis.Events;

/// <summary>An edge rule (crossing, change, named state) wrapped around the existing
/// <see cref="SignalTriggerAnalyzer"/>. Build one from a stored preset with <see cref="FromPreset"/>.</summary>
public sealed record SignalRuleDefinition(
    string Name, SignalTriggerRule Rule, VehicleEventSeverity Severity = VehicleEventSeverity.Warning)
{
    public static SignalRuleDefinition FromPreset(SignalTriggerPreset preset,
        VehicleEventSeverity severity = VehicleEventSeverity.Warning)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return new SignalRuleDefinition(preset.Name, preset.Rule, severity);
    }
}

/// <summary>A pair of edge rules wrapped around <see cref="SignalTriggerSequenceAnalyzer"/>.</summary>
public sealed record SignalSequenceDefinition(
    string Name, SignalTriggerSequenceRule Rule, VehicleEventSeverity Severity = VehicleEventSeverity.Warning);

public enum SignalLevelDirection
{
    Above,
    Below
}

/// <summary>A level rule with hysteresis and debounce. <see cref="SignalLevelDirection.Above"/>: active when the value
/// exceeds <see cref="Threshold"/>, cleared when it falls below <c>Threshold - Hysteresis</c>.
/// <see cref="SignalLevelDirection.Below"/>: active when the value drops under <see cref="Threshold"/>, cleared when it
/// rises above <c>Threshold + Hysteresis</c>. An activation shorter than <see cref="MinDurationNanoseconds"/> is dropped.</summary>
public sealed record SignalLevelRule(
    string Name, string SignalKey, double Threshold, SignalLevelDirection Direction = SignalLevelDirection.Above,
    double Hysteresis = 0, long MinDurationNanoseconds = 0, VehicleEventSeverity Severity = VehicleEventSeverity.Warning)
{
    public bool IsValid =>
        !string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(SignalKey) && double.IsFinite(Threshold) &&
        double.IsFinite(Hysteresis) && Hysteresis >= 0 && MinDurationNanoseconds >= 0 && Enum.IsDefined(Direction);
}

/// <summary>The rules and the decoded timelines they apply to. Put it in <see cref="VehicleEventServices"/>; the
/// detector produces no events when it is absent or empty. Rules are matched to timelines by the exact
/// <see cref="SignalTimeline.Key"/>; a rule without a matching timeline is skipped silently.</summary>
public sealed record SignalRuleEventInputs(
    IReadOnlyList<SignalTimeline> Timelines,
    IReadOnlyList<SignalRuleDefinition>? Rules = null,
    IReadOnlyList<SignalLevelRule>? LevelRules = null,
    IReadOnlyList<SignalSequenceDefinition>? Sequences = null);
