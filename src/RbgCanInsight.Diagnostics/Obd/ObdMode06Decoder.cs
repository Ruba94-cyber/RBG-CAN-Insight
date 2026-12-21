using System.Globalization;

namespace RbgCanInsight.Diagnostics.Obd;

/// <summary>Mode 06 (on-board monitoring test results) record decoder, SAE J1979 / ISO 15031-5 CAN format:
/// every record is OBDMID, TID, UASID, test value (2), minimum limit (2), maximum limit (2). Name and unit
/// tables are a subset of the public J1979 annexes; anything not listed stays raw with a numeric id.
/// The pass/fail verdict is computed from the reported limits and is not sent by the ECU.</summary>
public static class ObdMode06Decoder
{
    public const int RecordLength = 9;

    private sealed record Uas(string Unit, double Scale);

    // Unit and scaling ids (UASID) - SAE J1979 scaling annex, subset. Ids with bit 7 set are the signed
    // variants of the same scaling.
    private static readonly Dictionary<byte, Uas> Scalings = new()
    {
        [0x01] = new("", 1), [0x02] = new("", 0.1), [0x03] = new("", 0.01), [0x04] = new("", 0.001),
        [0x05] = new("", 0.0000305), [0x06] = new("", 0.000305),
        [0x07] = new("rpm", 0.25), [0x08] = new("km/h", 0.01), [0x09] = new("km/h", 1),
        [0x0A] = new("V", 0.000122), [0x0B] = new("V", 0.001), [0x0C] = new("V", 0.01),
        [0x0D] = new("mA", 0.00390625), [0x0E] = new("mA", 0.001),
        [0x10] = new("ms", 1), [0x11] = new("ms", 100), [0x12] = new("s", 1),
        [0x16] = new("°C", 0.1), [0x24] = new("counts", 1), [0x25] = new("km", 1),
        [0x2E] = new("", 1)
    };

    // OBDMID names (J1979 monitor identifiers), subset.
    private static readonly Dictionary<byte, string> MonitorNames = new()
    {
        [0x01] = "O2 sensor monitor bank 1 sensor 1", [0x02] = "O2 sensor monitor bank 1 sensor 2",
        [0x03] = "O2 sensor monitor bank 1 sensor 3", [0x04] = "O2 sensor monitor bank 1 sensor 4",
        [0x05] = "O2 sensor monitor bank 2 sensor 1", [0x06] = "O2 sensor monitor bank 2 sensor 2",
        [0x07] = "O2 sensor monitor bank 2 sensor 3", [0x08] = "O2 sensor monitor bank 2 sensor 4",
        [0x21] = "Catalyst monitor bank 1", [0x22] = "Catalyst monitor bank 2",
        [0x23] = "Catalyst monitor bank 3", [0x24] = "Catalyst monitor bank 4",
        [0x31] = "EGR / VVT monitor", [0x32] = "EGR / VVT monitor",
        [0x39] = "EVAP monitor (cap off / 0.150 in)", [0x3A] = "EVAP monitor (0.090 in)",
        [0x3B] = "EVAP monitor (0.040 in)", [0x3C] = "EVAP monitor (0.020 in)",
        [0x41] = "O2 sensor heater monitor bank 1 sensor 1", [0x42] = "O2 sensor heater monitor bank 1 sensor 2",
        [0x45] = "O2 sensor heater monitor bank 2 sensor 1", [0x46] = "O2 sensor heater monitor bank 2 sensor 2",
        [0x61] = "Heated catalyst monitor bank 1", [0x62] = "Heated catalyst monitor bank 2",
        [0x71] = "Secondary air monitor 1", [0x72] = "Secondary air monitor 2",
        [0xA1] = "Misfire monitor general data", [0xA2] = "Misfire cylinder 1 data",
        [0xA3] = "Misfire cylinder 2 data", [0xA4] = "Misfire cylinder 3 data", [0xA5] = "Misfire cylinder 4 data"
    };

    // Standardised test ids (TID) used with the monitors above, subset. TIDs of 0x80 and above are
    // manufacturer defined.
    private static readonly Dictionary<byte, string> TestNames = new()
    {
        [0x01] = "Rich-to-lean sensor threshold voltage", [0x02] = "Lean-to-rich sensor threshold voltage",
        [0x03] = "Low sensor voltage for switch time calculation", [0x04] = "High sensor voltage for switch time calculation",
        [0x05] = "Rich-to-lean sensor switch time", [0x06] = "Lean-to-rich sensor switch time",
        [0x07] = "Minimum sensor voltage for test cycle", [0x08] = "Maximum sensor voltage for test cycle",
        [0x09] = "Time between sensor transitions",
        [0x0B] = "Exponentially weighted misfire counts (last 10 driving cycles)",
        [0x0C] = "Misfire counts (last / current driving cycle)"
    };

    public static string MonitorName(byte mid) => MonitorNames.TryGetValue(mid, out var n) ? n : $"Monitor 0x{mid:X2}";

    public static string TestName(byte tid) =>
        TestNames.TryGetValue(tid, out var n) ? n : tid >= 0x80 ? $"Manufacturer test 0x{tid:X2}" : $"Test 0x{tid:X2}";

    public static bool IsSupportedMonitorBitmap(byte mid) => mid % 0x20 == 0;

    public static ObdTestResult DecodeRecord(ReadOnlySpan<byte> r)
    {
        var mid = r[0];
        var tid = r[1];
        var uasid = r[2];
        var signed = (uasid & 0x80) != 0;
        var known = Scalings.TryGetValue((byte)(uasid & 0x7F), out var uas);
        var value = Word(r, 3, signed);
        var min = Word(r, 5, signed);
        var max = Word(r, 7, signed);
        var scale = known ? uas!.Scale : (double?)null;
        string verdict;
        if (value < min) verdict = "fail (below minimum)";
        else if (value > max) verdict = "fail (above maximum)";
        else verdict = "pass";
        return new ObdTestResult(mid, MonitorName(mid), tid, TestName(tid), uasid, known,
            known ? uas!.Unit : "", scale, value, min, max,
            scale is { } s ? value * s : null, scale is { } s2 ? min * s2 : null, scale is { } s3 ? max * s3 : null,
            verdict + " (computed from the reported limits)");
    }

    private static int Word(ReadOnlySpan<byte> r, int i, bool signed) =>
        signed ? (short)(r[i] << 8 | r[i + 1]) : r[i] << 8 | r[i + 1];

    public static string Describe(ObdTestResult t)
    {
        string F(double? v, int raw) => v is { } d ? d.ToString("0.######", CultureInfo.InvariantCulture) : $"raw {raw}";
        var unit = t.Unit.Length > 0 ? " " + t.Unit : "";
        return $"{t.MonitorName} / {t.TestName}: {F(t.Value, t.RawValue)}{unit} " +
               $"[min {F(t.Min, t.RawMin)}, max {F(t.Max, t.RawMax)}] {t.Verdict}" +
               (t.UnitScalingKnown ? "" : $"; UASID 0x{t.UnitScalingId:X2} not in the catalog");
    }
}
