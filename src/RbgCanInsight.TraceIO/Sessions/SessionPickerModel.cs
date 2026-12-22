using System.Globalization;

namespace RbgCanInsight.TraceIO.Sessions;

/// <summary>Column the session picker can be sorted by.</summary>
public enum SessionPickerSort { Start, Device, Duration, Files, Size }

/// <summary>Pure logic behind the session picker dialog: ordering, selection summary and the texts shown for a folder
/// that has no sessions or has files that were left out. Kept free of any UI type so it is fully unit tested.</summary>
public static class SessionPickerModel
{
    /// <summary>Rows in display order. Sessions with a known start come first (oldest first, or newest first when
    /// <paramref name="descending"/>); sessions without absolute time follow in name order. The sort is stable.</summary>
    public static IReadOnlyList<LogSessionCatalogRow> Sort(
        IEnumerable<LogSession> sessions, SessionPickerSort sort = SessionPickerSort.Start, bool descending = false)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        var list = sessions.ToList();
        IOrderedEnumerable<LogSession> ordered = sort switch
        {
            SessionPickerSort.Device => Direction(list, s => s.DeviceId ?? string.Empty, StringComparer.OrdinalIgnoreCase, descending),
            SessionPickerSort.Duration => Direction(list, s => s.Duration ?? TimeSpan.MinValue, Comparer<TimeSpan>.Default, descending),
            SessionPickerSort.Files => Direction(list, s => s.FileCount, Comparer<int>.Default, descending),
            SessionPickerSort.Size => Direction(list, s => s.TotalBytes, Comparer<long>.Default, descending),
            _ => StartOrder(list, descending)
        };
        return LogSessionCatalog.Describe(ordered.ThenBy(s => s.DisplayName, NaturalStringComparer.Instance)
            .ThenBy(s => s.Key.Id, StringComparer.Ordinal));
    }

    private static IOrderedEnumerable<LogSession> Direction<T>(
        List<LogSession> list, Func<LogSession, T> key, IComparer<T> comparer, bool descending) =>
        descending ? list.OrderByDescending(key, comparer) : list.OrderBy(key, comparer);

    private static IOrderedEnumerable<LogSession> StartOrder(List<LogSession> list, bool descending)
    {
        // Sessions without absolute time always sit after the dated ones, whatever the direction.
        var dated = descending
            ? list.OrderBy(s => s.StartUnixNanoseconds is null ? 1 : 0).ThenByDescending(s => s.StartUnixNanoseconds ?? 0L)
            : list.OrderBy(s => s.StartUnixNanoseconds is null ? 1 : 0).ThenBy(s => s.StartUnixNanoseconds ?? 0L);
        return dated;
    }

    /// <summary>One line describing the current selection, for example "2 sessions selected · 14 files · 1.2 GB".</summary>
    public static string SelectionSummary(IReadOnlyCollection<LogSessionCatalogRow> selected, IReadOnlyList<LogSession> all)
    {
        if (selected.Count == 0) return "No session selected.";
        var keys = selected.Select(row => row.Key).ToHashSet();
        var chosen = all.Where(s => keys.Contains(s.Key)).ToList();
        var files = chosen.Sum(s => s.FileCount);
        var bytes = chosen.Sum(s => s.TotalBytes);
        var sessions = selected.Count == 1 ? "1 session" : string.Create(CultureInfo.InvariantCulture, $"{selected.Count} sessions");
        var fileText = files == 1 ? "1 file" : string.Create(CultureInfo.InvariantCulture, $"{files} files");
        var text = $"{sessions} selected · {fileText} · {LogSessionCatalog.SizeText(bytes)}";
        if (selected.Count > 1) text += " · sessions are merged using the mode you choose next";
        return text;
    }

    /// <summary>Short text for the Warnings column: empty without warnings, else the first warning and how many more exist.</summary>
    public static string WarningText(LogSessionCatalogRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.Warnings.Count == 0) return string.Empty;
        return row.Warnings.Count == 1
            ? row.Warnings[0]
            : string.Create(CultureInfo.InvariantCulture, $"{row.Warnings[0]} (+{row.Warnings.Count - 1} more)");
    }

    /// <summary>Full warning text for the tooltip, one warning per line.</summary>
    public static string WarningTooltip(LogSessionCatalogRow row) => string.Join("\n", row.Warnings);

    /// <summary>Message for a folder without sessions, listing what was skipped and why.</summary>
    public static string EmptyFolderMessage(LogDiscoveryResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var text = "No log sessions were found in this folder. Supported files are MF4/MDF, BLF, ASC, TRC, PCAP/PCAPNG and LOG, " +
                   "also inside sub-folders (for example <device>/<session>/<file>.MF4).";
        var skipped = SkippedSummary(result.Skipped);
        return skipped.Length == 0 ? text : text + "\n\n" + skipped;
    }

    /// <summary>"3 files were left out: ..." with at most <paramref name="maxListed"/> reasons spelled out; empty when nothing was skipped.</summary>
    public static string SkippedSummary(IReadOnlyList<LogSkippedFile> skipped, int maxListed = 5)
    {
        if (skipped.Count == 0) return string.Empty;
        var lines = skipped.Take(maxListed).Select(item => $"{item.RelativePath}: {item.Reason}").ToList();
        var head = skipped.Count == 1 ? "1 file was left out:" : string.Create(CultureInfo.InvariantCulture, $"{skipped.Count} files were left out:");
        var more = skipped.Count > maxListed ? string.Create(CultureInfo.InvariantCulture, $"\n... and {skipped.Count - maxListed} more.") : string.Empty;
        return head + "\n" + string.Join("\n", lines) + more;
    }

    /// <summary>Title of the picker window, with the folder name (never a full path).</summary>
    public static string Title(string root, int sessionCount)
    {
        var name = Path.GetFileName(root.TrimEnd('/', '\\'));
        if (string.IsNullOrEmpty(name)) name = "selected folder";
        var count = sessionCount == 1 ? "1 session" : string.Create(CultureInfo.InvariantCulture, $"{sessionCount} sessions");
        return $"Open log session - {name} ({count})";
    }

    /// <summary>Keys of the chosen sessions in the order the user sees them (the import order of an unsorted merge).</summary>
    public static IReadOnlyList<string> KeysInOrder(IEnumerable<LogSessionCatalogRow> selected, IEnumerable<LogSessionCatalogRow> displayOrder)
    {
        var chosen = selected.Select(row => row.Key).ToHashSet();
        return [.. displayOrder.Where(row => chosen.Contains(row.Key)).Select(row => row.KeyText)];
    }
}

/// <summary>Turns what the importer reported about sessions into the warnings shown on the Dashboard.</summary>
public static class SessionImportNotices
{
    public const string NotAlignedCode = "SESSION_NOT_ALIGNED_ON_CLOCK";

    /// <summary>Warnings of the imported session sources: no absolute time (Sequential fallback), skipped splits and
    /// catalog warnings. Returns an empty list for a trace without log sessions. Each entry is display-ready English.</summary>
    public static IReadOnlyList<string> Build(IEnumerable<TraceSessionSourceSummary> sources, TraceImportHealthSnapshot health)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(health);
        var result = new List<string>();
        foreach (var source in sources)
        {
            if (source.LogSession is not { } session) continue;
            foreach (var warning in session.Warnings)
                result.Add($"{session.DisplayName}: {warning}");
        }

        foreach (var issue in health.IssueExamples)
        {
            // Missing absolute time is already reported by the session's own warnings above.
            if (issue.Code is not (LogSessionSource.SplitSkippedCode or NotAlignedCode)) continue;
            if (!result.Contains(issue.Explanation)) result.Add(issue.Explanation);
        }

        return result;
    }

    /// <summary>One notice line for the banner: the first warning plus how many more exist.</summary>
    public static string? Summarize(IReadOnlyList<string> warnings, int maxChars = 220)
    {
        if (warnings.Count == 0) return null;
        var first = warnings[0];
        if (first.Length > maxChars) first = first[..(maxChars - 1)] + "…";
        return warnings.Count == 1
            ? first
            : string.Create(CultureInfo.InvariantCulture, $"{first} (+{warnings.Count - 1} more warning(s), see import health on the Dashboard)");
    }
}
