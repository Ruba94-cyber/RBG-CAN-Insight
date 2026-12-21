using RbgCanInsight.Analysis.Projects;

namespace RbgCanInsight.Analysis.Query;

/// <summary>Saved diagnostic queries live in <see cref="AnalysisProject.Filters"/> with <see cref="SavedFilter.Kind"/> =
/// <see cref="SavedFilterKinds.Diagnostic"/>; frame filters (no kind, or "Frame") are never touched by these helpers.</summary>
public static class SavedQueries
{
    public static IReadOnlyList<SavedFilter> List(AnalysisProject project) =>
        project.Filters.Where(IsDiagnostic).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToArray();

    public static bool IsDiagnostic(SavedFilter filter) =>
        string.Equals(filter.Kind, SavedFilterKinds.Diagnostic, StringComparison.OrdinalIgnoreCase);

    /// <summary>Adds or replaces the diagnostic query of that name (case-insensitive). The text must parse.</summary>
    /// <exception cref="ArgumentException">The name is empty or the query does not parse.</exception>
    public static SavedFilter Save(AnalysisProject project, string name, string queryText, DiagnosticQueryOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A saved query needs a name.", nameof(name));
        var parsed = DiagnosticQuery.Parse(queryText, options);
        if (!parsed.IsValid) throw new ArgumentException("The query is not valid: " + parsed.FeedbackText, nameof(queryText));
        var existing = project.Filters.FirstOrDefault(f => IsDiagnostic(f) && string.Equals(f.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            existing = new SavedFilter { Name = name.Trim(), Kind = SavedFilterKinds.Diagnostic };
            project.Filters.Add(existing);
        }
        existing.SearchText = queryText;
        existing.FilterExpression = null;
        return existing;
    }

    public static bool Remove(AnalysisProject project, string name) =>
        project.Filters.RemoveAll(f => IsDiagnostic(f) && string.Equals(f.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase)) > 0;
}
