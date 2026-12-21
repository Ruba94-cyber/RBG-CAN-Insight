namespace RbgCanInsight.Analysis.Events;

/// <summary>A pre-listed place in the pipeline. <see cref="Order"/> decides the run order (and so the tie order
/// of otherwise equal events); <see cref="Categories"/> are the categories the slot may emit, which also decide
/// which event kinds the strip offers once a detector is implemented.</summary>
public sealed record VehicleEventSlot(
    string Id,
    int Order,
    string Title,
    string Batch,
    IReadOnlyList<VehicleEventCategory> Categories,
    bool IsCore = false);

/// <summary>The fixed list of detector slots. This file is owned by the event-model batch and is not edited by
/// later batches: a later batch implements a slot by ADDING a class with
/// <c>[VehicleEventDetector(VehicleEventSlots.X)]</c> in its own new file (the constant names are listed here
/// so nobody needs to touch this file).</summary>
public static class VehicleEventSlots
{
    // Core (implemented): the original strip events.
    public const string CoreFrames = "core.frames";
    public const string CoreConversations = "core.conversations";
    public const string CoreMarkers = "core.markers";

    // Vehicle events.
    public const string BusError = "V1.bus-error";
    public const string NetworkManagement = "V2.network-management";
    public const string PowerState = "V3.power-state";
    public const string SignalRule = "V4.signal-rule";
    public const string J1939Lifecycle = "V5.j1939-dm-lifecycle";
    public const string DtcStory = "V6.dtc-story";

    // UDS / diagnostics.
    public const string UdsConformance = "U2.uds-conformance";
    public const string UdsTransfer = "U3.uds-transfer";
    public const string SecurityAccess = "U4.security-access";
    public const string EcuState = "U8.ecu-state";

    // ISO-TP transport.
    public const string IsoTpConformance = "U5.isotp-conformance";

    // CDD / ODX.
    public const string SpecConformance = "C4.spec-conformance";

    // Roadmap 2, vehicle events (batch C1). The slots below are listed with the vehicle events in run order.
    public const string CycleTiming = "T1.cycle-timing";
    public const string SignalPlausibility = "T4.signal-plausibility";
    public const string E2e = "T2.e2e";
    public const string Gateway = "T3.gateway";
    public const string DriveCycle = "T5.drive-cycle";

    private static readonly VehicleEventCategory[] DtcOnly = [VehicleEventCategory.Dtc];

    /// <summary>Every slot in run order.</summary>
    public static IReadOnlyList<VehicleEventSlot> All { get; } =
    [
        new(CoreFrames, 10, "Error frames and traffic gaps", "E1",
            [VehicleEventCategory.ErrorFrame, VehicleEventCategory.Gap], IsCore: true),
        new(CoreConversations, 20, "Diagnostic conversations", "E1",
            [VehicleEventCategory.UdsRequest, VehicleEventCategory.UdsResponse, VehicleEventCategory.Nrc,
             VehicleEventCategory.Dtc], IsCore: true),
        new(CoreMarkers, 30, "Bookmarks", "E1", [VehicleEventCategory.Marker], IsCore: true),

        new(BusError, 100, "Bus errors, error-passive and bus-off", "B1 (V1)", [VehicleEventCategory.BusState]),
        new(NetworkManagement, 110, "Network management states", "B1 (V2)", [VehicleEventCategory.NetworkManagement]),
        new(PowerState, 120, "Wake, sleep and ignition state", "B1 (V3)", [VehicleEventCategory.PowerState]),
        new(DriveCycle, 125, "Drive cycles (ignition, engine run, bus activity)", "R2-15", [VehicleEventCategory.PowerState]),
        new(SignalRule, 130, "Signal threshold rules", "B1 (V4)", [VehicleEventCategory.SignalRule]),
        new(CycleTiming, 140, "Cycle-time, timeout and message-loss events", "R2-12", [VehicleEventCategory.BusState]),
        new(SignalPlausibility, 150, "Signal plausibility (stuck, frozen, range, rate of change)", "R2-16",
            [VehicleEventCategory.SignalRule]),
        new(E2e, 160, "E2E protection failures (CRC, counter, data ID, timeout)", "R2-13", [VehicleEventCategory.Conformance]),
        new(Gateway, 170, "Gateway routing latency and loss", "R2-14", [VehicleEventCategory.BusState]),
        new(J1939Lifecycle, 200, "J1939 DM lifecycle", "B2 (V5)", DtcOnly),
        new(DtcStory, 210, "DTC story across protocols", "B2 (V6)", DtcOnly),

        new(UdsConformance, 300, "UDS protocol conformance findings", "B3 (U2)", [VehicleEventCategory.Conformance]),
        new(UdsTransfer, 310, "Flash / download sequence", "B3 (U3)", [VehicleEventCategory.Transfer]),
        new(SecurityAccess, 320, "SecurityAccess analytics", "B3 (U4)", [VehicleEventCategory.DiagnosticState]),
        new(EcuState, 330, "ECU state lanes", "B3 (U8)", [VehicleEventCategory.DiagnosticState]),

        new(IsoTpConformance, 340, "ISO-TP transport conformance findings", "B7 (U5)", [VehicleEventCategory.Conformance]),

        new(SpecConformance, 400, "Specification conformance", "B6 (C4)", [VehicleEventCategory.Conformance]),
    ];

    public static VehicleEventSlot? Find(string id) =>
        All.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));
}
