using System.Globalization;

namespace RbgCanInsight.TraceIO.Sessions;

/// <summary>One row of the session picker / Dashboard catalog: everything the user needs to recognise a session.
/// All text is display-ready English. The end time of MF4 sessions is a lower bound and is shown with ">=".</summary>
public sealed record LogSessionCatalogRow(
    LogSessionKey Key,
    string DisplayName,
    string Device,
    string Start,
    string End,
    string Duration,
    int FileCount,
    string Size,
    IReadOnlyList<string> Warnings)
{
    public bool HasWarnings => Warnings.Count > 0;

    /// <summary>The key in its stored string form (what a workspace or project keeps for the session).</summary>
    public string KeyText => Key.ToString();
}

public static class LogSessionCatalog
{
    public static LogSessionCatalogRow Describe(LogSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new LogSessionCatalogRow(
            session.Key,
            session.DisplayName,
            session.DeviceId ?? "-",
            session.StartText,
            session.EndText,
            DurationText(session),
            session.FileCount,
            SizeText(session.TotalBytes),
            session.Warnings);
    }

    public static IReadOnlyList<LogSessionCatalogRow> Describe(IEnumerable<LogSession> sessions) =>
        [.. sessions.Select(Describe)];

    /// <summary>Duration text: "1h 02m 03s", prefixed with ">= " when the end is only a lower bound, "unknown" without absolute time.</summary>
    public static string DurationText(LogSession session)
    {
        if (session.Duration is not { } span) return "unknown";
        return (session.EndIsLowerBound ? ">= " : string.Empty) + FormatSpan(span);
    }

    public static string FormatSpan(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        var totalHours = (long)span.TotalHours;
        if (totalHours >= 1)
            return string.Create(CultureInfo.InvariantCulture, $"{totalHours}h {span.Minutes:D2}m {span.Seconds:D2}s");
        if (span.TotalMinutes >= 1)
            return string.Create(CultureInfo.InvariantCulture, $"{span.Minutes}m {span.Seconds:D2}s");
        return string.Create(CultureInfo.InvariantCulture, $"{span.TotalSeconds:0.#}s");
    }

    public static string SizeText(long bytes) => bytes switch
    {
        < 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes} B"),
        < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.#} KB"),
        < 1024L * 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0 / 1024.0:0.#} MB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0 / 1024.0 / 1024.0:0.##} GB")
    };

    /// <summary>Catalog line for a session that was imported as a source: uses the resolved session when present.</summary>
    public static LogSessionCatalogRow? Describe(TraceSessionSourceSummary source) =>
        source.LogSession is { } session ? Describe(session) : null;
}
