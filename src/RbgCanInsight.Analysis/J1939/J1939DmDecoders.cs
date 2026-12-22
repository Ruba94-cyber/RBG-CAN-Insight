using System.Globalization;
using System.Text;

namespace RbgCanInsight.Analysis;

/// <summary>DM4 freeze frame: declared length, the DTC that triggered it and the opaque freeze-frame data
/// (its SPN layout is manufacturer specific and listed in DM24, so it is not interpreted).</summary>
public sealed record J1939FreezeFrame(int DeclaredLength, J1939Dtc Dtc, byte[] Data, bool LengthMatches);

/// <summary>One DM19 entry: calibration verification number (4 bytes) and calibration identification (16 ASCII bytes).</summary>
public sealed record J1939CalibrationEntry(string CvnHex, uint CvnLittleEndian, string CalibrationId);

/// <summary>One DM20 monitor performance ratio.</summary>
public sealed record J1939MonitorRatio(int Spn, int Numerator, int Denominator)
{
    public double? Ratio => Denominator > 0 ? (double)Numerator / Denominator : null;
}

/// <summary>DM20 monitor performance ratios; counters are null when not available (0xFFFF).</summary>
public sealed record J1939Dm20(int? IgnitionCycles, int? ObdMonitoringConditions, IReadOnlyList<J1939MonitorRatio> Ratios);

/// <summary>DM21 diagnostic readiness 2 (distances in km and times in minutes; null = not available).</summary>
public sealed record J1939Dm21(
    int? DistanceWithMilOnKm, int? DistanceSinceClearKm, int? MinutesWithMilOn, int? MinutesSinceClear);

/// <summary>DM22 individual clear / reset request or its (negative) acknowledgment.</summary>
public sealed record J1939Dm22(
    byte Control, string ControlName, bool TargetsActive, byte NackIndicator, string NackName, J1939Dtc? Dtc);

/// <summary>Decoders for J1939-73 diagnostic messages that are not plain DM1-style DTC lists. Layouts follow the
/// public SAE J1939-73 descriptions; any payload that does not fit returns false rather than being guessed.</summary>
public static class J1939DmDecoders
{
    private static int? Word(ReadOnlySpan<byte> p, int i) =>
        p[i] == 0xFF && p[i + 1] == 0xFF ? null : p[i] | (p[i + 1] << 8);

    private static J1939Dtc ReadDtc(ReadOnlySpan<byte> d)
    {
        var spn = d[0] | (d[1] << 8) | ((d[2] >> 5) << 16);
        var fmi = d[2] & 0x1F;
        return new J1939Dtc(spn, fmi, (d[3] & 0x80) != 0, d[3] & 0x7F, J1939DiagnosticDecoder.FmiNames[fmi]);
    }

    /// <summary>DM4 (PGN 65229): byte 1 freeze-frame length, bytes 2-5 the DTC, then freeze-frame data.</summary>
    public static bool TryDecodeDm4(ReadOnlySpan<byte> payload, out J1939FreezeFrame? frame)
    {
        frame = null;
        if (payload.Length < 5) return false;
        var dtc = ReadDtc(payload.Slice(1, 4));
        var data = payload[5..].ToArray();
        frame = new J1939FreezeFrame(payload[0], dtc, data, payload[0] == data.Length || payload[0] == data.Length + 4);
        return true;
    }

    /// <summary>DM19 (PGN 54016): repeated 20-byte entries of CVN (4 bytes) + calibration ID (16 ASCII bytes).
    /// Trailing 0xFF padding shorter than one entry is ignored.</summary>
    public static bool TryDecodeDm19(ReadOnlySpan<byte> payload, out IReadOnlyList<J1939CalibrationEntry> entries)
    {
        var list = new List<J1939CalibrationEntry>();
        entries = list;
        var full = payload.Length / 20;
        if (full == 0) return false;
        foreach (var b in payload[(full * 20)..]) if (b != 0xFF) return false;
        for (var i = 0; i < full; i++)
        {
            var e = payload.Slice(i * 20, 20);
            var id = e.Slice(4, 16);
            var sb = new StringBuilder();
            foreach (var b in id)
            {
                if (b is 0x00 or 0xFF) continue;
                if (b is < 0x20 or > 0x7E) { sb.Append('?'); continue; }
                sb.Append((char)b);
            }
            var cvn = (uint)(e[0] | (e[1] << 8) | (e[2] << 16) | (e[3] << 24));
            list.Add(new J1939CalibrationEntry(Convert.ToHexString(e[..4]), cvn, sb.ToString().Trim()));
        }
        return true;
    }

    /// <summary>DM20 (PGN 49664): 2-byte ignition cycle counter, 2-byte OBD monitoring conditions encountered,
    /// then 7-byte ratio entries (SPN in 3 bytes with the J1939 19-bit layout, numerator 2, denominator 2).</summary>
    public static bool TryDecodeDm20(ReadOnlySpan<byte> payload, out J1939Dm20? dm20)
    {
        dm20 = null;
        if (payload.Length < 4) return false;
        var rest = payload[4..];
        var full = rest.Length / 7;
        foreach (var b in rest[(full * 7)..]) if (b != 0xFF) return false;
        var ratios = new List<J1939MonitorRatio>();
        for (var i = 0; i < full; i++)
        {
            var e = rest.Slice(i * 7, 7);
            var spn = e[0] | (e[1] << 8) | ((e[2] >> 5) << 16);
            ratios.Add(new J1939MonitorRatio(spn, e[3] | (e[4] << 8), e[5] | (e[6] << 8)));
        }
        dm20 = new J1939Dm20(Word(payload, 0), Word(payload, 2), ratios);
        return true;
    }

    /// <summary>DM21 (PGN 49408): four 16-bit values (distance with MIL on, distance since DTCs cleared,
    /// minutes run with MIL on, minutes since DTCs cleared), least significant byte first.</summary>
    public static bool TryDecodeDm21(ReadOnlySpan<byte> payload, out J1939Dm21? dm21)
    {
        dm21 = null;
        if (payload.Length != 8) return false;
        dm21 = new J1939Dm21(Word(payload, 0), Word(payload, 2), Word(payload, 4), Word(payload, 6));
        return true;
    }

    /// <summary>DM22 (PGN 49920): byte 1 control (J1939-73: 1 request to clear/reset a previously active DTC, 2 request for
    /// an active DTC, 17 / 18 positive acknowledgment (previously active / active), 19 / 20 negative acknowledgment),
    /// byte 2 NACK indicator, bytes 6-8 the DTC. Any other control value is reported as unknown, not guessed.</summary>
    public static bool TryDecodeDm22(ReadOnlySpan<byte> payload, out J1939Dm22? dm22)
    {
        dm22 = null;
        if (payload.Length != 8) return false;
        var control = payload[0];
        var (name, active, kind) = control switch
        {
            0x01 => ("request to clear/reset", false, 1),
            0x02 => ("request to clear/reset", true, 1),
            0x11 => ("positive acknowledgment", false, 2),
            0x12 => ("positive acknowledgment", true, 2),
            0x13 => ("negative acknowledgment", false, 3),
            0x14 => ("negative acknowledgment", true, 3),
            _ => (string.Create(CultureInfo.InvariantCulture, $"unknown control 0x{control:X2}"), false, 0)
        };
        var nack = payload[1];
        var nackName = kind != 3 ? "" : nack switch
        {
            0 => "general NACK",
            1 => "access denied",
            2 => "DTC unknown / not supported",
            3 => "DTC no longer previously active",
            4 => "DTC no longer active",
            _ => string.Create(CultureInfo.InvariantCulture, $"unknown NACK 0x{nack:X2}")
        };
        Span<byte> dtcBytes = [payload[5], payload[6], payload[7], 0];
        var dtc = payload[5] == 0xFF && payload[6] == 0xFF && payload[7] == 0xFF ? null : ReadDtc(dtcBytes);
        dm22 = new J1939Dm22(control, kind == 0 ? name : name + (active ? " (active DTC)" : " (previously active DTC)"), active, nack, nackName, dtc);
        return true;
    }
}
