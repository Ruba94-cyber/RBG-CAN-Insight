namespace RbgCanInsight.Analysis.Events;

/// <summary>
/// Options of the signal plausibility detector. Without <see cref="VehicleEventDatabases"/> the detector is silent;
/// every check has a switch and an event budget so a noisy signal cannot flood the strip.
/// </summary>
public sealed record PlausibilitySettings
{
    public bool Enabled { get; init; } = true;
    public bool CheckDbcRange { get; init; } = true;
    public bool CheckValueTable { get; init; } = true;
    public bool CheckJ1939States { get; init; } = true;
    public bool CheckStuck { get; init; } = true;
    public bool CheckRateOfChange { get; init; } = true;
    public bool CheckDropout { get; init; } = true;
    public bool CheckStaticCounters { get; init; } = true;

    /// <summary>A signal that changed before, then keeps its value this long while other signals of the same message
    /// keep changing, is frozen.</summary>
    public long StuckNanoseconds { get; init; } = 10_000_000_000L;
    /// <summary>Changes of other signals of the message needed during the freeze.</summary>
    public int StuckMinSiblingChanges { get; init; } = 5;

    /// <summary>A step is implausible when its rate exceeds median + K x 1.4826 x MAD of the signal's own rates.</summary>
    public double RateMadFactor { get; init; } = 10;
    /// <summary>... and the step is at least this fraction of the signal's range (DBC range, else observed).</summary>
    public double RateMinStepFraction { get; init; } = 0.05;
    /// <summary>Samples needed before the rate statistics are trusted.</summary>
    public int RateWarmupSamples { get; init; } = 64;

    /// <summary>A step to zero (or all ones) from a value at least this fraction of the range away is a dropout.</summary>
    public double DropoutMinFraction { get; init; } = 0.10;

    /// <summary>A counter-like signal with at least this many frames and a single value is reported.</summary>
    public int StaticCounterMinFrames { get; init; } = 20;

    public int MaxEventsPerSignal { get; init; } = 20;
    public int MaxEventsTotal { get; init; } = 2000;

    /// <summary>When not empty only these signals are checked; entries are <c>Signal</c> or <c>Message.Signal</c>
    /// (case-insensitive).</summary>
    public IReadOnlyList<string> IncludeSignals { get; init; } = [];
    public IReadOnlyList<string> ExcludeSignals { get; init; } = [];

    public bool IsValid =>
        StuckNanoseconds > 0 && StuckMinSiblingChanges >= 1 && double.IsFinite(RateMadFactor) && RateMadFactor > 0 &&
        double.IsFinite(RateMinStepFraction) && RateMinStepFraction >= 0 && RateWarmupSamples >= 8 &&
        double.IsFinite(DropoutMinFraction) && DropoutMinFraction > 0 && StaticCounterMinFrames >= 2 &&
        MaxEventsPerSignal >= 1 && MaxEventsTotal >= 1;

    public bool Includes(string message, string signal)
    {
        bool Match(string entry) => entry.Equals(signal, StringComparison.OrdinalIgnoreCase) ||
                                    entry.Equals(message + "." + signal, StringComparison.OrdinalIgnoreCase);
        if (ExcludeSignals.Any(Match)) return false;
        return IncludeSignals.Count == 0 || IncludeSignals.Any(Match);
    }
}
