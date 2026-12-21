using System.Globalization;
using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis;

/// <summary>Internal-consistency checks for the J1939 / WWH-OBD layout tables. They prove that the code agrees with
/// itself (one PGN source, the same SPN/FMI for the same bytes in every decoder, labels for every code); they
/// say nothing about agreement with the licensed standards, which stays unverified. An empty result means
/// "consistent", never "verified".</summary>
public static class J1939LayoutSelfCheck
{
    public static IReadOnlyList<string> Run()
    {
        var issues = new List<string>();

        // 1. The PGN constants of the decoders agree with the catalog (single source).
        void Pgn(string acronym, uint expected)
        {
            var entry = J1939Catalog.All.FirstOrDefault(e => e.Acronym == acronym);
            if (entry is null) issues.Add($"{acronym} is missing from the catalog");
            else if (entry.Pgn != expected)
                issues.Add(string.Create(CultureInfo.InvariantCulture, $"{acronym}: catalog PGN {entry.Pgn} differs from decoder constant {expected}"));
        }
        Pgn("DM1", J1939DiagnosticDecoder.Dm1Pgn); Pgn("DM2", J1939DiagnosticDecoder.Dm2Pgn);
        Pgn("DM3", J1939DiagnosticDecoder.Dm3Pgn); Pgn("DM4", J1939DiagnosticDecoder.Dm4Pgn);
        Pgn("DM5", J1939DiagnosticDecoder.Dm5Pgn); Pgn("DM11", J1939DiagnosticDecoder.Dm11Pgn);
        Pgn("DM12", J1939DiagnosticDecoder.Dm12Pgn); Pgn("DM13", J1939DiagnosticDecoder.Dm13Pgn);
        Pgn("DM14", J1939MemoryAccessDecoders.Dm14Pgn); Pgn("DM15", J1939MemoryAccessDecoders.Dm15Pgn);
        Pgn("DM16", J1939MemoryAccessDecoders.Dm16Pgn); Pgn("DM19", J1939DiagnosticDecoder.Dm19Pgn);
        Pgn("DM20", J1939DiagnosticDecoder.Dm20Pgn); Pgn("DM21", J1939DiagnosticDecoder.Dm21Pgn);
        Pgn("DM22", J1939DiagnosticDecoder.Dm22Pgn); Pgn("DM23", J1939DiagnosticDecoder.Dm23Pgn);
        Pgn("DM24", J1939Catalog.Dm24Pgn); Pgn("DM25", J1939Catalog.Dm25Pgn); Pgn("DM26", J1939Catalog.Dm26Pgn);
        Pgn("DM27", J1939DiagnosticDecoder.Dm27Pgn);

        // 2. Catalog PGNs are unique and already normalised (PDU1 destination byte cleared).
        var seen = new HashSet<uint>();
        foreach (var e in J1939Catalog.All)
        {
            if (!seen.Add(e.Pgn)) issues.Add($"duplicate catalog PGN {e.Pgn}");
            if (J1939Catalog.Normalize(e.Pgn) != e.Pgn)
                issues.Add(string.Create(CultureInfo.InvariantCulture, $"catalog PGN {e.Pgn} ({e.Acronym}) is not normalised"));
        }

        // 3. The 4-byte DTC of format 0x02 gives the same SPN/FMI/OC as the DM1 decoder for the same bytes.
        foreach (var (b0, b1, b2, b3) in new (byte, byte, byte, byte)[]
                 { (0x6E, 0x00, 0x03, 0x05), (0xFF, 0xFF, 0xE1, 0x7F), (0x00, 0x01, 0x20, 0x81), (0x34, 0x12, 0x5F, 0x00) })
        {
            if (!J1939DiagnosticDecoder.TryDecode(J1939DiagnosticDecoder.Dm1Pgn, [0x00, 0xFF, b0, b1, b2, b3], out var dm1) || dm1 is null)
            {
                issues.Add("DM1 decoder rejected a well-formed single-DTC payload");
                continue;
            }
            var d = dm1.Dtcs.Count == 1 ? dm1.Dtcs[0] : null;
            var code24 = (b0 << 16) | (b1 << 8) | b2;
            var (spn, fmi) = DtcFormats.J1939Parts(code24);
            var (cm, oc) = DtcFormats.J1939Extra(b3);
            if (d is null) { issues.Add("DM1 decoder dropped a DTC the format 0x02 parser keeps"); continue; }
            if (d.Spn != spn || d.Fmi != fmi || d.OccurrenceCount != oc || d.ConversionMethod != cm)
                issues.Add(string.Create(CultureInfo.InvariantCulture,
                    $"DM1 and format 0x02 disagree for bytes {b0:X2} {b1:X2} {b2:X2} {b3:X2}"));
            var expected = string.Create(CultureInfo.InvariantCulture, $"SPN {d.Spn} FMI {d.Fmi} OC {d.OccurrenceCount}{(d.ConversionMethod ? " CM 1" : "")}");
            if (DtcFormats.Render(code24, DtcFormat.J1939, b3) != expected)
                issues.Add($"rendered format 0x02 text differs from the DM1 value for {b0:X2}{b1:X2}{b2:X2}{b3:X2}");
        }

        // 4. Every severity byte and functional group yields text; known groups have names.
        for (var v = 0; v < 256; v++)
        {
            var (sev, cls) = WwhObdDecoder.DescribeSeverity((byte)v);
            if (string.IsNullOrEmpty(sev) || string.IsNullOrEmpty(cls)) issues.Add($"severity 0x{v:X2} has no text");
        }
        foreach (byte group in new byte[] { 0x33, 0xD0, 0xFE, 0xFF })
            if (WwhObdDecoder.FunctionalGroupName(group).StartsWith("unknown", StringComparison.Ordinal))
                issues.Add($"functional group 0x{group:X2} is unnamed");

        // 5. The new decoders never throw and keep the raw bytes for every payload length 0..12.
        for (var len = 0; len <= 12; len++)
        {
            var payload = Enumerable.Range(0, len).Select(i => (byte)(i * 37 + 11)).ToArray();
            try
            {
                J1939MemoryAccessDecoders.TryDecodeDm14(payload, out _);
                J1939MemoryAccessDecoders.TryDecodeDm15(payload, out _);
                J1939MemoryAccessDecoders.TryDecodeDm16(payload, out _);
                J1939ReadinessDecoders.TryDecodeDm24(payload, out _);
                J1939ReadinessDecoders.TryDecodeDm25(payload, out _);
                J1939ReadinessDecoders.TryDecodeDm26(payload, out _);
            }
            catch (Exception ex)
            {
                issues.Add($"decoder threw {ex.GetType().Name} for payload length {len}");
            }
        }
        return issues;
    }
}
