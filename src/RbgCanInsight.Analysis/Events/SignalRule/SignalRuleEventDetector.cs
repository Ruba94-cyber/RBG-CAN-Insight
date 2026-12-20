using System.Globalization;

namespace RbgCanInsight.Analysis.Events;

/// <summary>
/// V4: user-defined signal rules as vehicle events. Wraps <see cref="SignalTriggerAnalyzer"/> (edge rules) and
/// <see cref="SignalTriggerSequenceAnalyzer"/> (pairs), and adds level rules with hysteresis and debounce. Every event
/// carries the signal value(s) and the source frames. A transition between two samples is reported at the later sample
/// and says so. Required input: <see cref="SignalRuleEventInputs"/> in the services; without it nothing is produced.
/// </summary>
[VehicleEventDetector(VehicleEventSlots.SignalRule)]
public sealed class SignalRuleEventDetector : IVehicleEventDetector
{
    public const string EdgeKind = "signal.rule";
    public const string SequenceKind = "signal.sequence";
    public const string LevelEnteredKind = "signal.level-entered";
    public const string LevelClearedKind = "signal.level-cleared";

    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        var events = new List<VehicleEvent>();
        var inputs = context.Services.Get<SignalRuleEventInputs>();
        if (inputs is null || inputs.Timelines.Count == 0) return events;

        var byKey = new Dictionary<string, SignalTimeline>(StringComparer.Ordinal);
        foreach (var timeline in inputs.Timelines) byKey.TryAdd(timeline.Key, timeline);

        foreach (var rule in inputs.Rules ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!byKey.TryGetValue(rule.Rule.SignalKey, out var timeline)) continue;
            SignalTriggerReport report;
            try { report = SignalTriggerAnalyzer.Evaluate(timeline, rule.Rule, cancellationToken: cancellationToken); }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException) { continue; }
            foreach (var e in report.Events) events.Add(EdgeEvent(rule, timeline, e));
        }

        foreach (var rule in inputs.LevelRules ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!rule.IsValid || !byKey.TryGetValue(rule.SignalKey, out var timeline)) continue;
            foreach (var a in SignalLevelEvaluator.Evaluate(timeline, rule, cancellationToken))
                AddLevelEvents(events, rule, timeline, a);
        }

        foreach (var sequence in inputs.Sequences ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            SignalTriggerSequenceReport report;
            try
            {
                report = SignalTriggerSequenceAnalyzer.Evaluate(inputs.Timelines, sequence.Rule,
                    cancellationToken: cancellationToken);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException) { continue; }
            foreach (var e in report.Events)
            {
                var first = e.First;
                var second = e.Second;
                var firstName = NameOf(byKey, first.SignalKey);
                var secondName = NameOf(byKey, second.SignalKey);
                var mode = sequence.Rule.Mode == SignalTriggerSequenceMode.ThenWithin ? "then" : "and";
                events.Add(new VehicleEvent(second.CurrentTimestampNanoseconds, SequenceKind,
                    VehicleEventCategory.SignalRule, sequence.Severity,
                    $"{sequence.Name}: {firstName} ({Num(first.CurrentPhysicalValue)}) {mode} {secondName} " +
                    $"({Num(second.CurrentPhysicalValue)}) observed {Num(e.ObservedDelayNanoseconds / 1e6)} ms apart",
                    Evidence(second.CurrentFrameIndex, first.CurrentFrameIndex), secondName));
            }
        }
        return events;
    }

    private static VehicleEvent EdgeEvent(SignalRuleDefinition definition, SignalTimeline timeline, SignalTriggerEvent e)
    {
        var rule = definition.Rule;
        var name = timeline.Signal.Name;
        var change = $"{Num(e.PreviousPhysicalValue)} -> {Num(e.CurrentPhysicalValue)}{Unit(timeline)}";
        var what = rule.Mode switch
        {
            SignalTriggerMode.CrossesAbove => $"rose above {Num(rule.Threshold)}",
            SignalTriggerMode.CrossesBelow => $"fell below {Num(rule.Threshold)}",
            SignalTriggerMode.ChangesByMoreThan => $"changed by more than {Num(rule.ChangeTolerance)}",
            SignalTriggerMode.EntersNamedState => $"entered state {e.CurrentNamedState ?? rule.NamedState}",
            SignalTriggerMode.LeavesNamedState => $"left state {e.PreviousNamedState ?? rule.NamedState}",
            _ => "triggered"
        };
        return new VehicleEvent(e.CurrentTimestampNanoseconds, EdgeKind, VehicleEventCategory.SignalRule,
            definition.Severity, $"{definition.Name}: {name} {what} ({change}, between two samples)",
            Evidence(e.CurrentFrameIndex, e.PreviousFrameIndex), name);
    }

    private static void AddLevelEvents(List<VehicleEvent> events, SignalLevelRule rule, SignalTimeline timeline,
        SignalLevelActivation a)
    {
        var name = timeline.Signal.Name;
        var dir = rule.Direction == SignalLevelDirection.Above ? "above" : "below";
        var hysteresis = rule.Hysteresis > 0 ? $", hysteresis {Num(rule.Hysteresis)}" : "";
        var start = a.StartedAtFirstSample ? " (already beyond the level at the first sample)" : "";
        events.Add(new VehicleEvent(a.Enter.TimestampNanoseconds, LevelEnteredKind, VehicleEventCategory.SignalRule,
            rule.Severity,
            $"{rule.Name}: {name} {dir} {Num(rule.Threshold)}{Unit(timeline)} (value {Num(a.Enter.Value)}{hysteresis}){start}",
            Evidence(a.Enter.FrameIndex, a.PreviousBeforeEnter?.FrameIndex ?? -1), name));
        if (a.Clear is { } clear)
        {
            var extremeWord = rule.Direction == SignalLevelDirection.Above ? "peak" : "minimum";
            events.Add(new VehicleEvent(clear.TimestampNanoseconds, LevelClearedKind, VehicleEventCategory.SignalRule,
                VehicleEventSeverity.Info,
                $"{rule.Name}: {name} back inside the level (value {Num(clear.Value)}) after {Num(a.DurationNanoseconds / 1e6)} ms, " +
                $"{extremeWord} {Num(a.ExtremeValue)}{Unit(timeline)}",
                Evidence(clear.FrameIndex, a.Enter.FrameIndex), name));
        }
    }

    private static int[] Evidence(int primary, int secondary) =>
        secondary < 0 || secondary == primary ? [primary] : [primary, secondary];

    private static string Num(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Unit(SignalTimeline timeline) =>
        string.IsNullOrWhiteSpace(timeline.Signal.Unit) ? "" : " " + timeline.Signal.Unit;

    private static string NameOf(Dictionary<string, SignalTimeline> byKey, string key) =>
        byKey.TryGetValue(key, out var t) ? t.Signal.Name : key;
}
