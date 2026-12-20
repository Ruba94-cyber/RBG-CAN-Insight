using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Correlation;

/// <summary>Pure formatting of the Trace "UDS" cell: a short certainty glyph and a tooltip that
/// carries the full description, the certainty label and the one-line reason.</summary>
public static class TraceRecognitionCell
{
    public const string ConfirmedBadge = "\u2713 Confirmed";
    public const string ProbableBadge = "\u25D0 Probable";
    public const string HypotheticalBadge = "? Hypothetical";

    public static string BadgeText(RecognitionConfidence confidence) => confidence switch
    {
        RecognitionConfidence.Confirmed => ConfirmedBadge,
        RecognitionConfidence.Probable => ProbableBadge,
        _ => HypotheticalBadge
    };

    /// <summary>Only the glyph, for the narrow grid cell.</summary>
    public static string Glyph(RecognitionConfidence confidence) => BadgeText(confidence)[..1];

    /// <summary>Cell and tooltip text for a frame. A ghost row, or a frame that is not diagnostic,
    /// has no badge and no reason: the cell shows the plain description (empty for a ghost).</summary>
    public static (string Badge, string Reason, string CellText, string Tooltip) Build(
        string? description, DiagnosticRecognition? recognition, bool isGhost)
    {
        description ??= string.Empty;
        if (isGhost || recognition is null || description.Length == 0)
        {
            return (string.Empty, string.Empty, isGhost ? string.Empty : description,
                isGhost ? string.Empty : description);
        }

        var badge = BadgeText(recognition.Confidence);
        return (badge, recognition.Reason, $"{Glyph(recognition.Confidence)} {description}",
            $"{description}\n{badge}: {recognition.Reason}");
    }
}
