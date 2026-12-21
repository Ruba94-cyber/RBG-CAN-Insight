using System.Globalization;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis;

/// <summary>Parses and formats the user-configured list of PGNs that carry UDS over J1939 (no value is built in).</summary>
public static class J1939UdsPgnList
{
    /// <summary>Accepts hexadecimal PGNs separated by commas, semicolons, spaces or new lines; "0x" and "h" prefixes
    /// are tolerated. Invalid or out-of-range items are reported and skipped; duplicates collapse.</summary>
    public static (IReadOnlyList<uint> Pgns, IReadOnlyList<string> Errors) Parse(string? text)
    {
        var pgns = new SortedSet<uint>();
        var errors = new List<string>();
        foreach (var raw in (text ?? "").Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var item = raw.Trim();
            if (item.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) item = item[2..];
            if (uint.TryParse(item, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var pgn) && pgn <= 0x3FFFF)
                pgns.Add(J1939Catalog.Normalize(pgn));
            else
                errors.Add($"\"{raw}\" is not a PGN (hexadecimal, at most 3FFFF).");
        }
        return (pgns.ToArray(), errors);
    }

    public static string Format(IEnumerable<uint> pgns) =>
        string.Join(", ", pgns.Distinct().OrderBy(p => p).Select(p => "0x" + p.ToString("X5", CultureInfo.InvariantCulture)));
}

/// <summary>UDS conversations carried by J1939 transport-protocol sessions on the PGNs the user confirmed. The frame
/// indices of the conversations are real positions in the CAN frame list (the transport frames), unlike DoIP.</summary>
public static class J1939UdsDiagnostics
{
    public const string SourceLabel = "J1939 / UDS";

    public static IReadOnlyList<DiagnosticConversation> Analyze(
        IReadOnlyList<CanFrame> frames, IReadOnlyCollection<uint> udsPgns, IReadOnlyList<DidCatalog>? catalogs = null,
        Func<int, int>? sourceAt = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (udsPgns is null || udsPgns.Count == 0 || frames.Count == 0) return [];
        var messages = J1939UdsAdapter.ToIsoTpMessages(J1939TransportAnalyzer.Reassemble(frames, sourceAt), udsPgns);
        if (messages.Count == 0) return [];
        var transactions = UdsTransactionAnalyzer.AnalyzeMessages(messages, catalogs, cancellationToken);
        return DiagnosticConversationBuilder.Build([], transactions, null, cancellationToken, null, catalogs)
            .Select(c => c with { Ecu = LabelEcu(c.Ecu) })
            .ToArray();
    }

    public static string LabelEcu(string ecu) =>
        ecu.Contains(SourceLabel, StringComparison.Ordinal) ? ecu : $"{ecu} · {SourceLabel}";

    public static IReadOnlyList<DiagnosticConversation> Merge(
        IReadOnlyList<DiagnosticConversation> existing, IReadOnlyList<DiagnosticConversation> j1939Uds)
    {
        if (j1939Uds.Count == 0) return existing;
        return existing.Concat(j1939Uds)
            .OrderBy(c => c.TimestampNanoseconds)
            .Select((c, i) => c with { Sequence = i + 1 })
            .ToArray();
    }
}
