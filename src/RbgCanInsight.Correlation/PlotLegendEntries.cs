namespace RbgCanInsight.Correlation;

/// <summary>One row of the plot's symbol legend: a glyph, its short title and a one-line meaning.</summary>
public sealed record PlotLegendEntry(string Symbol, string Title, string Description);

/// <summary>The symbols the plot and its event strip use, in the order the legend popup lists them.
/// Pure data so the wording can be tested without a window.</summary>
public static class PlotLegendEntries
{
    public const int MaxDescriptionLength = 90;

    public static IReadOnlyList<PlotLegendEntry> All { get; } =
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
}
