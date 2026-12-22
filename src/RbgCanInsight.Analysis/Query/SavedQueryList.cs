using RbgCanInsight.Analysis.Projects;

namespace RbgCanInsight.Analysis.Query;

/// <summary>Names of the saved diagnostic queries of a project, as shown in the query box. <see cref="Refresh"/> re-reads
/// them when a project is opened or replaced and drops a selection that no longer exists.</summary>
public sealed class SavedQueryList
{
    public IReadOnlyList<string> Names { get; private set; } = Array.Empty<string>();

    public string? Selected { get; private set; }

    public void Select(string? name) => Selected = name;

    /// <summary>True when the names or the selection changed.</summary>
    public bool Refresh(AnalysisProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var names = SavedQueries.List(project).Select(f => f.Name).ToArray();
        var selected = Selected is { } current && names.Contains(current, StringComparer.Ordinal) ? current : null;
        var changed = !names.SequenceEqual(Names, StringComparer.Ordinal) || selected != Selected;
        Names = names;
        Selected = selected;
        return changed;
    }
}
