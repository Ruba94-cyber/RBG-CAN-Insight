using RbgCanInsight.Analysis;

namespace RbgCanInsight.App.ViewModels;

/// <summary>Thin WPF-facing wrapper over the pure <see cref="DiagnosticConversationRow"/>; all text and
/// all filtering/sorting logic live in <c>DiagnosticConversationRows</c> (unit-tested).</summary>
public sealed class DiagnosticConversationRowViewModel
{
    public DiagnosticConversationRowViewModel(DiagnosticConversationRow row) => Row = row;

    public DiagnosticConversationRow Row { get; }
    public int Sequence => Row.Sequence;
    public string TimeText => Row.TimeText;
    public string ProtocolText => Row.ProtocolText;
    public string Ecu => Row.Ecu;
    public string Service => Row.Service;
    public string Subject => Row.Subject;
    public string RequestText => Row.RequestText;
    public string ResponseText => Row.ResponseText;
    public string NrcText => Row.NrcText;
    public string TimingText => Row.TimingText;
    public string OutcomeText => Row.OutcomeText;
    public string BadgeText => Row.BadgeText;
    public string ReasonText => Row.ReasonText;
    public string SourceText => Row.SourceText;
    public string CatalogText => Row.CatalogText;
    public int FirstFrameIndex => Row.FirstFrameIndex;
    public bool IsProblem => Row.IsProblem;

    /// <summary>Certainty with its reason, for the cell tooltip.</summary>
    public string CertaintyTooltip => $"{Row.BadgeText}: {Row.ReasonText}";

    /// <summary>Plain-language request -> response summary shown in the fixed-height detail strip.</summary>
    public string DetailText
    {
        get
        {
            var parts = new List<string>();
            // The explanation comes first: the strip is short and this is what a technician reads.
            var meaning = DiagnosticConversationRows.NrcMeaning(Row.Conversation);
            if (meaning.Length > 0) parts.Add("Meaning: " + meaning);
            var pending = DiagnosticConversationRows.PendingText(Row.Conversation);
            if (pending.Length > 0) parts.Add(pending);
            if (!string.IsNullOrWhiteSpace(Row.RequestText)) parts.Add("Request: " + Row.RequestText);
            parts.Add("Response: " + (string.IsNullOrWhiteSpace(Row.ResponseText) ? "none" : Row.ResponseText));
            if (Row.NrcText.Length > 0) parts.Add("Negative response code: " + Row.NrcText);
            if (Row.TimingText != "\u2014") parts.Add("Response time: " + Row.TimingText);
            var catalog = DiagnosticConversationRows.CatalogLine(Row);
            if (catalog.Length > 0) parts.Add("Catalog: " + catalog);
            parts.Add("Source: " + Row.SourceText);
            return string.Join("  \u00B7  ", parts);
        }
    }
}
