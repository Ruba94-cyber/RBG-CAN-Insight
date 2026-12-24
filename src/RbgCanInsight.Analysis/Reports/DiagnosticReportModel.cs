using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.DiagData;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis.Reports;

/// <summary>A plain table of final text cells. <see cref="TotalRows"/> is the number of rows before the row limit.</summary>
public sealed record ReportTableModel(string Caption, IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> Rows, int TotalRows)
{
    public bool IsTruncated => TotalRows > Rows.Count;
}

/// <summary>A titled section: explanatory paragraphs followed by tables. <see cref="Id"/> is a stable anchor.</summary>
public sealed record ReportSection(string Id, string Title, IReadOnlyList<string> Paragraphs, IReadOnlyList<ReportTableModel> Tables);

/// <summary>Format-independent diagnostic report: every writer (HTML, PDF) renders exactly this model.</summary>
public sealed record DiagnosticReportModel(string Title, string GeneratedText, bool Redacted, IReadOnlyList<ReportSection> Sections)
{
    public ReportWords Words { get; init; } = ReportWords.English;
}

public sealed record DiagnosticReportOptions
{
    public string Title { get; init; } = "RBG CAN Insight diagnostic report";
    /// <summary>Text shown as the generation time. Empty means "not stamped": the output is then fully reproducible.</summary>
    public string GeneratedText { get; init; } = "";
    public bool Redact { get; init; }
    public int VinVisibleCharacters { get; init; } = 4;
    public int MaxRowsPerTable { get; init; } = 200;
    /// <summary>Only what a colleague needs about the trouble codes: identity, DTC history, the signals around each
    /// first report and the diagnostic exchanges about DTCs.</summary>
    public bool DtcOnly { get; init; }
    public IRedactor? Redactor { get; init; }

    internal IRedactor EffectiveRedactor => Redactor ?? (Redact ? new DefaultRedactor(VinVisibleCharacters) : NullRedactor.Instance);
    internal int RowLimit => Math.Max(1, MaxRowsPerTable);
}

/// <summary>The analyses a report is written from. Compute them once with <see cref="DiagnosticReportData.Compute"/>.</summary>
public sealed record DiagnosticReportData(
    IReadOnlyList<DiagnosticConversation> Conversations,
    DiagnosticInsightReport Insight,
    IReadOnlyList<ConformanceRow> SpecFindings,
    IReadOnlyList<DidCatalog> Catalogs)
{
    public static DiagnosticReportData Empty { get; } = new([], DiagnosticInsightReport.Empty, [], []);

    public static DiagnosticReportData Compute(
        IReadOnlyList<CanFrame> frames, IReadOnlyList<DidCatalog>? catalogs = null, VehicleEventServices? services = null,
        CancellationToken cancellationToken = default, DiagnosticPrescan? prescan = null)
    {
        ArgumentNullException.ThrowIfNull(frames);
        catalogs ??= [];
        if (frames.Count == 0) return Empty with { Catalogs = catalogs };
        // One shared prescan: UDS pairing, OBD decoding, conversations and identities each run once.
        prescan = prescan is not null && prescan.IsFor(frames, catalogs) ? prescan : new DiagnosticPrescan(frames, catalogs);
        var transactions = prescan.UdsTransactions(cancellationToken);
        var conversations = prescan.Conversations(cancellationToken);
        var insight = DiagnosticInsightBuilder.Build(frames, conversations, transactions, services, cancellationToken,
            prescan.ObdTransactions(cancellationToken), prescan.Identities(cancellationToken), catalogs, prescan.SourceAt);
        var spec = DiagnosticInsightBuilder.SpecRows(transactions, catalogs, cancellationToken, insight.Catalog);
        return new DiagnosticReportData(conversations, insight, spec, catalogs);
    }
}

/// <summary>What one report is about. <see cref="ImportHealth"/> is a list of label/value lines the caller derived from
/// the importer (this assembly does not know the importers).</summary>
public sealed record DiagnosticReportInput(
    string TraceName,
    IReadOnlyList<CanFrame> Frames,
    DiagnosticReportData Data,
    IReadOnlyList<KeyValuePair<string, string>>? ImportHealth = null,
    IReadOnlyList<ProjectMarker>? Markers = null,
    IReadOnlyList<ProjectAnnotation>? Annotations = null,
    IReadOnlyList<KeyValuePair<string, string>>? Settings = null)
{
    /// <summary>Decoded signals of the recording, for "what changed around the first report" of a DTC report.</summary>
    public IReadOnlyList<SignalTimeline> Signals { get; init; } = [];
    /// <summary>Logger of a frame in a recording merged from several; null when there is one source.</summary>
    public Func<int, int>? SourceAt { get; init; }
}
