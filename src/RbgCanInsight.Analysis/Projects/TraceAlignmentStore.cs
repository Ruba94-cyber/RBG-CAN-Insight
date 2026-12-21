using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis.Projects;

/// <summary>Estimates the clock offset between two traces from their diagnostic requests, and remembers it on the
/// project's trace reference so a later comparison starts aligned.</summary>
public static class TraceAlignmentStore
{
    private const long Ms = 1_000_000L;

    /// <summary>Manual offset in milliseconds (added to candidate times) wins; otherwise the first matching requests of the
    /// most frequent shared request are used as anchors. Null when nothing aligns.</summary>
    public static TraceAlignmentResult? Estimate(
        IReadOnlyList<DiagnosticTransaction> baseline, IReadOnlyList<DiagnosticTransaction> candidate, double? manualOffsetMilliseconds = null)
    {
        if (manualOffsetMilliseconds is { } manual)
            return new((long)Math.Round(manual * Ms), 0, 0, 1.0, false, 0, 0, "manual", "Offset entered by the user.");
        static string Key(DiagnosticTransaction t) => string.Concat(t.Request!.Payload.Take(3).Select(x => x.ToString("X2")));
        var withRequest = baseline.Where(t => t.Request is { Payload.Length: > 0 }).ToArray();
        var candidateKeys = candidate.Where(t => t.Request is { Payload.Length: > 0 }).Select(Key).ToHashSet();
        var shared = withRequest.Where(t => candidateKeys.Contains(Key(t))).GroupBy(Key)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).FirstOrDefault();
        if (shared is null) return null;
        var prefix = shared.First().Request!.Payload.Take(3).ToArray();
        var anchors = TraceAlignment.RequestAnchors(baseline, candidate, prefix);
        return TraceAlignment.FromAnchors(anchors);
    }

    public static TraceFileRef? Find(AnalysisProject project, string tracePath)
    {
        static string Name(string path) => path.Replace('\\', '/').Split('/')[^1];
        var name = Name(tracePath);
        return project.TraceFiles.FirstOrDefault(t => string.Equals(t.Path, tracePath, StringComparison.OrdinalIgnoreCase))
            ?? project.TraceFiles.FirstOrDefault(t => string.Equals(Name(t.Path), name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Stores the offset (and drift) on the matching trace ref. False when the project has no such trace.</summary>
    public static bool Remember(AnalysisProject project, string tracePath, TraceAlignmentResult? result)
    {
        if (result is null || Find(project, tracePath) is not { } file) return false;
        file.AlignmentOffsetNanoseconds = result.OffsetNanoseconds;
        file.AlignmentDriftPpm = result.DriftPpm == 0 ? null : result.DriftPpm;
        return true;
    }

    public static long? RememberedOffset(AnalysisProject project, string tracePath) =>
        Find(project, tracePath)?.AlignmentOffsetNanoseconds;
}
