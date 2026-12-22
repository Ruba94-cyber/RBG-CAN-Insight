namespace RbgCanInsight.TraceIO.Sessions;

/// <summary>Trace format families used to keep different formats out of the same session.</summary>
public enum LogFormat { Mf4, Blf, Asc, Trc, Pcap, Candump, Csv, Text }

public static class LogFormats
{
    /// <summary>Maps a file extension (with or without the dot, any case) to a format family. The ambiguous
    /// text formats (<c>.csv</c>, <c>.txt</c>) are only recognised when <paramref name="includeTextFormats"/> is set,
    /// so folders with notes or exported tables are not mistaken for traces.</summary>
    public static LogFormat? FromExtension(string? extension, bool includeTextFormats)
    {
        if (string.IsNullOrEmpty(extension)) return null;
        var ext = extension.TrimStart('.').ToLowerInvariant();
        return ext switch
        {
            "mf4" or "mdf" => LogFormat.Mf4,
            "blf" => LogFormat.Blf,
            "asc" => LogFormat.Asc,
            "trc" => LogFormat.Trc,
            "pcap" or "pcapng" => LogFormat.Pcap,
            "log" => LogFormat.Candump,
            "csv" when includeTextFormats => LogFormat.Csv,
            "txt" when includeTextFormats => LogFormat.Text,
            _ => null
        };
    }

    /// <summary>Extensions that are explicitly not supported but common next to supported ones; reported, not imported.</summary>
    public static bool IsUnsupportedLoggerExtension(string? extension) =>
        extension is not null && extension.TrimStart('.').ToLowerInvariant() is "mfc" or "mfe" or "mfm";
}
