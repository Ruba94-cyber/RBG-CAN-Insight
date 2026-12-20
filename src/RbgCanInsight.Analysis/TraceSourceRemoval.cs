using System.Globalization;

namespace RbgCanInsight.Analysis;

/// <summary>A decoded signal identified independently of the logger index: the cross-recording key plus the
/// physical source file it was recorded from. Logger indices renumber when a file is removed, so plots and
/// watch rows must be re-resolved by this pair.</summary>
public readonly record struct SignalSourceRef(string CrossRecordingKey, string? SourcePath);

/// <summary>What removing one or more trace sources took with it (items counted after the reload, so anything
/// that could not be re-applied to the remaining data is included). Zero items are never described.</summary>
public sealed record SourceRemovalImpact(
    int Sources = 0, int Plots = 0, int Watches = 0, int DerivedSignals = 0, int Markers = 0, int AnalysisTabs = 0)
{
    public bool HasDependents => Plots + Watches + DerivedSignals + Markers + AnalysisTabs > 0;

    /// <summary>One-sentence summary for the notice banner, e.g.
    /// "Removed 2 files (a.asc, b.asc). Also dropped 1 plotted signal, 3 markers." Returns an empty string when
    /// nothing was removed.</summary>
    public string Describe(IReadOnlyList<string>? sourceNames = null)
    {
        var text = string.Empty;
        if (Sources > 0)
        {
            text = "Removed " + Count(Sources, "file", "files");
            if (sourceNames is { Count: > 0 })
            {
                var shown = sourceNames.Take(3).ToList();
                text += " (" + string.Join(", ", shown) + (sourceNames.Count > shown.Count ? ", …" : string.Empty) + ")";
            }
            text += ".";
        }

        var items = new List<string>();
        if (Plots > 0) items.Add(Count(Plots, "plotted signal", "plotted signals"));
        if (Watches > 0) items.Add(Count(Watches, "watched signal", "watched signals"));
        if (DerivedSignals > 0) items.Add(Count(DerivedSignals, "derived signal", "derived signals"));
        if (Markers > 0) items.Add(Count(Markers, "marker", "markers"));
        if (AnalysisTabs > 0) items.Add(Count(AnalysisTabs, "analysis tab", "analysis tabs"));
        if (items.Count > 0)
            text += (text.Length > 0 ? " Also dropped " : "Dropped ") + string.Join(", ", items) + ".";
        return text;
    }

    private static string Count(int n, string singular, string plural) =>
        n.ToString(CultureInfo.InvariantCulture) + " " + (n == 1 ? singular : plural);
}

/// <summary>Pure helpers behind "Remove file(s) from the workspace": which sources remain, and how plots and
/// watch rows are matched again after the remaining files were reloaded.</summary>
public static class TraceSourceRemoval
{
    public static bool SamePath(string? a, string? b)
    {
        if (a is null || b is null) return false;
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        // A session key is an identity, not a path: only equal keys are the same source.
        if (SessionReferenceKey.IsSessionKey(a) || SessionReferenceKey.IsSessionKey(b)) return false;
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public static bool IsRemoved(string? path, IEnumerable<string> removed) =>
        path is not null && removed.Any(item => SamePath(item, path));

    /// <summary>The workspace paths that are actually present and requested for removal (no duplicates).</summary>
    public static IReadOnlyList<string> Removable(IReadOnlyList<string> workspace, IEnumerable<string> requested)
    {
        var wanted = requested.ToList();
        return workspace.Where(path => IsRemoved(path, wanted)).ToArray();
    }

    /// <summary>The workspace paths that stay after removing <paramref name="requested"/>, in original order.</summary>
    public static IReadOnlyList<string> Remaining(IReadOnlyList<string> workspace, IEnumerable<string> requested)
    {
        var wanted = requested.ToList();
        return workspace.Where(path => !IsRemoved(path, wanted)).ToArray();
    }

    /// <summary>References that do not depend on a removed source. A reference with no known source path is kept
    /// (it cannot be attributed to a removed file).</summary>
    public static IReadOnlyList<SignalSourceRef> Survivors(
        IReadOnlyList<SignalSourceRef> refs, IEnumerable<string> removed)
    {
        var gone = removed.ToList();
        return refs.Where(item => item.SourcePath is null || !IsRemoved(item.SourcePath, gone)).ToArray();
    }

    /// <summary>For each wanted reference, the index of the matching entry in <paramref name="available"/> or -1.
    /// Matching is by cross-recording key AND source path; a wanted reference without a path matches only when
    /// exactly one available signal has that key. Logger indices are never compared.</summary>
    public static int[] Resolve(IReadOnlyList<SignalSourceRef> wanted, IReadOnlyList<SignalSourceRef> available)
    {
        var result = new int[wanted.Count];
        for (var i = 0; i < wanted.Count; i++)
        {
            var w = wanted[i];
            result[i] = -1;
            var candidates = new List<int>();
            for (var j = 0; j < available.Count; j++)
                if (string.Equals(available[j].CrossRecordingKey, w.CrossRecordingKey, StringComparison.Ordinal))
                    candidates.Add(j);
            if (w.SourcePath is null || candidates.Any(j => available[j].SourcePath is null))
            {
                if (candidates.Count == 1) result[i] = candidates[0];
                continue;
            }
            foreach (var j in candidates)
                if (SamePath(available[j].SourcePath, w.SourcePath)) { result[i] = j; break; }
        }
        return result;
    }

    /// <summary>Items present before the removal that were not re-applied afterwards.</summary>
    public static int Lost(int snapshotCount, int appliedCount) => Math.Max(0, snapshotCount - appliedCount);
}
