namespace RbgCanInsight.Correlation;

/// <summary>What happened at a point in time that is worth marking above the plot.</summary>
public enum PlotEventKind
{
    UdsRequest,
    UdsResponse,
    Nrc,
    Dtc,
    ErrorFrame,
    Gap,
    Marker,
    // Kinds below are produced only by detectors of the vehicle-event pipeline (Analysis/Events). Append only.
    /// <summary>Bus error burst, error-passive or bus-off state.</summary>
    BusState,
    NetworkManagement,
    PowerState,
    SignalRule,
    DiagnosticState,
    Transfer,
    Conformance,
    // Added in roadmap 3 (R3-19); append only.
    /// <summary>Cycle-time deviation, timeout or message loss.</summary>
    Timing,
    /// <summary>Gateway routing latency, loss, mismatch or duplicate.</summary>
    Gateway,
    /// <summary>E2E protection failure.</summary>
    E2E,
    /// <summary>Signal plausibility finding.</summary>
    Plausibility
}

/// <summary>One mark on the event strip. <see cref="FrameIndex"/> is the trace frame to open when the
/// mark is clicked, or -1 when the event has no single frame.</summary>
public sealed record PlotEvent(long TimestampNanoseconds, PlotEventKind Kind, string Label, int FrameIndex);

/// <summary>A user marker (bookmark) as the event builder needs it.</summary>
public sealed record PlotMarkerInfo(long TimestampNanoseconds, string Label, int FrameIndex);

/// <summary>Glyph, short name and legend wording of each event kind, shared by the strip and the legend.</summary>
public static class PlotEventStyle
{
    public static string Glyph(PlotEventKind kind) => kind switch
    {
        PlotEventKind.UdsRequest => "\u2192",
        PlotEventKind.UdsResponse => "\u2190",
        PlotEventKind.Nrc => "\u2716",
        PlotEventKind.Dtc => "\u25C6",
        PlotEventKind.ErrorFrame => "\u26A0",
        PlotEventKind.Gap => "\u2026",
        PlotEventKind.Marker => "\u2691",
        PlotEventKind.BusState => "\u26D4",
        PlotEventKind.NetworkManagement => "\u21C4",
        PlotEventKind.PowerState => "\u26A1",
        PlotEventKind.SignalRule => "\u25B2",
        PlotEventKind.DiagnosticState => "\u25A3",
        PlotEventKind.Transfer => "\u21E9",
        PlotEventKind.Conformance => "\u2260",
        PlotEventKind.Timing => "\u23F1",
        PlotEventKind.Gateway => "\u21C6",
        PlotEventKind.E2E => "\u2713",
        PlotEventKind.Plausibility => "\u223F",
        _ => "?"
    };

    public static string Name(PlotEventKind kind) => kind switch
    {
        PlotEventKind.UdsRequest => "UDS request",
        PlotEventKind.UdsResponse => "UDS response",
        PlotEventKind.Nrc => "Negative response (NRC)",
        PlotEventKind.Dtc => "DTC",
        PlotEventKind.ErrorFrame => "Bus error frame",
        PlotEventKind.Gap => "Traffic gap",
        PlotEventKind.Marker => "Bookmark",
        PlotEventKind.BusState => "Bus state (errors, bus-off)",
        PlotEventKind.NetworkManagement => "Network management",
        PlotEventKind.PowerState => "Power state (wake, sleep)",
        PlotEventKind.SignalRule => "Signal rule",
        PlotEventKind.DiagnosticState => "ECU state",
        PlotEventKind.Transfer => "Download / flash step",
        PlotEventKind.Conformance => "Conformance finding",
        PlotEventKind.Timing => "Timing (cycle, timeout, loss)",
        PlotEventKind.Gateway => "Gateway routing",
        PlotEventKind.E2E => "E2E protection",
        PlotEventKind.Plausibility => "Signal plausibility",
        _ => kind.ToString()
    };

    /// <summary>Colour as RGB hex (no alpha), chosen to stay distinguishable on light and dark surfaces.</summary>
    public static string ColorHex(PlotEventKind kind) => kind switch
    {
        PlotEventKind.UdsRequest => "1F6FEB",
        PlotEventKind.UdsResponse => "1A7F37",
        PlotEventKind.Nrc => "CF222E",
        PlotEventKind.Dtc => "BF8700",
        PlotEventKind.ErrorFrame => "D1242F",
        PlotEventKind.Gap => "6E7781",
        PlotEventKind.Marker => "8250DF",
        PlotEventKind.BusState => "A40E26",
        PlotEventKind.NetworkManagement => "0969DA",
        PlotEventKind.PowerState => "9A6700",
        PlotEventKind.SignalRule => "BF3989",
        PlotEventKind.DiagnosticState => "1B7C83",
        PlotEventKind.Transfer => "6639BA",
        PlotEventKind.Conformance => "953800",
        PlotEventKind.Timing => "C4510B",
        PlotEventKind.Gateway => "0A7F8F",
        PlotEventKind.E2E => "8E1B5B",
        PlotEventKind.Plausibility => "A8419B",
        _ => "6E7781"
    };

    /// <summary>When several kinds share one pixel group, the most important one is shown (higher wins).</summary>
    public static int Priority(PlotEventKind kind) => kind switch
    {
        PlotEventKind.Nrc => 6,
        PlotEventKind.ErrorFrame => 5,
        PlotEventKind.BusState => 5,
        PlotEventKind.Dtc => 4,
        PlotEventKind.SignalRule => 4,
        PlotEventKind.Conformance => 4,
        PlotEventKind.E2E => 4,
        PlotEventKind.Timing => 4,
        PlotEventKind.Gateway => 3,
        PlotEventKind.Plausibility => 3,
        PlotEventKind.NetworkManagement => 3,
        PlotEventKind.PowerState => 3,
        PlotEventKind.DiagnosticState => 3,
        PlotEventKind.Transfer => 2,
        PlotEventKind.Marker => 3,
        PlotEventKind.Gap => 2,
        PlotEventKind.UdsRequest => 1,
        PlotEventKind.UdsResponse => 1,
        _ => 0
    };

    /// <summary>The kinds the original strip always offers.</summary>
    public static IReadOnlyList<PlotEventKind> CoreKinds { get; } =
    [
        PlotEventKind.UdsRequest, PlotEventKind.UdsResponse, PlotEventKind.Nrc, PlotEventKind.Dtc,
        PlotEventKind.ErrorFrame, PlotEventKind.Gap, PlotEventKind.Marker
    ];

    /// <summary>The kinds the strip filter and legend offer: the core kinds plus the kinds of every detector
    /// slot that is implemented. Kinds nobody can produce yet are not shown.</summary>
    public static IReadOnlyList<PlotEventKind> ActiveKinds { get; } = ComputeActiveKinds();

    private static IReadOnlyList<PlotEventKind> ComputeActiveKinds()
    {
        var active = new HashSet<PlotEventKind>(CoreKinds);
        foreach (var category in RbgCanInsight.Analysis.Events.VehicleEventDetectorRegistry.Default.ImplementedCategories)
            active.Add(PlotEventBuilder.KindOf(category));
        return Enum.GetValues<PlotEventKind>().Where(active.Contains).ToArray();
    }
}
