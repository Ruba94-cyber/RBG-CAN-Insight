using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis.Events;

/// <summary>Shared input and mapping helpers of the UDS detectors (conformance, transfer, security, ECU state).</summary>
internal static class UdsEventInputs
{
    /// <summary>The UDS transactions behind the conversations of the context; when the caller supplied no
    /// conversations the shared <see cref="DiagnosticPrescan"/> service or, failing that, an own pass over the frames
    /// (with the catalogs of the service bag) supplies them (deterministic, pure).</summary>
    public static IReadOnlyList<DiagnosticTransaction> Transactions(VehicleEventContext context,
        CancellationToken cancellationToken)
    {
        var fromConversations = context.Conversations
            .Select(c => c.Transaction).Where(t => t is not null).Select(t => t!)
            .DistinctBy(t => t.Sequence).OrderBy(t => t.StartTimestampNanoseconds).ThenBy(t => t.Sequence).ToArray();
        if (fromConversations.Length > 0 || context.Conversations.Count > 0) return fromConversations;
        if (context.Frames.Count == 0) return [];
        // The shared prescan (when it was built for this very frame list) owns the one UDS pass of the whole run.
        var prescan = context.Services.Get<DiagnosticPrescan>();
        if (prescan is not null && ReferenceEquals(prescan.Frames, context.Frames))
            return prescan.UdsTransactions(cancellationToken);
        // Own pass: the loaded catalogs matter (variant and declared-service resolution), so pass them on.
        var catalogs = context.Services.Get<SpecConformanceCatalogs>()?.Catalogs ?? prescan?.Catalogs;
        return UdsTransactionAnalyzer.Analyze(context.Frames, catalogs, null, cancellationToken);
    }

    public static VehicleEventSeverity Map(DiagnosticTimingSeverity severity) => severity switch
    {
        DiagnosticTimingSeverity.Error => VehicleEventSeverity.Error,
        DiagnosticTimingSeverity.Warning => VehicleEventSeverity.Warning,
        _ => VehicleEventSeverity.Info
    };

    public static IReadOnlyList<int> Evidence(IReadOnlyList<int> indices, int frameCount, int max = 16) =>
        indices.Where(i => i >= 0 && i < frameCount).Distinct().Take(max).ToArray();
}
