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
            .Select(c => c with { Ecu = LabelEcu(c.Ecu) })
            .ToArray();
        return new DoipDiagnosticsResult(transactions, conversations, SourceLabel);
    }

    public static bool IsDoipCandidate(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".pcap", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".pcapng", StringComparison.OrdinalIgnoreCase);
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

    public static string LabelEcu(string ecu) =>
        ecu.Contains(SourceLabel, StringComparison.Ordinal) ? ecu : $"{ecu} · {SourceLabel}";
}
