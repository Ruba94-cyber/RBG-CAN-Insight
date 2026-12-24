using System.Globalization;
using RbgCanInsight.Diagnostics.Obd;

namespace RbgCanInsight.Diagnostics;

public enum WwhDidKind
{
    /// <summary>0xF400-0xF4FF: a mode 01 PID (low byte) read through UDS service 0x22.</summary>
    ObdPid,
    /// <summary>0xF500-0xF7FF: on-board monitoring test results (mode 06 style records, low byte = monitor id).</summary>
    ObdTestResult,
    /// <summary>0xF800-0xF8FF: a mode 09 info type (low byte) read through UDS.</summary>
    ObdInfoType
}

/// <summary>Result of decoding a WWH-OBD data identifier value (ISO 27145 / ISO 14229-1 OBD identifier ranges).</summary>
public sealed record WwhDidResult(
    int Did,
    WwhDidKind Kind,
    string Name,
    string Text,
    bool IsKnown,
    string Issue,
    IReadOnlyList<ObdValue> Values,
    byte[] Raw);

/// <summary>WWH-OBD (ISO 27145) decoding on top of the J1979 PID catalog: OBD data identifiers read with UDS
/// 0x22 and DTC severity / class / functional-group interpretation of ReadDTCInformation 0x42 / 0x55 / 0x56.
/// Anything not understood stays raw with a reason; no value is invented.</summary>
public static class WwhObdDecoder
{
    private const int TestRecordLength = 8; // TID, UASID, value(2), min(2), max(2); the monitor id is the DID low byte.

    public static bool IsWwhObdDid(int did) => did is >= 0xF400 and <= 0xF8FF && (did >> 8) != 0xF9;

    /// <summary>Fixed data length of a WWH-OBD DID when it is known from the J1979 catalog (mode 01 PIDs), else
    /// null (test results and info types are variable and can only be a terminal DID of a response).</summary>
    public static int? ExpectedLength(int did) =>
        (did >> 8) == 0xF4 && Obd.ObdPidCatalog.TryGet(0x01, (byte)(did & 0xFF), out var def) && def.Length > 0
            ? def.Length : null;

    /// <summary>Short label for a WWH-OBD DID ("OBD PID 0x0C: Engine speed"), or null outside the WWH ranges.</summary>
    public static string? DidLabel(int did)
    {
        if (!IsWwhObdDid(did)) return null;
        var low = (byte)(did & 0xFF);
        return (did >> 8) switch
        {
            0xF4 => Obd.ObdPidCatalog.TryGet(0x01, low, out var d) ? $"OBD PID 0x{low:X2}: {d.Name}" : $"OBD PID 0x{low:X2}",
            0xF8 => Obd.ObdPidCatalog.TryGet(0x09, low, out var i) ? $"OBD info type 0x{low:X2}: {i.Name}" : $"OBD info type 0x{low:X2}",
            _ => $"OBD test results 0x{low:X2} ({ObdMode06Decoder.MonitorName(low)})"
        };
    }

    public static WwhDidResult? DecodeDid(int did, ReadOnlySpan<byte> data)
    {
        var raw = data.ToArray();
        var low = (byte)(did & 0xFF);
        switch (did >> 8)
        {
            case 0xF4:
            {
                var value = ObdDecoder.DecodePid(0x01, low, raw);
                return new WwhDidResult(did, WwhDidKind.ObdPid, $"OBD PID 0x{low:X2}: {value.Name}", value.Text,
                    value.IsKnown && value.Issue.Length == 0, value.Issue, [value], raw);
            }
            case 0xF8:
            {
                var value = ObdDecoder.DecodeInfoType(low, raw);
                return new WwhDidResult(did, WwhDidKind.ObdInfoType, $"OBD info type 0x{low:X2}: {value.Name}",
                    value.Text, value.IsKnown && value.Issue.Length == 0, value.Issue, [value], raw);
            }
            case 0xF5 or 0xF6 or 0xF7:
                return DecodeTestResults(did, low, raw);
            default:
                return null;
        }
    }

    /// <summary>Value and unit of a decoded DID as two fields. The decoder text already ends with the unit, so callers
    /// that show both must not repeat it; a list of test results carries the units inside its text.</summary>
    public static (string Value, string Unit) ValueAndUnit(WwhDidResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var unit = result.Values.Count == 1 ? result.Values[0].Unit : string.Empty;
        if (unit.Length == 0) return (result.Text, string.Empty);
        if (result.Text.EndsWith(" " + unit, StringComparison.Ordinal)) return (result.Text[..^(unit.Length + 1)], unit);
        return (result.Text, result.Text.Contains(unit, StringComparison.Ordinal) ? string.Empty : unit);
    }

    private static WwhDidResult DecodeTestResults(int did, byte mid, byte[] raw)
    {
        var values = new List<ObdValue>();
        var count = raw.Length / TestRecordLength;
        for (var i = 0; i < count; i++)
        {
            byte[] rec = [mid, .. raw.AsSpan(i * TestRecordLength, TestRecordLength).ToArray()];
            var t = ObdMode06Decoder.DecodeRecord(rec);
            values.Add(new ObdValue(mid, t.MonitorName, true, t.Value, t.Unit, ObdMode06Decoder.Describe(t),
                rec, Test: t));
        }
        var issue = string.Empty;
        if (count == 0 || raw.Length % TestRecordLength != 0)
            issue = $"Test result records are {TestRecordLength} bytes; {raw.Length - count * TestRecordLength} " +
                    "trailing byte(s) kept raw.";
        var text = values.Count == 0 ? Convert.ToHexString(raw) : string.Join("; ", values.Select(v => v.Text));
        return new WwhDidResult(did, WwhDidKind.ObdTestResult,
            $"OBD test results 0x{did & 0xFF:X2} ({ObdMode06Decoder.MonitorName(mid)})", text,
            issue.Length == 0, issue, values, raw);
    }

    // ------------------------------------------------------------------ DTC severity / functional group

    /// <summary>FunctionalGroupIdentifier names (ISO 14229-1 Annex D / ISO 27145-3).</summary>
    public static string FunctionalGroupName(byte group) => group switch
    {
        0x33 => "emissions-system group",
        0xD0 => "safety-system group",
        0xFE => "VOBD system",
        0xFF => "all DTC groups",
        _ => string.Create(CultureInfo.InvariantCulture, $"unknown functional group 0x{group:X2}")
    };

    public static bool IsEmissionsGroup(byte group) => group == 0x33;

    /// <summary>Splits the DTCSeverity byte: bits 7-5 severity (bit 5 maintenance only, bit 6 check at next halt,
    /// bit 7 check immediately), bits 4-0 the WWH-OBD DTC class (ISO 14229-1 Annex D, ISO 27145-3).</summary>
    public static (string Severity, string Class) DescribeSeverity(byte value)
    {
        var severities = new List<string>();
        if ((value & 0x80) != 0) severities.Add("checkImmediately");
        if ((value & 0x40) != 0) severities.Add("checkAtNextHalt");
        if ((value & 0x20) != 0) severities.Add("maintenanceOnly");
        var classes = new List<string>();
        if ((value & 0x01) != 0) classes.Add("A");
        if ((value & 0x02) != 0) classes.Add("B1");
        if ((value & 0x04) != 0) classes.Add("B2");
        if ((value & 0x08) != 0) classes.Add("C");
        if ((value & 0x10) != 0) classes.Add("reserved bit 4");
        return (severities.Count == 0 ? "no severity" : string.Join(" + ", severities),
            classes.Count == 0 ? "no class" : string.Join(" + ", classes));
    }

    /// <summary>Text of one entry of a WWH-OBD report (0x42 / 0x55 / 0x56): the DTC rendered per the report's
    /// DTCFormatIdentifier (raw hexadecimal when the format is unknown), then severity / class when present.</summary>
    public static string DescribeEntry(DtcReport report, DtcReportEntry entry)
    {
        var format = report.Format;
        var code = DtcFormats.Render(entry.Code, format is null or DtcFormat.Unknown ? DtcFormat.Unknown : format);
        var parts = new List<string> { code };
        if (entry.Severity is { } sev)
        {
            var (severity, cls) = DescribeSeverity(sev);
            parts.Add($"{severity}, class {cls}");
        }
        if (entry.Status is { } status)
            parts.Add($"status {DtcStatusMask.Describe(status)}");
        return string.Join(" · ", parts);
    }

    /// <summary>One-line description of the report header for display and export: sub-function name, functional
    /// group, DTC format and availability mask. Safe for any parsed report (unknown parts are named, not hidden).</summary>
    public static string DescribeReport(DtcReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var parts = new List<string> { report.Name };
        if (report.FunctionalGroup is { } group)
            parts.Add($"{FunctionalGroupName(group)} (0x{group:X2})");
        if (report.FormatIdentifier is { } id) parts.Add($"DTC format {DtcFormats.Name(id)}");
        if (report.AvailabilityMask is { } mask) parts.Add($"availability mask {DtcStatusMask.Describe(mask)}");
        return string.Join(" · ", parts);
    }

    /// <summary>Descriptions of every entry of a report (see <see cref="DescribeEntry"/>), in report order.</summary>
    public static IReadOnlyList<string> DescribeEntries(DtcReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.Entries.Select(entry => DescribeEntry(report, entry)).ToArray();
    }

    /// <summary>Label plus decoded value of a WWH-OBD DID ("OBD PID 0x0C: Engine speed = 800 rpm"), or null when
    /// the DID is outside the WWH-OBD ranges or the value cannot be decoded (callers then keep the raw bytes).</summary>
    public static string? DescribeDid(int did, ReadOnlySpan<byte> data)
    {
        if (DecodeDid(did, data) is not { } result) return null;
        return result.Text.Length == 0 ? result.Name : $"{result.Name} = {result.Text}";
    }

    /// <summary>Checks a parsed WWH-OBD report against the functional group the tester asked for.</summary>
    public static IReadOnlyList<string> Validate(DtcReport report, byte? requestedGroup)
    {
        var issues = new List<string>();
        if (report.SubFunction is not (0x42 or 0x55 or 0x56))
            return issues;
        if (report.FunctionalGroup is not { } group)
        {
            issues.Add("Response does not carry a FunctionalGroupIdentifier.");
            return issues;
        }
        if (requestedGroup is { } asked && asked != 0xFF && asked != group)
            issues.Add(string.Create(CultureInfo.InvariantCulture,
                $"Response functional group 0x{group:X2} differs from the requested 0x{asked:X2}."));
        if (FunctionalGroupName(group).StartsWith("unknown", StringComparison.Ordinal))
            issues.Add($"{FunctionalGroupName(group)}; DTC text is not interpreted for it.");
        if (report.FormatIdentifier is { } id && DtcFormats.FromIdentifier(id) == DtcFormat.Unknown)
            issues.Add($"DTCFormatIdentifier 0x{id:X2} is not defined; codes are shown as hexadecimal.");
        return issues;
    }
}
