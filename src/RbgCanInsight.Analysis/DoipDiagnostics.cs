using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis;

/// <summary>UDS over Ethernet (DoIP, ISO 13400) in the diagnostics view: pairs the complete UDS messages of a DoIP
/// capture into the same transactions and conversations as ISO-TP over CAN, and labels their source.</summary>
public sealed record DoipDiagnosticsResult(
    IReadOnlyList<DiagnosticTransaction> Transactions,
    IReadOnlyList<DiagnosticConversation> Conversations,
    string SourceLabel)
{
    public static DoipDiagnosticsResult Empty { get; } = new([], [], DoipDiagnostics.SourceLabel);
}

public static class DoipDiagnostics
{
    /// <summary>Transport label shown wherever a diagnostic row comes from a DoIP capture.</summary>
    public const string SourceLabel = "Ethernet / DoIP";

    public static DoipDiagnosticsResult Analyze(
        IReadOnlyList<IsoTpMessage> messages,
        IReadOnlyList<DidCatalog>? catalogs = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Count == 0) return DoipDiagnosticsResult.Empty;
        var transactions = UdsTransactionAnalyzer.AnalyzeMessages(messages, catalogs, cancellationToken);
        var conversations = DiagnosticConversationBuilder.Build([], transactions, null, cancellationToken, null, catalogs)
            .Select(c => (c with
            {
                Ecu = LabelEcu(c.Ecu),
                // The adapter stores pcap packet numbers in FrameIndices; those are not CAN frame indices. Move
                // them to PcapPackets so nothing treats them as a position in the CAN frame list.
                FrameIndices = [],
                Transaction = c.Transaction is { } t ? t with { FrameIndices = [] } : null
            }) with { PcapPackets = c.FrameIndices })
            .ToArray();
        transactions = transactions.Select(t => t with { FrameIndices = [] }).ToArray();
        return new DoipDiagnosticsResult(transactions, conversations, SourceLabel);
    }

    /// <summary>Analyzes the messages and keeps only the conversations inside an optional (windowed load) time window.
    /// Used again whenever the catalogs change, so the DoIP rows follow the same window and the new catalog text.</summary>
    public static DoipDiagnosticsResult Analyze(
        IReadOnlyList<IsoTpMessage> messages, IReadOnlyList<DidCatalog>? catalogs, (long From, long To)? window,
        CancellationToken cancellationToken = default)
    {
        var result = Analyze(messages, catalogs, cancellationToken);
        return window is { } w ? FilterToWindow(result, w.From, w.To) : result;
    }

    public static bool IsDoipCandidate(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".pcap", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".pcapng", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Keeps the DoIP conversations whose timestamp lies inside a windowed (partial) load, so a window
    /// covers CAN and DoIP data alike. A null window keeps everything.</summary>
    public static DoipDiagnosticsResult FilterToWindow(DoipDiagnosticsResult result, long fromNanoseconds, long toNanoseconds)
    {
        ArgumentNullException.ThrowIfNull(result);
        bool In(long t) => t >= fromNanoseconds && t <= toNanoseconds;
        var conversations = result.Conversations.Where(c => In(c.TimestampNanoseconds)).ToArray();
        var transactions = result.Transactions.Where(t => In(t.StartTimestampNanoseconds)).ToArray();
        return result with { Conversations = conversations, Transactions = transactions };
    }

    /// <summary>Appends the DoIP conversations to the CAN ones, ordered by time and renumbered.</summary>
    public static IReadOnlyList<DiagnosticConversation> Merge(
        IReadOnlyList<DiagnosticConversation> can, DoipDiagnosticsResult doip)
    {
        if (doip.Conversations.Count == 0) return can;
        return can.Concat(doip.Conversations)
            .OrderBy(c => c.TimestampNanoseconds)
            .Select((c, i) => c with { Sequence = i + 1 })
            .ToArray();
    }

    /// <summary>What a catalog-change refresh has to do, decided from the CAN frame count and the DoIP message count.</summary>
    public enum RefreshPlan
    {
        /// <summary>Nothing to analyze: clear all diagnostic views.</summary>
        Clear,
        /// <summary>No CAN frames, but DoIP messages: re-analyze only the DoIP messages.</summary>
        DoipOnly,
        /// <summary>CAN frames present (DoIP, if any, is merged in): full refresh.</summary>
        Full
    }

    public static RefreshPlan PlanRefresh(int canFrameCount, int doipMessageCount) =>
        canFrameCount > 0 ? RefreshPlan.Full
        : doipMessageCount > 0 ? RefreshPlan.DoipOnly
        : RefreshPlan.Clear;

    /// <summary>Re-analyzes the DoIP messages with the current catalogs and window and merges them into the CAN
    /// conversations (which may be empty for a DoIP-only capture).</summary>
    public static (DoipDiagnosticsResult Doip, IReadOnlyList<DiagnosticConversation> Conversations) Refresh(
        IReadOnlyList<DiagnosticConversation> canConversations, IReadOnlyList<IsoTpMessage> messages,
        IReadOnlyList<DidCatalog>? catalogs, (long From, long To)? window, CancellationToken cancellationToken = default)
    {
        var doip = messages.Count > 0 ? Analyze(messages, catalogs, window, cancellationToken) : DoipDiagnosticsResult.Empty;
        return (doip, Merge(canConversations, doip));
    }

    public static string LabelEcu(string ecu) =>
        ecu.Contains(SourceLabel, StringComparison.Ordinal) ? ecu : $"{ecu} · {SourceLabel}";
}
