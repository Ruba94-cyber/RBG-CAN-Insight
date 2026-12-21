using System.Globalization;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.DiagData;
using RbgCanInsight.TraceIO;

namespace RbgCanInsight.Analysis.Reports;

/// <summary>What the conformance workbook contains.</summary>
public sealed record ConformanceWorkbookOptions
{
    /// <summary>Redactor applied to every free-text cell (VINs, paths, ...); <see langword="null"/> leaves text unchanged.</summary>
    public IRedactor? Redactor { get; init; }

    /// <summary>Frame numbers listed per finding in the Findings sheet (the rest is summarised as a count).</summary>
    public int MaxEvidenceFrames { get; init; } = 32;

    /// <summary>Optional trace name for the Summary sheet.</summary>
    public string? TraceName { get; init; }
}

/// <summary>Excel export of the conformance findings (the same rows as the grid and the CSV export): sheets Summary,
/// Findings and Rules written with <see cref="StructuredWorkbookExport"/>. The caller passes the rows it wants exported
/// (for example the grid after its filters); the Findings sheet has exactly one row per given finding.</summary>
public static class ConformanceWorkbookExport
{
    public const string SummarySheet = "Summary";
    public const string FindingsSheet = "Findings";
    public const string RulesSheet = "Rules";

    public static readonly IReadOnlyList<string> FindingHeaders =
    [
        "Rule", "Title", "Source", "Severity", "ECU", "Subject", "Count", "Time [s]", "Message", "First frame",
        "Evidence frames", "Evidence frames (total)", "Catalog reading", "Caveat"
    ];

    public static IReadOnlyList<ExportSheet> BuildSheets(IReadOnlyList<ConformanceRow> findings,
        IReadOnlyList<DidCatalog>? catalogs = null, ConformanceWorkbookOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(findings);
        options ??= new ConformanceWorkbookOptions();
        var redactor = options.Redactor ?? NullRedactor.Instance;
        var cap = Math.Max(0, options.MaxEvidenceFrames);
        string R(string? text) => redactor.Redact(text ?? "");
        string I(long value) => value.ToString(CultureInfo.InvariantCulture);

        // Findings: one row per finding, in the order given.
        var findingRows = new List<IReadOnlyList<string>>(findings.Count);
        foreach (var f in findings)
        {
            var frames = f.FrameIndices.Select(i => i + 1).ToArray();
            findingRows.Add(new[]
            {
                f.RuleId, R(f.RuleTitle), f.SourceText, f.SeverityText, R(f.Ecu), R(f.Subject), I(f.Count),
                (f.TimestampNanoseconds / 1_000_000_000d).ToString("F6", CultureInfo.InvariantCulture), R(f.Message),
                frames.Length > 0 ? I(frames[0]) : "", string.Join(' ', frames.Take(cap).Select(i => I(i))) +
                (frames.Length > cap ? " ..." : ""), I(frames.Length), R(f.CatalogText), R(f.Caveat)
            });
        }
        var findingSheet = new ExportSheet(FindingsSheet, FindingHeaders, findingRows, new HashSet<int> { 6, 7, 9, 11 });

        // Summary: overview, counts by rule and by severity, loaded catalogs.
        var summary = new List<IReadOnlyList<string>>
        {
            Row("Overview", "Trace", R(Path.GetFileName(options.TraceName ?? ""))),
            Row("Overview", "Findings", I(findings.Count)),
            Row("Overview", "Rules", I(findings.Select(f => f.RuleId).Distinct(StringComparer.Ordinal).Count())),
            Row("Overview", "Occurrences (sum of counts)", I(findings.Sum(f => (long)f.Count)))
        };
        foreach (var g in findings.GroupBy(f => f.SeverityText).OrderBy(g => g.Key, StringComparer.Ordinal))
            summary.Add(Row("By severity", g.Key, I(g.Count())));
        foreach (var g in findings.GroupBy(f => f.RuleId, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            summary.Add(Row("By rule", $"{g.Key} {R(g.First().RuleTitle)}".TrimEnd(), I(g.Count())));
        foreach (var c in catalogs ?? [])
            summary.Add(Row("Catalog", R(c.Name), $"ECU {R(c.Ecu)}; source {R(Path.GetFileName(c.SourcePath ?? ""))}"));
        var summarySheet = new ExportSheet(SummarySheet, ["Section", "Item", "Value"], summary);

        // Rules: every rule that occurs, with its title, source and caveat.
        var rules = findings.GroupBy(f => f.RuleId, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (IReadOnlyList<string>)new[]
            {
                g.Key, R(g.First().RuleTitle), g.First().SourceText, R(g.First().Caveat)
            }).ToList();
        var rulesSheet = new ExportSheet(RulesSheet, ["Rule", "Title", "Source", "Caveat"], rules);

        return [summarySheet, findingSheet, rulesSheet];
    }

    /// <summary>Writes the workbook to <paramref name="path"/> (a temporary file is promoted only when complete).</summary>
    public static void Write(string path, IReadOnlyList<ConformanceRow> findings,
        IReadOnlyList<DidCatalog>? catalogs = null, ConformanceWorkbookOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var sheets = BuildSheets(findings, catalogs, options);
        var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            StructuredWorkbookExport.Write(temp, sheets);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
        }
    }

    private static IReadOnlyList<string> Row(string a, string b, string c) => new[] { a, b, c };
}
