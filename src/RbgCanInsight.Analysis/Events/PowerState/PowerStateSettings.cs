namespace RbgCanInsight.Analysis.Events;

/// <summary>
/// Optional inputs of the power-state detector (add to <see cref="VehicleEventServices"/>; defaults apply without it).
/// <see cref="StateSignals"/> must be signals the USER confirmed as state signals: name hints
/// (<see cref="PowerSignalNameHints"/>) are only suggestions and are never used on their own.
/// </summary>
public sealed record PowerStateSettings
{
    /// <summary>Silence on the whole trace that is read as sleep followed by wake-up. 0 or less disables it.</summary>
    public long BusSilenceNanoseconds { get; init; } = 5_000_000_000L;

    /// <summary>Confirmed state signals (ignition, power mode, ...); a value change becomes an event.</summary>
    public IReadOnlyList<SignalTimeline> StateSignals { get; init; } = [];

    /// <summary>Report positive 0x11 / 0x28 / 0x85 diagnostic responses as power-related state changes.</summary>
    public bool IncludeDiagnosticPowerEvents { get; init; } = true;

    /// <summary>Safety cap of state-change events per signal (a continuous signal is not a state).</summary>
    public int MaxChangesPerSignal { get; init; } = 2000;
}
