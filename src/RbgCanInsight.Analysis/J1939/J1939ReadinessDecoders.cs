using System.Globalization;

namespace RbgCanInsight.Analysis;

/// <summary>One DM24 entry: an SPN the ECU supports in freeze frames / data stream / test results, with its data length.</summary>
public sealed record J1939SpnSupport(int Spn, int DataLength, bool InExpandedFreezeFrame, bool InDataStream, bool InTestResults, byte RawFlags);

/// <summary>DM24 SPN support list.</summary>
public sealed record J1939Dm24(IReadOnlyList<J1939SpnSupport> Entries, int PaddingEntries)
{
    public string LayoutNote => J1939ReadinessDecoders.LayoutNote;
}

/// <summary>DM25 expanded freeze frame: the triggering DTC and opaque data (the SPN order is announced by DM24).</summary>
public sealed record J1939Dm25(int DeclaredLength, J1939Dtc Dtc, byte[] Data, bool LengthMatches)
{
    public string LayoutNote => J1939ReadinessDecoders.LayoutNote;
}

/// <summary>DM26 diagnostic readiness 3. Counters are null when not available; the two status words are kept as
/// raw 16-bit values (their bits are not named here).</summary>
public sealed record J1939Dm26(int? TimeSinceEngineStartSeconds, int? WarmUpsSinceClear, ushort StatusWord1, ushort StatusWord2)
{
    public string LayoutNote => J1939ReadinessDecoders.LayoutNote;
}

/// <summary>Decoders for DM24, DM25 and DM26. The PGNs are the ones in <see cref="J1939Catalog"/>. As for
/// <see cref="J1939MemoryAccessDecoders"/> the layouts follow public descriptions of SAE J1939-73 and are not
/// verified; payloads that do not fit return false.</summary>
public static class J1939ReadinessDecoders
{
    public const string LayoutNote = J1939MemoryAccessDecoders.LayoutNote;

    /// <summary>DM24 (multi-packet): 4-byte entries: bytes 0-2 SPN (19 bits, DTC layout) with flags in the low 5
    /// bits of byte 2, byte 3 SPN data length. Trailing 0xFF padding is ignored; other trailing bytes are invalid.</summary>
    public static bool TryDecodeDm24(ReadOnlySpan<byte> payload, out J1939Dm24? dm24)
    {
        dm24 = null;
        if (payload.Length == 0) return false;
        var full = payload.Length / 4;
        foreach (var b in payload[(full * 4)..]) if (b != 0xFF) return false;
        var list = new List<J1939SpnSupport>();
        var padding = 0;
        for (var i = 0; i < full; i++)
        {
            var e = payload.Slice(i * 4, 4);
            if (e[0] == 0xFF && e[1] == 0xFF && e[2] == 0xFF && e[3] == 0xFF) { padding++; continue; }
            var flags = (byte)(e[2] & 0x1F);
            list.Add(new J1939SpnSupport(e[0] | (e[1] << 8) | ((e[2] >> 5) << 16), e[3],
                (flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0, flags));
        }
        dm24 = new J1939Dm24(list, padding);
        return true;
    }

    /// <summary>DM25: byte 0 freeze-frame length, bytes 1-4 the DTC, then opaque data.</summary>
    public static bool TryDecodeDm25(ReadOnlySpan<byte> payload, out J1939Dm25? dm25)
    {
        dm25 = null;
        if (!J1939DmDecoders.TryDecodeDm4(payload, out var frame) || frame is null) return false;
        dm25 = new J1939Dm25(frame.DeclaredLength, frame.Dtc, frame.Data, frame.LengthMatches);
        return true;
    }

    private static int? Word(ReadOnlySpan<byte> p, int i) => p[i] == 0xFF && p[i + 1] == 0xFF ? null : p[i] | (p[i + 1] << 8);

    /// <summary>DM26 (8 bytes): bytes 0-1 time since engine start (s), byte 2 warm-ups since clear, byte 3 reserved,
    /// bytes 4-5 and 6-7 status words.</summary>
    public static bool TryDecodeDm26(ReadOnlySpan<byte> payload, out J1939Dm26? dm26)
    {
        dm26 = null;
        if (payload.Length != 8) return false;
        dm26 = new J1939Dm26(Word(payload, 0), payload[2] == 0xFF ? null : payload[2],
            (ushort)(payload[4] | (payload[5] << 8)), (ushort)(payload[6] | (payload[7] << 8)));
        return true;
    }

    public static string Describe(J1939SpnSupport e) => string.Create(CultureInfo.InvariantCulture,
        $"SPN {e.Spn}, {e.DataLength} byte(s){(e.InExpandedFreezeFrame ? ", freeze frame" : "")}{(e.InDataStream ? ", data stream" : "")}{(e.InTestResults ? ", test results" : "")}");
}
