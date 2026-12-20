using System.Globalization;
using System.Text;

namespace RbgCanInsight.TraceIO.Sessions;

/// <summary>Opaque identity of a log session: a root folder plus a session id that is only meaningful for that root.
/// String form: <c>rbgsession:&lt;root&gt;|&lt;id&gt;</c> (the separator and '%' are percent-escaped inside both parts).</summary>
public readonly record struct LogSessionKey(string Root, string Id)
{
    public const string Prefix = "rbgsession:";

    public override string ToString() => Prefix + Escape(Root) + "|" + Escape(Id);

    public static bool IsSessionKey(string? text) =>
        text is not null && text.StartsWith(Prefix, StringComparison.Ordinal);

    public static bool TryParse(string? text, out LogSessionKey key)
    {
        key = default;
        if (!IsSessionKey(text)) return false;
        var body = text![Prefix.Length..];
        var bar = body.IndexOf('|');
        if (bar <= 0 || bar == body.Length - 1 || body.IndexOf('|', bar + 1) >= 0) return false;
        if (!TryUnescape(body[..bar], out var root) || !TryUnescape(body[(bar + 1)..], out var id)) return false;
        key = new LogSessionKey(root, id);
        return true;
    }

    public static LogSessionKey Parse(string text) =>
        TryParse(text, out var key) ? key : throw new FormatException("Not a log session key.");

    private static string Escape(string value) => value.Replace("%", "%25").Replace("|", "%7C");

    private static bool TryUnescape(string value, out string result)
    {
        var sb = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '%') { sb.Append(value[i]); continue; }
            if (i + 2 >= value.Length)
            {
                result = string.Empty;
                return false;
            }

            var hex = value.Substring(i + 1, 2);
            if (hex == "25") sb.Append('%');
            else if (hex == "7C") sb.Append('|');
            else
            {
                result = string.Empty;
                return false;
            }

            i += 2;
        }

        result = sb.ToString();
        return result.Length > 0;
    }
}

public enum LogSessionKind { CanEdge, Generic }

/// <summary>How the splits of a session are placed on the session timeline.</summary>
public enum LogTimeBasis
{
    /// <summary>Every split carries an absolute start time; splits are aligned on the recorded clock.</summary>
    Absolute,
    /// <summary>At least one split has no absolute time; splits are chained one after another in file order.</summary>
    Sequential
}

/// <summary>One split file of a session with its probed time.</summary>
public sealed record LogSessionFile(LogFileEntry Entry, LogFormat Format, LogFileTimeInfo Time)
{
    public string Name => Entry.Name;
}

/// <summary>A group of split files that were recorded as one continuous session.</summary>
/// <param name="Key">Opaque identity (root + id).</param>
/// <param name="DeviceId">CANedge device id when the CANedge folder structure was recognised, else null.</param>
/// <param name="Files">Splits in session order: by absolute start for <see cref="LogTimeBasis.Absolute"/>, by natural file order otherwise.</param>
/// <param name="StartUnixNanoseconds">Absolute start (UTC) for Absolute sessions; null for Sequential ones.</param>
/// <param name="EndUnixNanoseconds">Absolute end when known or a lower bound (see <paramref name="EndIsLowerBound"/>).</param>
/// <param name="EndIsLowerBound">MF4 headers carry no end time: the shown end is the start of the last split (">=").</param>
/// <param name="Warnings">Human-readable notes (English) such as the missing-absolute-time fallback.</param>
public sealed record LogSession(
    LogSessionKey Key,
    LogSessionKind Kind,
    string DisplayName,
    string? DeviceId,
    LogFormat Format,
    IReadOnlyList<LogSessionFile> Files,
    LogTimeBasis TimeBasis,
    long? StartUnixNanoseconds,
    long? EndUnixNanoseconds,
    bool EndIsLowerBound,
    IReadOnlyList<string> Warnings)
{
    public int FileCount => Files.Count;
    public long TotalBytes => Files.Sum(file => file.Entry.Length);

    public DateTime? StartUtc => StartUnixNanoseconds is { } ns ? FromUnixNs(ns) : null;
    public DateTime? EndUtc => EndUnixNanoseconds is { } ns ? FromUnixNs(ns) : null;

    /// <summary>Known recorded span (lower bound when <see cref="EndIsLowerBound"/>); null for Sequential sessions.</summary>
    public TimeSpan? Duration =>
        StartUnixNanoseconds is { } s && EndUnixNanoseconds is { } e ? TimeSpan.FromTicks(Math.Max(0, e - s) / 100) : null;

    /// <summary>Display text such as "2024-03-05 10:00:00 (UTC)" or "start unknown".</summary>
    public string StartText => StartUtc is { } t ? t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC" : "start unknown";

    public string EndText => EndUtc is { } t
        ? (EndIsLowerBound ? ">= " : string.Empty) + t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC"
        : "end unknown";

    private static DateTime FromUnixNs(long ns) => DateTime.UnixEpoch.AddTicks(ns / 100);
}

/// <summary>A file discovery looked at and left out, with the reason (shown to the user, never silent).</summary>
public sealed record LogSkippedFile(string RelativePath, string Reason);

public sealed record LogDiscoveryResult(
    string Root,
    IReadOnlyList<LogSession> Sessions,
    IReadOnlyList<LogSkippedFile> Skipped);

public sealed record LogDiscoveryOptions
{
    /// <summary>Also treat <c>.csv</c> and <c>.txt</c> files as traces. Off by default.</summary>
    public bool IncludeTextFormats { get; init; }

    /// <summary>Generic grouping: two files whose absolute starts are at most this far apart belong to one session.</summary>
    public TimeSpan MaxSplitStartGap { get; init; } = TimeSpan.FromHours(2);

    /// <summary>Generic grouping: a file starting no later than the previous file's known end plus this tolerance joins it.</summary>
    public TimeSpan OverlapTolerance { get; init; } = TimeSpan.FromSeconds(60);

    public static LogDiscoveryOptions Default { get; } = new();
}
