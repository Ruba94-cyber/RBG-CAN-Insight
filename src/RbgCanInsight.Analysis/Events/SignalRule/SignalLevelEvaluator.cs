namespace RbgCanInsight.Analysis.Events;

/// <summary>One activation of a level rule. <see cref="Clear"/> is null when the level was still active at the last sample.</summary>
public sealed record SignalLevelActivation(
    SignalSample Enter, SignalSample? PreviousBeforeEnter, SignalSample? Clear, double ExtremeValue, SignalSample Last)
{
    public long DurationNanoseconds => (Clear ?? Last).TimestampNanoseconds - Enter.TimestampNanoseconds;
    public bool StartedAtFirstSample => PreviousBeforeEnter is null;
}

/// <summary>Pure hysteresis + debounce evaluator over one timeline.</summary>
public static class SignalLevelEvaluator
{
    public static IReadOnlyList<SignalLevelActivation> Evaluate(
        SignalTimeline timeline, SignalLevelRule rule, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(timeline);
        ArgumentNullException.ThrowIfNull(rule);
        var result = new List<SignalLevelActivation>();
        if (!rule.IsValid) return result;
        var above = rule.Direction == SignalLevelDirection.Above;

        bool Enters(double v) => above ? v > rule.Threshold : v < rule.Threshold;
        bool Clears(double v) => above ? v < rule.Threshold - rule.Hysteresis : v > rule.Threshold + rule.Hysteresis;

        var active = false;
        SignalSample enter = default;
        SignalSample? beforeEnter = null;
        SignalSample? previous = null;
        var extreme = 0d;
        SignalSample last = default;
        var n = 0;

        void Close(SignalSample? clear)
        {
            var activation = new SignalLevelActivation(enter, beforeEnter, clear, extreme, last);
            if (activation.DurationNanoseconds >= rule.MinDurationNanoseconds) result.Add(activation);
            active = false;
        }

        foreach (var sample in timeline.Samples)
        {
            if ((++n & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (!double.IsFinite(sample.Value))
            {
                if (active) Close(null);
                previous = null;
                continue;
            }
            if (!active)
            {
                if (Enters(sample.Value))
                {
                    active = true;
                    enter = sample;
                    beforeEnter = previous;
                    extreme = sample.Value;
                }
            }
            else if (Clears(sample.Value))
            {
                Close(sample);
            }
            else
            {
                extreme = above ? Math.Max(extreme, sample.Value) : Math.Min(extreme, sample.Value);
            }
            previous = sample;
            last = sample;
        }
        if (active) Close(null);
        return result;
    }
}
