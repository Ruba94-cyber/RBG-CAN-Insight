using RbgCanInsight.Analysis.Events;
using System.Globalization;
using System.Text;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis.Insight;

public enum ConformanceSource
{
    Uds,
    IsoTp,
    Spec
}

/// <summary>One conformance finding of any source (UDS rules CNF-, ISO-TP rules ITP-, specification rules SPC-) in the shape
/// the conformance grid needs. All text is final English. The caveat says what the finding does NOT prove.</summary>
public sealed record ConformanceRow(
    ConformanceSource Source,
    string RuleId,
    string RuleTitle,
    VehicleEventSeverity Severity,
    string Ecu,
    string Subject,
    string Message,
    string Caveat,
    long TimestampNanoseconds,
    int Count,
    IReadOnlyList<int> FrameIndices)
{
    public const int MaxFirstFrames = 8;

    /// <summary>Catalog-sourced reading of the UDS conversation behind the finding ("[source: ...]" tagged).</summary>
    public string CatalogText { get; init; } = "";

    /// <summary>Group header: "CNF-001 - NRC not allowed for this service".</summary>
    public string RuleGroup => RuleTitle.Length == 0 ? RuleId : RuleId + " \u00B7 " + RuleTitle;

    public string SourceText => Source switch
    {
        ConformanceSource.Uds => "UDS",
        ConformanceSource.IsoTp => "ISO-TP",
        _ => "Spec"
    };

    public string SeverityText => Severity.ToString();

    public string TimeText => (TimestampNanoseconds / 1_000_000_000d).ToString("F6", CultureInfo.InvariantCulture);

    public int FirstFrameIndex => FrameIndices.Count > 0 ? FrameIndices[0] : -1;

    /// <summary>1-based numbers of the first frames that justify the finding, as shown in the Trace.</summary>
    public string FirstFramesText => FrameIndices.Count == 0
        ? "none recorded"
        : string.Join(", ", FrameIndices.Take(MaxFirstFrames).Select(i => (i + 1).ToString("N0", CultureInfo.InvariantCulture))) +
          (FrameIndices.Count > MaxFirstFrames ? ", \u2026" : "");

    public string CountText => Count.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>Plain-text detail of the selected finding (what, where, first frames, caveat).</summary>
    public string DetailText
    {
        get
        {
            var sb = new StringBuilder();
            sb.Append(RuleGroup).Append(" \u00B7 ").Append(SeverityText).Append(" \u00B7 ").Append(SourceText).Append('\n');
            sb.Append(Message).Append('\n');
            sb.Append("ECU: ").Append(Ecu.Length == 0 ? "unknown" : Ecu);
            if (Subject.Length > 0) sb.Append(" \u00B7 Subject: ").Append(Subject);
            sb.Append(" \u00B7 Seen ").Append(CountText).Append("x, first at ").Append(TimeText).Append(" s\n");
            sb.Append("First frames: ").Append(FirstFramesText).Append('\n');
            if (CatalogText.Length > 0) sb.Append("Catalog: ").Append(CatalogText).Append('\n');
            sb.Append("Caveat: ").Append(Caveat);
            return sb.ToString();
        }
    }
}

public static class ConformanceRows
{
    public const string UdsCaveat =
        "Judged from the recorded bytes against the structural rules of ISO 14229-1 only. It does not prove that the ECU is faulty.";
    public const string IsoTpCaveat =
        "Judged from the recorded frames and their timestamps against ISO 15765-2. Logger timing jitter can look like a timing violation.";

    public static readonly IReadOnlyList<string> SeverityChoices = ["All severities", "Errors", "Warnings and errors", "Info only"];

    public static VehicleEventSeverity Map(DiagnosticTimingSeverity severity) => severity switch
    {
        DiagnosticTimingSeverity.Error => VehicleEventSeverity.Error,
        DiagnosticTimingSeverity.Warning => VehicleEventSeverity.Warning,
        _ => VehicleEventSeverity.Info
    };

    public static VehicleEventSeverity Map(IsoTpFindingSeverity severity) => severity switch
    {
        IsoTpFindingSeverity.Error => VehicleEventSeverity.Error,
        IsoTpFindingSeverity.Warning => VehicleEventSeverity.Warning,
        _ => VehicleEventSeverity.Info
    };

    /// <summary>Adds the catalog reading of the frames behind each finding (no change without a loaded catalog).</summary>
    public static IReadOnlyList<ConformanceRow> WithCatalog(IReadOnlyList<ConformanceRow> rows, InsightCatalogContext? catalog) =>
        catalog is null or { IsEmpty: true } ? rows
            : rows.Select(r => r with { CatalogText = catalog.ForFrames(r.FrameIndices) }).ToArray();

    public static IReadOnlyList<ConformanceRow> FromUds(IEnumerable<UdsConformanceFinding> findings) =>
        findings.Select(f => new ConformanceRow(ConformanceSource.Uds, f.RuleId, f.Rule.Title, Map(f.Severity), f.Ecu,
            $"SID 0x{f.ServiceId:X2}", f.Message, UdsCaveat, f.TimestampNanoseconds, 1, f.FrameIndices)).ToArray();

    public static IReadOnlyList<ConformanceRow> FromIsoTp(IEnumerable<IsoTpFinding> findings) =>
        findings.Select(f => new ConformanceRow(ConformanceSource.IsoTp, f.RuleId, IsoTpRuleTitle(f.RuleId), Map(f.Severity), "",
            $"ID 0x{f.Identifier:X}{(f.IsExtended ? "x" : "")} ch {f.Channel}", f.Message, IsoTpCaveat, f.TimestampNanoseconds, 1,
            f.FrameIndices)).ToArray();

    public static IReadOnlyList<ConformanceRow> FromSpec(SpecConformanceReport? report) =>
        report is null ? [] : report.Findings.Select(f => new ConformanceRow(ConformanceSource.Spec, f.RuleId, f.Rule.Title,
            Map(f.Severity), f.Ecu, f.Identifier, f.Message, f.Caveat, f.TimestampNanoseconds, Math.Max(1, f.Count),
            f.FrameIndices)).ToArray();

    /// <summary>Titles of the ISO-TP rule ids (the transport analyser reports ids and messages only).</summary>
    public static string IsoTpRuleTitle(string ruleId) => ruleId switch
    {
        IsoTpRules.SequenceNumber => "Consecutive frame sequence number",
        IsoTpRules.ConsecutiveFrameWithoutFlowControl => "Consecutive frame without flow control",
        IsoTpRules.BlockSizeExceeded => "Block size exceeded",
        IsoTpRules.StMinViolation => "Separation time (STmin) violated",
        IsoTpRules.NBsTimeout => "N_Bs timeout",
        IsoTpRules.NCrTimeout => "N_Cr timeout",
        IsoTpRules.FlowControlWait => "Flow control WAIT",
        IsoTpRules.TooManyWaitFrames => "Too many WAIT frames",
        IsoTpRules.FlowControlOverflow => "Flow control overflow",
        IsoTpRules.FrameAfterOverflow => "Frame after overflow",
        IsoTpRules.InvalidFlowStatus => "Invalid flow status",
        IsoTpRules.ReservedStMin => "Reserved STmin value",
        IsoTpRules.UnexpectedFlowControl => "Unexpected flow control",
        IsoTpRules.OrphanConsecutiveFrame => "Consecutive frame without first frame",
        IsoTpRules.TransferInterrupted => "Transfer interrupted",
        IsoTpRules.InconsistentPadding => "Inconsistent padding",
        IsoTpRules.PaddingByteChanges => "Padding byte changes",
        IsoTpRules.SingleFrameEncoding => "Single frame encoding",
        IsoTpRules.FirstFrameLengthEncoding => "First frame length encoding",
        IsoTpRules.MalformedFrame => "Malformed frame",
        IsoTpRules.ShortConsecutiveFrame => "Short consecutive frame",
        IsoTpRules.TruncatedTransfer => "Truncated transfer",
        IsoTpRules.MalformedFlowControl => "Malformed flow control",
        IsoTpRules.TruncatedSingleFrame => "Truncated single frame",
        _ => ""
    };

    /// <summary>Applies the severity choice (index into <see cref="SeverityChoices"/>), an optional source and a free-text
    /// filter, then orders by rule, time and first frame so rows of one rule are adjacent.</summary>
    public static IReadOnlyList<ConformanceRow> Apply(
        IEnumerable<ConformanceRow> rows, int severityIndex, ConformanceSource? source = null, string? search = null)
    {
        var query = rows.Where(r => severityIndex switch
        {
            1 => r.Severity == VehicleEventSeverity.Error,
            2 => r.Severity >= VehicleEventSeverity.Warning,
            3 => r.Severity == VehicleEventSeverity.Info,
            _ => true
        });
        if (source is { } s) query = query.Where(r => r.Source == s);
        var terms = (search ?? "").Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length > 0)
            query = query.Where(r => terms.All(t =>
                r.RuleId.Contains(t, StringComparison.OrdinalIgnoreCase) || r.RuleTitle.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                r.Ecu.Contains(t, StringComparison.OrdinalIgnoreCase) || r.Subject.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                r.Message.Contains(t, StringComparison.OrdinalIgnoreCase) || r.CatalogText.Contains(t, StringComparison.OrdinalIgnoreCase)));
        return query.OrderBy(r => r.RuleId, StringComparer.Ordinal).ThenBy(r => r.TimestampNanoseconds)
            .ThenBy(r => r.FirstFrameIndex).ToArray();
    }

    public static string SummaryText(IReadOnlyList<ConformanceRow> all, int shown)
    {
        if (all.Count == 0) return "No conformance findings.";
        var rules = all.Select(r => r.RuleId).Distinct(StringComparer.Ordinal).Count();
        var errors = all.Count(r => r.Severity == VehicleEventSeverity.Error);
        var warnings = all.Count(r => r.Severity == VehicleEventSeverity.Warning);
        return string.Create(CultureInfo.InvariantCulture,
            $"{shown:N0} of {all.Count:N0} conformance finding(s) shown \u00B7 {rules:N0} rule(s) \u00B7 {errors:N0} error(s) \u00B7 {warnings:N0} warning(s)");
    }

    /// <summary>One CSV row per finding; the header is written even when there are none. Formula-looking cells are neutralised.</summary>
    public static string ToCsv(IEnumerable<ConformanceRow> rows)
    {
        var sb = new StringBuilder("rule,source,severity,ecu,subject,count,time_s,message,frames,caveat\n");
        foreach (var r in rows)
            sb.Append(string.Join(',', SpecConformanceReport.Csv(r.RuleId), r.SourceText, r.SeverityText, SpecConformanceReport.Csv(r.Ecu),
                SpecConformanceReport.Csv(r.Subject), r.Count.ToString(CultureInfo.InvariantCulture), r.TimeText,
                SpecConformanceReport.Csv(r.Message), SpecConformanceReport.Csv(string.Join(' ', r.FrameIndices.Select(i => i + 1))),
                SpecConformanceReport.Csv(r.Caveat))).Append('\n');
        return sb.ToString();
    }

    /// <summary>Catalog selector entries: all loaded catalogs first, then each loaded catalog by its name.</summary>
    public static IReadOnlyList<string> CatalogChoices(IReadOnlyList<DidCatalog> catalogs)
    {
        var choices = new List<string> { catalogs.Count == 0 ? "No catalog loaded" : "All loaded catalogs" };
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in catalogs)
        {
            var label = string.IsNullOrWhiteSpace(c.Name) ? System.IO.Path.GetFileName(c.SourcePath) : c.Name;
            if (string.IsNullOrWhiteSpace(label)) label = "Catalog";
            var unique = label;
            for (var n = 2; !used.Add(unique); n++) unique = $"{label} ({n})";
            choices.Add(unique);
        }
        return choices;
    }

    /// <summary>The catalogs a catalog-selector index stands for (0 = all, i = the i-th loaded catalog).</summary>
    public static IReadOnlyList<DidCatalog> CatalogsFor(IReadOnlyList<DidCatalog> catalogs, int choiceIndex) =>
        choiceIndex <= 0 || choiceIndex > catalogs.Count ? catalogs : [catalogs[choiceIndex - 1]];
}
