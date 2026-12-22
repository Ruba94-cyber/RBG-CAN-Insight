namespace RbgCanInsight.Analysis.Events;

/// <summary>
/// Optional tuning of the bus-error detector (put it in <see cref="VehicleEventServices"/>; without it the
/// defaults below apply). Every threshold is a heuristic over what a logger can see, not a read-out of the real
/// CAN error counters.
/// </summary>
public sealed record BusErrorSettings
{
    /// <summary>Fewest consecutive error frames that count as a burst.</summary>
    public int BurstMinErrors { get; init; } = 3;

    /// <summary>Two error frames on a channel further apart than this are not part of the same burst
    /// (also capped by the bus-off silence threshold).</summary>
    public long BurstMaxSpacingNanoseconds { get; init; } = 20_000_000L;

    /// <summary>Consecutive error frames after which a transmit error counter would reach 128 if every error was a
    /// transmit error (+8 each): the error-passive threshold.</summary>
    public int ErrorPassiveMinErrors { get; init; } = 16;

    /// <summary>Fewest error frames in a burst before silence is read as a bus-off. Heuristic: a logger may see
    /// fewer error frames than the node counted.</summary>
    public int BusOffMinErrors { get; init; } = 16;

    /// <summary>Silence on the channel treated as bus-off when no bit rate is known (nominal bus-off recovery waits
    /// 128 x 11 recessive bits).</summary>
    public long BusOffSilenceFallbackNanoseconds { get; init; } = 50_000_000L;

    /// <summary>Error frames within <see cref="ErrorRateWindowNanoseconds"/> on one channel that raise a rate event.</summary>
    public int ErrorRateThreshold { get; init; } = 20;

    public long ErrorRateWindowNanoseconds { get; init; } = 1_000_000_000L;

    /// <summary>Nominal bit rate (bit/s) per zero-based channel, when known.</summary>
    public IReadOnlyDictionary<int, int> BitRatesByChannel { get; init; } = new Dictionary<int, int>();

    /// <summary>Bit rate used for channels not listed in <see cref="BitRatesByChannel"/>; null = unknown.</summary>
    public int? DefaultBitRate { get; init; }

    public int? BitRateOf(int channel) =>
        BitRatesByChannel.TryGetValue(channel, out var bps) && bps > 0 ? bps : DefaultBitRate is > 0 ? DefaultBitRate : null;

    /// <summary>Bus-off recovery wait (128 x 11 bit times) for the channel, or null when the bit rate is unknown.</summary>
    public long? BusOffSilenceNanoseconds(int channel) =>
        BitRateOf(channel) is { } bps ? (long)Math.Ceiling(128d * 11d * 1_000_000_000d / bps) : null;

    public bool IsValid =>
        BurstMinErrors >= 1 && BurstMaxSpacingNanoseconds > 0 && ErrorPassiveMinErrors >= 1 && BusOffMinErrors >= 1 &&
        BusOffSilenceFallbackNanoseconds > 0 && ErrorRateThreshold >= 1 && ErrorRateWindowNanoseconds > 0;
}
