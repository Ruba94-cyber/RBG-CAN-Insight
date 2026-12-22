using System.Globalization;

namespace RbgCanInsight.Analysis;

/// <summary>Display text for the J1939 transport view: transport kind (BAM, RTS/CTS, ETP) and PGN with its
/// diagnostic-message (DM) or catalog acronym.</summary>
public static class J1939TransportLabels
{
    public static string KindLabel(J1939TransportKind kind) => kind switch
    {
        J1939TransportKind.Bam => "BAM (broadcast)",
        J1939TransportKind.RtsCts => "RTS/CTS (TP)",
        J1939TransportKind.Etp => "ETP (extended, > 1785 bytes)",
        _ => kind.ToString()
    };

    /// <summary>"0x0FECA · DM1", "0x0FEF1 · CCVS" or just the hex PGN when it is not catalogued.</summary>
    public static string PgnLabel(uint pgn)
    {
        var hex = string.Create(CultureInfo.InvariantCulture, $"0x{pgn:X5}");
        var label = J1939DiagnosticDecoder.DmLabel(pgn) ?? J1939Catalog.TryDescribe(pgn)?.Acronym;
        return string.IsNullOrEmpty(label) ? hex : $"{hex} · {label}";
    }
}
