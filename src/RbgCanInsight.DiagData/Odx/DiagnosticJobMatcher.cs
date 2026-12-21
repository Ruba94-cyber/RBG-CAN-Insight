namespace RbgCanInsight.DiagData;

/// <summary>A job whose declared service sequence equals an observed one. Observed evidence only: the trace shows
/// the same services, not that the tester ran the job.</summary>
public sealed record DiagnosticJobMatch(DiagnosticJob Job, string Certainty, string Note);

/// <summary>Finds ECU jobs whose DIAG-COMM sequence equals an observed service sequence.</summary>
public static class DiagnosticJobMatcher
{
    public const string Probable = "Probable";

    /// <summary>The identifier (DID/routine id) is compared only when the declared service carries one and the
    /// observation provides one. A job with fewer than two declared services is never matched: a single service
    /// would label every plain request.</summary>
    public static IReadOnlyList<DiagnosticJobMatch> Match(
        DidCatalog catalog, IReadOnlyList<(byte ServiceId, int? Identifier)> observed)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(observed);
        var result = new List<DiagnosticJobMatch>();
        foreach (var job in catalog.Jobs)
        {
            if (job.DiagCommNames.Count < 2 || job.DiagCommNames.Count != observed.Count || job.UnresolvedDiagComms.Count > 0) continue;
            var ok = true;
            for (var i = 0; i < observed.Count && ok; i++)
            {
                var declared = catalog.ServiceDefinitions.Where(s => s.Name == job.DiagCommNames[i]).ToArray();
                ok = declared.Length > 0 && declared.Any(s => s.ServiceId == observed[i].ServiceId &&
                    (s.Identifier is null || observed[i].Identifier is null || s.Identifier == observed[i].Identifier));
            }
            if (ok)
                result.Add(new DiagnosticJobMatch(job, Probable,
                    $"Possible ECU job '{job.DisplayName}': the observed services equal its declared sequence ({string.Join(" > ", job.DiagCommNames)})."));
        }
        return result;
    }
}
