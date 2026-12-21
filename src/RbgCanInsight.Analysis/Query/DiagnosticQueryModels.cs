using RbgCanInsight.DiagData;

namespace RbgCanInsight.Analysis.Query;

/// <summary>One problem found while parsing a diagnostic query. <see cref="Position"/> is the 0-based character offset
/// and <see cref="Length"/> the span in the query text; <see cref="Suggestions"/> lists replacements worth offering.</summary>
public sealed record DiagnosticQueryError(int Position, int Length, string Message, IReadOnlyList<string> Suggestions);

/// <summary>Result of <see cref="DiagnosticQuery.Parse"/>. <see cref="Query"/> is null when there are errors.</summary>
public sealed record DiagnosticQueryParseResult(DiagnosticQuery? Query, IReadOnlyList<DiagnosticQueryError> Errors)
{
    public bool IsValid => Query is not null && Errors.Count == 0;

    /// <summary>One-line feedback for the search box.</summary>
    public string FeedbackText => Errors.Count == 0
        ? ""
        : $"Position {Errors[0].Position + 1}: {Errors[0].Message}" +
          (Errors[0].Suggestions.Count > 0 ? " Try: " + string.Join(", ", Errors[0].Suggestions) : "");
}

/// <summary>What the query terms may refer to by name. Catalogs (CDD/ODX) contribute DID, DTC and routine names, so
/// <c>did=EngineSpeed</c> works for a loaded specification.</summary>
public sealed record DiagnosticQueryOptions
{
    /// <summary>Time origin for <c>t:</c> terms (normally the first frame of the trace); 0 means absolute times.</summary>
    public long OriginNanoseconds { get; init; }
    public IReadOnlyList<DidCatalog> Catalogs { get; init; } = [];
}
