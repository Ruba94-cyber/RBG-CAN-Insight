using System.Globalization;
using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis;

/// <summary>One display row of the "Conversations" list. All text is final, English, and free of raw
/// session keys; the WPF row view model only forwards these values.</summary>
public sealed record DiagnosticConversationRow(
    DiagnosticConversation Conversation,
    string TimeText,
    string ProtocolText,
    string Ecu,
    string Service,
    string Subject,
    string RequestText,
    string ResponseText,
    string NrcText,
    string TimingText,
    string OutcomeText,
    string BadgeText,
    string ReasonText,
    string SourceText,
    int FirstFrameIndex)
{
    /// <summary>Catalog-sourced interpretation with source tags (see <see cref="CatalogConversationAnnotator"/>).</summary>
    public string CatalogText => Conversation.CatalogText;
    /// <summary>"Possible ECU job: ..." text, empty when no loaded ODX job matches.</summary>
    public string JobsText => DiagnosticConversationRows.JobsText(Conversation);
    public int Sequence => Conversation.Sequence;
    public long TimestampNanoseconds => Conversation.TimestampNanoseconds;
    public RecognitionProtocol Protocol => Conversation.Protocol;
    public ConversationOutcomeKind OutcomeKind => Conversation.OutcomeKind;
    public RecognitionConfidence Confidence => Conversation.Recognition.Confidence;
    public bool IsProblem => DiagnosticConversationRows.IsProblem(Conversation.OutcomeKind);
}

/// <summary>Quick presets of the Conversations filter box.</summary>
public enum ConversationPreset { All, Problems, Dtc, DidReads }

public enum ConversationSortColumn { Time, Protocol, Ecu, Service, Subject, Outcome, Certainty, Timing, Source }

/// <summary>Filter and sort request for the Conversations list. Every property narrows the result;
/// <c>null</c> / empty means "do not narrow".</summary>
public sealed record ConversationQuery(
    ConversationPreset Preset = ConversationPreset.All,
    RecognitionProtocol? Protocol = null,
    ConversationOutcomeKind? Outcome = null,
    RecognitionConfidence? MinimumConfidence = null,
    string? SearchText = null,
    ConversationSortColumn SortColumn = ConversationSortColumn.Time,
    bool SortDescending = false);

public static class DiagnosticConversationRows
{
    public static readonly IReadOnlyList<string> PresetChoices = ["All", "Problems", "DTC", "DID reads"];

    public static ConversationPreset PresetAt(int index) =>
        index >= 0 && index < PresetChoices.Count ? (ConversationPreset)index : ConversationPreset.All;

    public static bool IsProblem(ConversationOutcomeKind kind) =>
        kind is ConversationOutcomeKind.Negative or ConversationOutcomeKind.NoResponse or ConversationOutcomeKind.Malformed;

    public static string ProtocolName(RecognitionProtocol protocol) => protocol switch
    {
        RecognitionProtocol.Uds => "UDS",
        RecognitionProtocol.Obd => "OBD-II",
        RecognitionProtocol.J1939Dm => "J1939 DM",
        RecognitionProtocol.Kwp => "KWP2000",
        _ => protocol.ToString()
    };

    public static string BadgeText(RecognitionConfidence confidence) => confidence switch
    {
        RecognitionConfidence.Confirmed => "\u2713 Confirmed",
        RecognitionConfidence.Probable => "\u25D0 Probable",
        _ => "? Hypothetical"
    };

    public static string JobsText(DiagnosticConversation c) => c.PossibleJobs.Count == 0
        ? string.Empty
        : "possible ECU job: " + string.Join(", ", c.PossibleJobs) + " (observed evidence only) [source: ODX]";

    /// <summary>The "Catalog:" line of the detail strip: catalog-sourced names/values and possible jobs.</summary>
    public static string CatalogLine(DiagnosticConversationRow row)
    {
        var parts = new List<string>();
        if (row.CatalogText.Length > 0) parts.Add(row.CatalogText);
        if (row.JobsText.Length > 0) parts.Add(row.JobsText);
        return string.Join(" \u00B7 ", parts);
    }

    public static string NrcText(DiagnosticConversation c)
    {
        if (c.NegativeResponseCode is not { } code) return string.Empty;
        var name = string.IsNullOrWhiteSpace(c.NegativeResponseName) ? "unknown" : c.NegativeResponseName;
        return $"0x{code:X2} {name}";
    }

    /// <summary>What a UDS negative response code means, in plain words (ISO 14229-1). Empty for a positive answer,
    /// another protocol (KWP2000 and OBD use other tables) or a manufacturer or reserved code.</summary>
    public static string NrcMeaning(DiagnosticConversation c) =>
        c.Protocol != RecognitionProtocol.Uds || c.NegativeResponseCode is not { } code ? string.Empty : code switch
        {
            0x10 => "the ECU rejected the request without giving a reason",
            0x11 => "this ECU does not support the service",
            0x12 => "this ECU does not support the requested sub-function",
            0x13 => "the request has the wrong length or format",
            0x14 => "the answer would be too long to send",
            0x21 => "the ECU was busy; the request can be repeated",
            0x22 => "a condition for this request is not met (for example speed, voltage or engine state)",
            0x24 => "the request came in the wrong order; an earlier step is missing",
            0x25 => "a component behind the ECU did not answer",
            0x26 => "a fault prevents the ECU from doing the requested action",
            0x31 => "the ECU does not support the requested identifier or value",
            0x33 => "security access is needed first and was not unlocked",
            0x34 => "authentication is needed first",
            0x35 => "the security key sent by the tester was wrong",
            0x36 => "too many wrong security keys were sent",
            0x37 => "the waiting time after wrong security keys had not passed",
            0x70 => "the ECU did not accept the download or upload",
            0x71 => "the data transfer was stopped",
            0x72 => "erasing or writing the memory failed",
            0x73 => "a data block arrived with the wrong sequence number",
            0x78 => "the ECU asked for more time and no final answer was recorded",
            0x7E => "the sub-function is not allowed in the active diagnostic session",
            0x7F => "the service is not allowed in the active diagnostic session",
            0x83 => "the request is not allowed while the engine is running",
            0x84 => "the request needs the engine to be running",
            0x88 => "the vehicle speed is too high for this request",
            0x92 => "the supply voltage is too high for this request",
            0x93 => "the supply voltage is too low for this request",
            >= 0x81 and <= 0x94 => "a condition for this request is not met; the code name says which",
            _ => string.Empty
        };

    /// <summary>"ECU asked to wait N time(s)…" for a UDS exchange with NRC 0x78 replies; empty otherwise.</summary>
    public static string PendingText(DiagnosticConversation c)
    {
        if (c.Protocol != RecognitionProtocol.Uds || c.Transaction is not { } t) return string.Empty;
        var waits = t.Responses.Count(r => r.Payload is [0x7F, _, 0x78, ..]);
        if (waits == 0) return string.Empty;
        return t.Responses[^1].Payload is [0x7F, _, 0x78, ..] || t.ResponseTimeMilliseconds is not { } total
            ? string.Create(CultureInfo.InvariantCulture, $"ECU asked to wait {waits} time(s) (response pending); no final answer was recorded")
            : string.Create(CultureInfo.InvariantCulture, $"ECU asked to wait {waits} time(s) (response pending); final answer after {total:F0} ms");
    }

    /// <summary>Builds display rows. <paramref name="sourceNameAt"/> maps a frame index to the name of
    /// its source; a raw log-session key coming back from it is replaced by the session display name.</summary>
    public static IReadOnlyList<DiagnosticConversationRow> Build(
        IReadOnlyList<DiagnosticConversation> conversations, Func<int, string?>? sourceNameAt = null)
    {
        ArgumentNullException.ThrowIfNull(conversations);
        var rows = new DiagnosticConversationRow[conversations.Count];
        for (var i = 0; i < rows.Length; i++)
            rows[i] = BuildRow(conversations[i], sourceNameAt);
        return rows;
    }

    public static DiagnosticConversationRow BuildRow(DiagnosticConversation c, Func<int, string?>? sourceNameAt)
    {
        var first = c.FrameIndices.Count > 0 ? c.FrameIndices[0] : -1;
        var transaction = c.Transaction;
        var request = transaction is not null && !string.IsNullOrWhiteSpace(transaction.Decoded.RequestSummary)
            ? transaction.Decoded.RequestSummary
            : c.Service;
        var response = transaction is not null && !string.IsNullOrWhiteSpace(transaction.Decoded.ResponseSummary)
            ? transaction.Decoded.ResponseSummary
            : c.OutcomeKind is ConversationOutcomeKind.NoResponse or ConversationOutcomeKind.SuppressedResponse
                ? string.Empty
                : c.Subject;
        var timing = transaction?.ResponseTimeMilliseconds is { } ms
            ? ms.ToString("F2", CultureInfo.InvariantCulture) + " ms"
            : "\u2014";
        return new DiagnosticConversationRow(
            c,
            (c.TimestampNanoseconds / 1_000_000_000d).ToString("F6", CultureInfo.InvariantCulture),
            ProtocolName(c.Protocol),
            c.Ecu, c.Service, c.Subject, request, response, NrcText(c), timing, c.OutcomeText,
            BadgeText(c.Recognition.Confidence), c.Recognition.Reason,
            c.IsDoip ? DoipSourceText(c) : SourceText(first, sourceNameAt), first);
    }

    private static string DoipSourceText(DiagnosticConversation c) =>
        "Ethernet / DoIP · pcap #" + c.PcapPackets[0].ToString(CultureInfo.InvariantCulture) +
        (c.PcapPackets.Count > 1 ? "–#" + c.PcapPackets[^1].ToString(CultureInfo.InvariantCulture) : string.Empty);

    private static string SourceText(int frameIndex, Func<int, string?>? sourceNameAt)
    {
        if (frameIndex < 0) return "Source unknown";
        var name = sourceNameAt?.Invoke(frameIndex);
        if (string.IsNullOrWhiteSpace(name)) return "Current recording";
        // Never show the opaque session key, even if a caller passes one through.
        return SourceDisplayName.IsSession(name) ? SourceDisplayName.Label(name) : name;
    }

    public static bool Matches(DiagnosticConversationRow row, ConversationQuery query)
    {
        var c = row.Conversation;
        var presetOk = query.Preset switch
        {
            ConversationPreset.Problems => row.IsProblem,
            ConversationPreset.Dtc => c.Service.Contains("ReadDTC", StringComparison.OrdinalIgnoreCase) ||
                                      c.Protocol == RecognitionProtocol.J1939Dm,
            ConversationPreset.DidReads => c.Service.Contains("ReadDataByIdentifier", StringComparison.OrdinalIgnoreCase),
            _ => true
        };
        if (!presetOk) return false;
        if (query.Protocol is { } p && c.Protocol != p) return false;
        if (query.Outcome is { } o && c.OutcomeKind != o) return false;
        // Confirmed (2) > Probable (1) > Hypothetical (0): a minimum keeps that level and better.
        if (query.MinimumConfidence is { } min && c.Recognition.Confidence < min) return false;
        if (!string.IsNullOrWhiteSpace(query.SearchText))
        {
            var needle = query.SearchText.Trim();
            string[] fields =
                [row.ProtocolText, row.Ecu, row.Service, row.Subject, row.RequestText, row.ResponseText,
                 row.OutcomeText, row.NrcText, row.SourceText, row.CatalogText];
            if (!fields.Any(f => f.Contains(needle, StringComparison.OrdinalIgnoreCase))) return false;
        }
        return true;
    }

    /// <summary>Filters, then sorts stably (ties keep chronological order).</summary>
    public static IReadOnlyList<DiagnosticConversationRow> Apply(
        IReadOnlyList<DiagnosticConversationRow> rows, ConversationQuery query)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(query);
        var filtered = rows.Where(r => Matches(r, query));
        IOrderedEnumerable<DiagnosticConversationRow> ordered = query.SortColumn switch
        {
            ConversationSortColumn.Protocol => Order(filtered, r => r.Protocol, query.SortDescending),
            ConversationSortColumn.Ecu => Order(filtered, r => r.Ecu, query.SortDescending, StringComparer.OrdinalIgnoreCase),
            ConversationSortColumn.Service => Order(filtered, r => r.Service, query.SortDescending, StringComparer.OrdinalIgnoreCase),
            ConversationSortColumn.Subject => Order(filtered, r => r.Subject, query.SortDescending, StringComparer.OrdinalIgnoreCase),
            ConversationSortColumn.Outcome => Order(filtered, r => r.OutcomeKind, query.SortDescending),
            ConversationSortColumn.Certainty => Order(filtered, r => r.Confidence, query.SortDescending),
            ConversationSortColumn.Timing => Order(filtered, r => r.Conversation.Transaction?.ResponseTimeMilliseconds ?? -1d,
                query.SortDescending),
            ConversationSortColumn.Source => Order(filtered, r => r.SourceText, query.SortDescending, StringComparer.OrdinalIgnoreCase),
            _ => Order(filtered, r => r.TimestampNanoseconds, query.SortDescending)
        };
        return ordered.ThenBy(r => r.TimestampNanoseconds).ThenBy(r => r.Sequence).ToArray();
    }

    private static IOrderedEnumerable<DiagnosticConversationRow> Order<TKey>(
        IEnumerable<DiagnosticConversationRow> rows, Func<DiagnosticConversationRow, TKey> key, bool descending,
        IComparer<TKey>? comparer = null) =>
        descending ? rows.OrderByDescending(key, comparer) : rows.OrderBy(key, comparer);

    /// <summary>Counts for the empty-state / summary line, e.g. "12 conversations · 3 problems".</summary>
    public static string SummaryText(IReadOnlyList<DiagnosticConversationRow> all, int visible)
    {
        if (all.Count == 0) return "No diagnostic conversations found in the current trace.";
        var problems = all.Count(r => r.IsProblem);
        var core = $"{all.Count:N0} conversations \u00B7 {problems:N0} with problems";
        return visible == all.Count ? core : $"{visible:N0} of {all.Count:N0} shown \u00B7 {core}";
    }
}
