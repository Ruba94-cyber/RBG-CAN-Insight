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
    Marker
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
        _ => "6E7781"
    };

    /// <summary>When several kinds share one pixel group, the most important one is shown (higher wins).</summary>
    public static int Priority(PlotEventKind kind) => kind switch
    {
        PlotEventKind.Nrc => 6,
        PlotEventKind.ErrorFrame => 5,
        PlotEventKind.Dtc => 4,
        PlotEventKind.Marker => 3,
        PlotEventKind.Gap => 2,
        PlotEventKind.UdsRequest => 1,
        PlotEventKind.UdsResponse => 1,
        _ => 0
    };
}
