namespace RbgCanInsight.Analysis.Reports;

/// <summary>The fixed words the report writers add around the model.</summary>
public sealed record ReportWords(string Language, string Generated, string NotStamped, string Redacted, string Showing, string Page)
{
    public static ReportWords English { get; } = new("en", "Generated {0}", "Generation time not stamped",
        "identifiers redacted", "Showing {0} of {1} rows.", "Page {0} of {1}");
}

/// <summary>Puts a finished report in another language. The program's own texts are translated; names, codes and
/// values of the recording and of the loaded files are left as they are.</summary>
public static class ReportLocalization
{
    // Only the cells of these columns hold sentences written by the program.
    private static readonly HashSet<string> Sentences = new(StringComparer.Ordinal)
        { "Item", "Step", "Detail", "What it means", "Description", "Catalog description", "Summary", "Outcome", "Note", "Setting" };

    public static DiagnosticReportModel Translate(DiagnosticReportModel model, Func<string, string> translate, ReportWords words)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(translate);
        ReportTableModel Table(ReportTableModel t) => t with
        {
            Caption = translate(t.Caption),
            Headers = t.Headers.Select(translate).ToArray(),
            Rows = t.Rows.Select(row => (IReadOnlyList<string>)row.Select((cell, i) =>
                i < t.Headers.Count && (Sentences.Contains(t.Headers[i]) ||
                    t.Headers[i] == "Value" && t.Caption is "Import health" or "Settings") ? translate(cell) : cell).ToArray()).ToArray()
        };
        return model with
        {
            Title = translate(model.Title),
            Words = words,
            Sections = model.Sections.Select(s => s with
            {
                Title = translate(s.Title),
                Paragraphs = s.Paragraphs.Select(translate).ToArray(),
                Tables = s.Tables.Select(Table).ToArray()
            }).ToArray()
        };
    }
}
