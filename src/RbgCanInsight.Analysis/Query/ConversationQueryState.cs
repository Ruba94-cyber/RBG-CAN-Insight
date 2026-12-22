using RbgCanInsight.Analysis.Projects;

namespace RbgCanInsight.Analysis.Query;

/// <summary>Result of applying the query box to conversation rows: <see cref="Rows"/> is null when the text is not a
/// diagnostic query (the host then uses its plain text filter), otherwise the matching rows.</summary>
public sealed record ConversationQueryOutcome(IReadOnlyList<DiagnosticConversationRow>? Rows, string Feedback, bool IsActive, bool IsValid);

/// <summary>Pure helpers behind the query box of the conversation view: evaluation with one-line feedback, and saving or
/// loading named queries on the project.</summary>
public static class ConversationQueryState
{
    public static ConversationQueryOutcome Evaluate(string? text, IReadOnlyList<DiagnosticConversationRow> rows, DiagnosticQueryOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (!DiagnosticQuery.LooksDiagnostic(text)) return new(null, "", false, true);
        var parsed = DiagnosticQuery.Parse(text, options);
        if (!parsed.IsValid) return new(rows, parsed.FeedbackText, true, false);
        var matched = parsed.Query!.Filter(rows);
        return new(matched, $"{matched.Count:N0} of {rows.Count:N0} conversation(s) match.", true, true);
    }

    /// <summary>Default name of a saved query: the text itself, shortened.</summary>
    public static string DefaultName(string text)
    {
        var t = string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return t.Length <= 40 ? t : t[..40].TrimEnd();
    }

    public static (bool Saved, string Message) Save(AnalysisProject project, string text, DiagnosticQueryOptions? options = null)
    {
        if (!DiagnosticQuery.LooksDiagnostic(text)) return (false, "Enter a diagnostic query first, for example svc=22 nrc=31.");
        try
        {
            var saved = SavedQueries.Save(project, DefaultName(text), text, options);
            return (true, $"Saved query \"{saved.Name}\".");
        }
        catch (ArgumentException ex)
        {
            return (false, ex.Message);
        }
    }
}
