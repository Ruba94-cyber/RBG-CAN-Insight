namespace RbgCanInsight.Correlation;

/// <summary>One row of the plot's symbol legend: a glyph, its short title and a one-line meaning.</summary>
public sealed record PlotLegendEntry(string Symbol, string Title, string Description);

/// <summary>The symbols the plot and its event strip use, in the order the legend popup lists them.
/// Pure data so the wording can be tested without a window.</summary>
public static class PlotLegendEntries
{
    public const int MaxDescriptionLength = 90;

    /// <summary>Legend rows of the kinds produced by vehicle-event detectors, whether or not a detector exists yet.</summary>
    public static IReadOnlyList<PlotLegendEntry> VehicleEventEntries { get; } =
    [
        Entry(PlotEventKind.BusState, "Error bursts, error-passive or bus-off state; inferred is labelled."),
        Entry(PlotEventKind.NetworkManagement, "A network management node joined, left or the bus went to sleep."),
        Entry(PlotEventKind.PowerState, "Wake-up, sleep or ignition state change seen in the data."),
        Entry(PlotEventKind.SignalRule, "A signal rule you defined was triggered, or a signal looks stuck or implausible."),
        Entry(PlotEventKind.DiagnosticState, "An ECU changed session, security level or communication state."),
        Entry(PlotEventKind.Transfer, "A step of a download or flash sequence."),
        Entry(PlotEventKind.Conformance, "Traffic differs from the protocol or specification."),
        Entry(PlotEventKind.Timing, "A message was late, early, timed out, lost or reappeared against its cycle time."),
        Entry(PlotEventKind.Gateway, "A gateway forwarded a message late, lost, altered or duplicated it."),
        Entry(PlotEventKind.E2E, "An E2E protection check failed: CRC, counter, data ID or timeout."),
        Entry(PlotEventKind.Plausibility, "A signal looks stuck, frozen, out of range or changes implausibly fast."),
    ];

    private static PlotLegendEntry Entry(PlotEventKind kind, string description) =>
        new(PlotEventStyle.Glyph(kind), PlotEventStyle.Name(kind), description);

    private static IEnumerable<PlotLegendEntry> ForActiveVehicleEventKinds()
    {
        var active = PlotEventStyle.ActiveKinds.Select(PlotEventStyle.Name).ToHashSet();
        return VehicleEventEntries.Where(e => active.Contains(e.Title));
    }

    private static IReadOnlyList<PlotLegendEntry> Base { get; } =
    [
        new("\u25CF", "Sample point", "One recorded sample, drawn only while the plot is zoomed in far enough."),
        new("\u25CB", "Full-scale raw value", "Raw value with every bit set; shown as is, never assumed to be invalid."),
        new("\u25EF", "Recorded change dot", "A real value change kept from the original CAN frame; only a thinned subset."),
        new("\u2691", "Bookmark", "A marker placed on a frame, by hand or by a bookmark rule."),
        new("\u2192", "UDS request", "A diagnostic request sent to an ECU."),
        new("\u2190", "UDS response", "A positive response from an ECU."),
        new("\u2716", "Negative response (NRC)", "An ECU refused or could not run a request; the code says why."),
        new("\u25C6", "DTC", "Fault codes reported in a diagnostic or J1939 DM1/DM2 message."),
        new("\u26A0", "Bus error frame", "An error frame recorded on the bus."),
        new("\u2026", "Traffic gap", "No frame was recorded for a long stretch of time."),
    ];

    // Declared last: static initialisers run in textual order and All reads the lists above.
    public static IReadOnlyList<PlotLegendEntry> All { get; } = [.. Base, .. ForActiveVehicleEventKinds()];
}
