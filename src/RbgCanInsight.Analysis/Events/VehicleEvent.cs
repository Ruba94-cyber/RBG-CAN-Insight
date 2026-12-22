using System.Globalization;

namespace RbgCanInsight.Analysis.Events;

/// <summary>Broad family of a <see cref="VehicleEvent"/>. The first seven members mirror the original event strip
/// kinds and keep their order (the strip sorts by this order); the rest are reserved for the vehicle-state and
/// diagnostic detectors listed in <see cref="VehicleEventSlots"/>. Append new members at the END only.</summary>
public enum VehicleEventCategory
{
    UdsRequest,
    UdsResponse,
    Nrc,
    Dtc,
    ErrorFrame,
    Gap,
    Marker,
    /// <summary>Bus error bursts, error-passive / bus-off states and their recovery.</summary>
    BusState,
    /// <summary>Network management: node joins/leaves, prepare-sleep, bus-sleep.</summary>
    NetworkManagement,
    /// <summary>Wake-up, sleep, ignition and other power-state transitions.</summary>
    PowerState,
    /// <summary>User-defined signal rules and thresholds.</summary>
    SignalRule,
    /// <summary>ECU state: session, security level, communication control, DTC setting, resets.</summary>
    DiagnosticState,
    /// <summary>Download / flash sequence steps (request download, transfer data, exit, routines).</summary>
    Transfer,
    /// <summary>Protocol or specification conformance findings.</summary>
    Conformance,
    // Members below were added in roadmap 3 (R3-19). Append only: persisted values and the order of the filters stay stable.
    /// <summary>Cycle-time deviations, message timeouts and message loss (late, early, timed out, reappeared).</summary>
    Timing,
    /// <summary>Gateway routing: latency, loss, payload mismatch and duplicates between two buses.</summary>
    Gateway,
    /// <summary>E2E protection failures: CRC, counter, data ID and E2E timeout.</summary>
    E2E,
    /// <summary>Signal plausibility: stuck, frozen, out of range, implausible rate of change, J1939 error/not-available.</summary>
    Plausibility
}

public enum VehicleEventSeverity
{
    Info,
    Warning,
    Error
}

/// <summary>How the event was established. A detector must never present an inference as an observation.</summary>
public enum VehicleEventConfidence
{
    /// <summary>Directly visible in the recorded frames.</summary>
    Observed,
    /// <summary>Derived from observed frames with stated assumptions (for example bus-off inferred from silence).
    /// The description must say so.</summary>
    Inferred,
    /// <summary>A guess that needs user confirmation.</summary>
    Hypothetical
}

/// <summary>A user bookmark as the core marker detector needs it (kept free of UI types).</summary>
public sealed record VehicleEventMarker(long TimestampNanoseconds, string Label, int FrameIndex);

/// <summary>
/// One thing that happened on the vehicle or the bus, as established offline from a trace.
/// <para><see cref="KindId"/> is a stable, lower-case, dot-separated id such as <c>bus.error-burst</c>; a detector
/// owns the ids it emits. <see cref="FrameIndices"/> are indices into the trace frame list that justify the event;
/// the FIRST one is the frame opened when the event is clicked. Only a user bookmark without a frame may have none.</para>
/// </summary>
public sealed record VehicleEvent
{
    public VehicleEvent(
        long timestampNanoseconds,
        string kindId,
        VehicleEventCategory category,
        VehicleEventSeverity severity,
        string description,
        IReadOnlyList<int> frameIndices,
        string source = "",
        VehicleEventConfidence confidence = VehicleEventConfidence.Observed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kindId);
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(frameIndices);
        TimestampNanoseconds = timestampNanoseconds;
        KindId = kindId;
        Category = category;
        Severity = severity;
        Description = description;
        FrameIndices = frameIndices;
        Source = source ?? "";
        Confidence = confidence;
    }

    public long TimestampNanoseconds { get; }
    public string KindId { get; }
    public VehicleEventCategory Category { get; }
    public VehicleEventSeverity Severity { get; }
    public string Description { get; }
    public IReadOnlyList<int> FrameIndices { get; }
    /// <summary>ECU, node or channel the event is about ("ECU 0x7E8", "CAN 2"); empty when not attributable.</summary>
    public string Source { get; }
    public VehicleEventConfidence Confidence { get; }
    /// <summary>Slot id of the detector that produced the event; stamped by the pipeline when empty.</summary>
    public string DetectorId { get; init; } = "";

    /// <summary>The frame to open for this event, or -1.</summary>
    public int PrimaryFrameIndex => FrameIndices.Count > 0 ? FrameIndices[0] : -1;

    public bool IsInferred => Confidence != VehicleEventConfidence.Observed;

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{TimestampNanoseconds} ns {KindId} [{Severity}] {Description}");

    // Value equality that includes the evidence list contents (a record would compare the list by reference).
    public bool Equals(VehicleEvent? other) =>
        other is not null &&
        TimestampNanoseconds == other.TimestampNanoseconds && KindId == other.KindId && Category == other.Category &&
        Severity == other.Severity && Description == other.Description && Source == other.Source &&
        Confidence == other.Confidence && DetectorId == other.DetectorId &&
        FrameIndices.SequenceEqual(other.FrameIndices);

    public override int GetHashCode() =>
        HashCode.Combine(TimestampNanoseconds, KindId, Category, Severity, Description, Source, PrimaryFrameIndex);
}

/// <summary>Stable kind ids of the events produced by the built-in (core) detectors.</summary>
public static class VehicleEventKinds
{
    public const string UdsRequest = "uds.request";
    public const string UdsResponse = "uds.response";
    public const string UdsNegativeResponse = "uds.nrc";
    public const string DtcReported = "dtc.reported";
    public const string ErrorFrame = "bus.error-frame";
    public const string TrafficGap = "bus.gap";
    public const string Bookmark = "marker.bookmark";
}
