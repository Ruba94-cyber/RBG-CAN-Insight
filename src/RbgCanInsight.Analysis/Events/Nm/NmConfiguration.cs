namespace RbgCanInsight.Analysis.Events;

public enum NmFlavor
{
    /// <summary>AUTOSAR CanNm style: control bit vector in <see cref="NmConfiguration.ControlByteIndex"/>.</summary>
    AutosarCan,
    /// <summary>OSEK/VDX direct NM style: destination in byte 0, opcode (alive / ring / limp-home, sleep bits) in byte 1.</summary>
    Osek
}

/// <summary>
/// The explicit identifier mapping of the network management messages. The detector reads it from
/// <see cref="VehicleEventServices"/> and emits NOTHING without it: a trace alone cannot prove that a CAN id range is
/// network management, so the user (or a DBC attribute reader) must confirm the mapping first.
/// Bit masks and byte positions default to the AUTOSAR CanNm 4.x control bit vector and are configurable.
/// </summary>
public sealed record NmConfiguration
{
    public NmFlavor Flavor { get; init; } = NmFlavor.AutosarCan;

    /// <summary>First NM identifier; the sender node is <c>id - BaseId</c> unless <see cref="NodeByteIndex"/> is set.</summary>
    public uint BaseId { get; init; } = 0x400;

    /// <summary>Number of consecutive identifiers (0x400..0x4FF by default).</summary>
    public int NodeCount { get; init; } = 0x100;

    public bool IsExtended { get; init; }

    /// <summary>Zero-based channel the NM runs on; null = every channel.</summary>
    public int? Channel { get; init; }

    /// <summary>Payload byte holding the source node id; null derives the node from the identifier offset.</summary>
    public int? NodeByteIndex { get; init; }

    /// <summary>Payload byte with the control bit vector (AUTOSAR) or opcode (OSEK).</summary>
    public int ControlByteIndex { get; init; } = 1;

    public byte RepeatMessageRequestMask { get; init; } = 0x01;
    public byte CoordinatorSleepReadyMask { get; init; } = 0x08;
    public byte ActiveWakeupMask { get; init; } = 0x10;
    public byte PartialNetworkMask { get; init; } = 0x40;

    /// <summary>A node that sends nothing for this long while NM continues is reported as left (inferred).</summary>
    public long NodeTimeoutNanoseconds { get; init; } = 1_500_000_000L;

    /// <summary>NM silence of at least this length is read as bus-sleep (inferred).</summary>
    public long BusSleepSilenceNanoseconds { get; init; } = 3_000_000_000L;

    public bool IsValid =>
        NodeCount > 0 && ControlByteIndex is >= 0 and < 64 && NodeByteIndex is null or (>= 0 and < 64) &&
        NodeTimeoutNanoseconds > 0 && BusSleepSilenceNanoseconds > 0 &&
        (IsExtended ? (ulong)BaseId + (ulong)NodeCount - 1 <= 0x1FFF_FFFFUL : (ulong)BaseId + (ulong)NodeCount - 1 <= 0x7FFUL);
}
