using System.Globalization;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Analysis.Reports;
using RbgCanInsight.Dbc;
using RbgCanInsight.DiagData;
using RbgCanInsight.TraceIO;

namespace RbgCanInsight.Cli;

/// <summary>Headless HTML / PDF diagnostic report (<c>report html|pdf</c>).</summary>
public static partial class CliCommands
{
    /// <summary>Everything the document commands and the workflow commands load from one trace.</summary>
    internal sealed record LoadedTrace(
        string Path, IReadOnlyList<RbgCanInsight.Domain.CanFrame> Frames, TraceImportHealthSnapshot Health,
        IReadOnlyList<DidCatalog> Catalogs, IReadOnlyList<DbcDatabase> Databases, AnalysisProject? Project);

    internal static async Task<LoadedTrace> LoadTraceAsync(
        string tracePath, IEnumerable<string>? dbcPaths, IEnumerable<string>? catalogPaths, string? projectPath, CancellationToken ct)
    {
        if (!File.Exists(tracePath)) throw new FileNotFoundException($"File not found: {Path.GetFileName(tracePath)}");
        if (!TraceImporter.IsSupported(tracePath))
            throw new NotSupportedException($"Unsupported trace format '{Path.GetExtension(tracePath)}'.");
        var imported = await TraceImporter.ReadAllAsync(tracePath, ct);

        var databases = new List<DbcDatabase>();
        foreach (var p in dbcPaths ?? [])
        {
            if (!File.Exists(p)) throw new FileNotFoundException($"File not found: {Path.GetFileName(p)}");
            databases.Add(new DbcParser().ParseFile(p));
        }
        var catalogs = new List<DidCatalog>();
        foreach (var p in catalogPaths ?? []) catalogs.AddRange(LoadCatalogs(p));

        AnalysisProject? project = null;
        if (projectPath is not null)
        {
            if (!File.Exists(projectPath)) throw new FileNotFoundException($"File not found: {Path.GetFileName(projectPath)}");
            try { project = ProjectStore.Load(projectPath).Project; }
            catch (ProjectFormatException ex) { throw new InvalidDataException("--project: " + ex.Message, ex); }
            foreach (var c in project.CatalogFiles)
                if (ProjectStore.ResolvePath(projectPath, c) is { } resolved && File.Exists(resolved) && catalogPaths is null)
                    catalogs.AddRange(LoadCatalogs(resolved));
        }
        return new LoadedTrace(tracePath, imported.CanFrames, imported.Health, catalogs, databases, project);
    }

    internal static VehicleEventServices ComposeServices(LoadedTrace t) =>
        VehicleEventServicesComposer.Compose(null, t.Databases, t.Catalogs, null);

    internal static List<KeyValuePair<string, string>> ImportHealthPairs(TraceImportHealthSnapshot h)
    {
        var inv = CultureInfo.InvariantCulture;
        var list = new List<KeyValuePair<string, string>>
        {
            new("Format", h.Format),
            new("Status", h.Status),
            new("CAN frames", h.Frames.ToString("N0", inv)),
            new("Rejected data records", h.RejectedRecords.ToString("N0", inv)),
            new("Out-of-order timestamps", h.OutOfOrderTimestamps.ToString("N0", inv)),
            new("Unsupported object records", h.UnsupportedObjectRecords.ToString("N0", inv)),
            new("Requires review", h.RequiresReview ? "yes" : "no")
        };
        if (h.FailureMessage is { Length: > 0 } fm) list.Add(new("Failure", fm));
        foreach (var issue in h.IssueExamples.Take(10))
            list.Add(new($"Issue {issue.Code} ({issue.Severity})", issue.Explanation));
        return list;
    }

    private static async Task<int> ReportDocumentAsync(string kind, string[] rest, TextWriter o, CancellationToken ct)
    {
        var (pos, opts) = Parse(rest, 2, 2, ["--dbc", "--catalog", "--project", "--redact", "--stamp", "--max-rows", "--title"],
            multi: ["--dbc", "--catalog"], flags: ["--redact"]);
        var maxRows = 200;
        if (opts.TryGetValue("--max-rows", out var mr))
            maxRows = int.TryParse(mr[0], NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 && n <= 1_000_000
                ? n : throw new UsageException("--max-rows expects a whole number between 1 and 1000000.");

        var trace = await LoadTraceAsync(pos[0], opts.GetValueOrDefault("--dbc"), opts.GetValueOrDefault("--catalog"),
            opts.TryGetValue("--project", out var pj) ? pj[0] : null, ct);
        var data = DiagnosticReportData.Compute(trace.Frames, trace.Catalogs, ComposeServices(trace), ct);

        var settings = new List<KeyValuePair<string, string>>();
        settings.AddRange(opts.GetValueOrDefault("--dbc")?.Select(p => new KeyValuePair<string, string>("DBC", Path.GetFileName(p))) ?? []);
        if (trace.Project is { } project) settings.Add(new("Project", string.IsNullOrWhiteSpace(project.Name) ? "(unnamed)" : project.Name));

        var options = new DiagnosticReportOptions
        {
            Title = opts.TryGetValue("--title", out var title) ? title[0] : "RBG CAN Insight diagnostic report",
            GeneratedText = opts.TryGetValue("--stamp", out var stamp) ? stamp[0] : "",
            Redact = opts.ContainsKey("--redact"),
            MaxRowsPerTable = maxRows
        };
        var model = DiagnosticReportBuilder.Build(new DiagnosticReportInput(
            pos[0], trace.Frames, data, ImportHealthPairs(trace.Health), trace.Project?.Markers, trace.Project?.Annotations, settings), options, ct);

        if (kind == "html") HtmlReportWriter.Write(pos[1], model);
        else PdfReportWriter.Write(pos[1], model);
        await o.WriteLineAsync($"report {kind}: {model.Sections.Count} sections for {trace.Frames.Count} frames written to {Path.GetFileName(pos[1])}.");
        return 0;
    }
}
