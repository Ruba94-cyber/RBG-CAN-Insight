namespace RbgCanInsight.Analysis.Events;

/// <summary>
/// Tuning of the cycle-time detector (put it in <see cref="VehicleEventServices"/>; without it the defaults apply).
/// A cycle time normally comes from the DBC (<c>GenMsgCycleTime</c>); with <see cref="LearnPeriods"/> a period can
/// instead be learned from the first frames of a message, and such events are marked as inferred.
/// </summary>
public sealed record CycleTimingSettings
{
    /// <summary>Master switch; false makes the detector silent.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Use the nominal cycle time declared in a loaded DBC (<c>GenMsgCycleTime</c>).</summary>
    public bool UseDbcCycleTimes { get; init; } = true;

    /// <summary>Relative deviation from the cycle that is still accepted (0.2 = +-20 %). Screening heuristic,
    /// not an OEM timing requirement.</summary>
    public double Tolerance { get; init; } = 0.20;

    /// <summary>A message is timed out after this many cycles without a frame (or after the DBC
    /// <c>GenMsgTimeout</c> when one is declared).</summary>
    public double TimeoutFactor { get; init; } = 3.0;

    /// <summary>Report intervals that are shorter than the cycle (event-driven bursts) once per burst.</summary>
    public bool ReportEarly { get; init; } = true;

    /// <summary>Consecutive early intervals that make a burst.</summary>
    public int EarlyBurstMinIntervals { get; init; } = 3;

    /// <summary>Learn a period for messages without a DBC cycle time. Off by default: event-triggered messages
    /// are not periodic and must not produce timeouts.</summary>
    public bool LearnPeriods { get; init; }

    /// <summary>Intervals observed before a period is learned.</summary>
    public int LearnIntervalCount { get; init; } = 8;

    /// <summary>A learned period is only accepted when the coefficient of variation (standard deviation divided by
    /// the mean) of the learning intervals is at most this value; otherwise the message counts as event-triggered.</summary>
    public double LearnMaxCoefficientOfVariation { get; init; } = 0.10;

    /// <summary>Event budget per message; counters keep counting after it is used up.</summary>
    public int MaxEventsPerMessage { get; init; } = 100;

    public bool IsValid =>
        double.IsFinite(Tolerance) && Tolerance is >= 0 and < 1 &&
        double.IsFinite(TimeoutFactor) && TimeoutFactor > 1 &&
        EarlyBurstMinIntervals >= 1 && LearnIntervalCount >= 3 &&
        double.IsFinite(LearnMaxCoefficientOfVariation) && LearnMaxCoefficientOfVariation >= 0 &&
        MaxEventsPerMessage >= 1;
}

/// <summary>Per-message aggregate counters of the cycle-time analysis. Complete even when the event budget cut
/// individual events.</summary>
public sealed record CycleTimingCounters(
    int Channel, uint Identifier, bool IsExtended, string MessageName, double CycleMilliseconds, bool Learned,
    long FrameCount, int LateCount, int EarlyBurstCount, int TimeoutCount, double LongestOutageMilliseconds,
    int SuppressedEvents);

/// <summary>Events and counters of one cycle-time analysis.</summary>
public sealed record CycleTimingReport(IReadOnlyList<VehicleEvent> Events, IReadOnlyList<CycleTimingCounters> Counters)
{
    public static CycleTimingReport Empty { get; } = new([], []);
}
