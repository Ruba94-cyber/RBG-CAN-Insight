using System.Globalization;

namespace RbgCanInsight.Diagnostics;

/// <summary>DTCFormatIdentifier values of an ISO 14229-1 ReadDTCInformation response (count responses
/// carry it; list responses rely on the format the tester learned earlier).</summary>
public enum DtcFormat
{
    /// <summary>0x00 ISO 15031-6 / SAE J2012-DA: two bytes give the P/C/B/U code, the third byte the failure type.</summary>
    Iso15031 = 0x00,
    /// <summary>0x01 ISO 14229-1: a plain 24-bit DTC number.</summary>
    Iso14229 = 0x01,
    /// <summary>0x02 SAE J1939-73: SPN (19 bits, least significant byte first) and FMI (5 bits).</summary>
    J1939 = 0x02,
    /// <summary>0x03 ISO 11992-4.</summary>
    Iso11992 = 0x03,
    /// <summary>0x04 SAE J2012-DA format 04 (WWH-OBD): same text shape as 0x00.</summary>
    J2012Da04 = 0x04,
    /// <summary>Any other (reserved or vendor) identifier.</summary>
    Unknown = 0xFF
}

/// <summary>Names and renders DTC numbers per <see cref="DtcFormat"/>. Rendering never invents data: a format
/// without a defined textual form (ISO 14229-1, ISO 11992-4, unknown) keeps the 24-bit hexadecimal number.</summary>
public static class DtcFormats
{
    public static DtcFormat FromIdentifier(byte identifier) => identifier switch
    {
        0x00 => DtcFormat.Iso15031,
        0x01 => DtcFormat.Iso14229,
        0x02 => DtcFormat.J1939,
        0x03 => DtcFormat.Iso11992,
        0x04 => DtcFormat.J2012Da04,
        _ => DtcFormat.Unknown
    };

    public static string Name(byte identifier) => identifier switch
    {
        0x00 => "ISO 15031-6 (SAE J2012-DA)",
        0x01 => "ISO 14229-1",
        0x02 => "SAE J1939-73",
        0x03 => "ISO 11992-4",
        0x04 => "SAE J2012-DA format 04 (WWH-OBD)",
        _ => string.Create(CultureInfo.InvariantCulture, $"reserved format 0x{identifier:X2}")
    };

    public static string Hex(int code) => string.Create(CultureInfo.InvariantCulture, $"0x{code & 0xFFFFFF:X6}");

    /// <summary>SAE J2012 / J1979 two-byte text, for example 0x0133 gives P0133.</summary>
    public static string SaeCode(byte high, byte low)
    {
        var letter = "PCBU"[high >> 6];
        return string.Create(CultureInfo.InvariantCulture, $"{letter}{(high >> 4) & 0x3}{high & 0xF:X}{low:X2}");
    }

    /// <summary>J1939 SPN (19 bits) from the three DTC bytes (SPN low, SPN middle, SPN high 3 bits + FMI 5 bits).</summary>
    public static (int Spn, int Fmi) J1939Parts(int code24)
    {
        var low = (code24 >> 16) & 0xFF;
        var mid = (code24 >> 8) & 0xFF;
        var last = code24 & 0xFF;
        return (low | (mid << 8) | ((last >> 5) << 16), last & 0x1F);
    }

    /// <summary>Why a response is not split into DTCs although its format is SAE J1939-73.</summary>
    public const string NonStandardLayoutNote =
        "non-standard DTC layout: the length fits only four-byte DTCs, ReadDTCInformation uses three (not verified against the standard); kept raw";

    /// <summary>True when a format 0x02 (J1939) response has a length that cannot be read with the three-byte DTC of
    /// ReadDTCInformation (SPN 19 bits + FMI 5 bits) but would fit a four-byte one carrying occurrence count and
    /// conversion method, as J1939 DM messages do. Such bytes are not guessed. A format identifier carried by the
    /// response wins over <paramref name="learnedFormat"/>.
    /// The layout follows public descriptions of ISO 14229-1 and is not verified against the standard.</summary>
    public static bool IsNonStandardJ1939Layout(ReadOnlySpan<byte> response, DtcFormat? learnedFormat)
    {
        if (response.Length < 3 || response[0] != 0x59) return false;
        var sub = (byte)(response[1] & 0x7F);
        if (DtcReportCatalog.Find(sub) is not { } layout) return false;
        var format = layout.FormatOffset >= 0 && 2 + layout.FormatOffset < response.Length &&
                     layout.Response != DtcResponseKind.Count
            ? FromIdentifier(response[2 + layout.FormatOffset])
            : learnedFormat;
        if (format != DtcFormat.J1939) return false;
        switch (layout.Response)
        {
            case DtcResponseKind.StatusList:
                return OnlyFitsWider(response.Length - 2 - layout.Prefix, layout.Leading + 4);
            case DtcResponseKind.SnapshotIdentification or DtcResponseKind.FaultCounters:
                return OnlyFitsWider(response.Length - 2, 4);
            case DtcResponseKind.RecordData:
                // Only the bare DTC-and-status header has a fixed length: one byte more than three-byte DTCs allow.
                return sub is 0x04 or 0x06 or 0x10 && response.Length == 7 ||
                       sub is 0x18 or 0x19 && response.Length == 8;
            default:
                return false;
        }

        static bool OnlyFitsWider(int body, int record) => body > 0 && body % record != 0 && body % (record + 1) == 0;
    }

    public static string Render(int code24, DtcFormat? format)
    {
        code24 &= 0xFFFFFF;
        switch (format)
        {
            case DtcFormat.Iso15031 or DtcFormat.J2012Da04:
                return string.Create(CultureInfo.InvariantCulture,
                    $"{SaeCode((byte)(code24 >> 16), (byte)(code24 >> 8))}-{code24 & 0xFF:X2}");
            case DtcFormat.J1939:
                var (spn, fmi) = J1939Parts(code24);
                return string.Create(CultureInfo.InvariantCulture, $"SPN {spn} FMI {fmi}");
            default:
                return Hex(code24);
        }
    }
}

/// <summary>Names the bits of a DTC status byte or of a DTCStatusAvailabilityMask / request status mask.</summary>
public static class DtcStatusMask
{
    public static IReadOnlyList<string> SetBits(byte value) =>
        Enumerable.Range(0, 8).Where(bit => (value & (1 << bit)) != 0).Select(bit => DtcStatusBits.Names[bit]).ToArray();

    /// <summary>"0x08 (confirmedDTC)"; a zero mask reads "0x00 (no bits)".</summary>
    public static string Describe(byte value)
    {
        var names = SetBits(value);
        return string.Create(CultureInfo.InvariantCulture,
            $"0x{value:X2} ({(names.Count == 0 ? "no bits" : string.Join(", ", names))})");
    }
}

/// <summary>What follows the sub-function in a ReadDTCInformation request.</summary>
public enum DtcRequestKind
{
    None,
    StatusMask,
    DtcAndRecord,
    RecordNumber,
    SeverityMask,
    DtcOnly,
    MemorySelectionAndMask,
    FunctionalGroup,
    Other
}

/// <summary>Shape of the positive response of a ReadDTCInformation sub-function.</summary>
public enum DtcResponseKind
{
    /// <summary>availability mask, format identifier, 16-bit count.</summary>
    Count,
    /// <summary>fixed prefix, then records of [leading bytes] DTC(3) status(1).</summary>
    StatusList,
    /// <summary>records of DTC(3) snapshot record number(1).</summary>
    SnapshotIdentification,
    /// <summary>records of DTC(3) fault detection counter(1).</summary>
    FaultCounters,
    /// <summary>DTC, status, then records without a length field (decoded by <see cref="DtcRecordDecoder"/>).</summary>
    RecordData,
    Other
}

/// <summary>One row of the ReadDTCInformation conformance table (ISO 14229-1 sub-functions).</summary>
public sealed record DtcReportLayout(
    byte SubFunction,
    string Name,
    DtcRequestKind Request,
    DtcResponseKind Response,
    int Prefix = 0,
    int Leading = 0,
    int FormatOffset = -1,
    bool HasAvailabilityMask = false);

/// <summary>Table-driven description of every ISO 14229-1 ReadDTCInformation sub-function; the decoder, the
/// DTC story builder and the conformance matrix test all read this single table.</summary>
public static class DtcReportCatalog
{
    private static readonly DtcReportLayout[] Rows =
    [
        new(0x01, "reportNumberOfDTCByStatusMask", DtcRequestKind.StatusMask, DtcResponseKind.Count, 3, 0, 1, true),
        new(0x02, "reportDTCByStatusMask", DtcRequestKind.StatusMask, DtcResponseKind.StatusList, 1, 0, -1, true),
        new(0x03, "reportDTCSnapshotIdentification", DtcRequestKind.None, DtcResponseKind.SnapshotIdentification),
        new(0x04, "reportDTCSnapshotRecordByDTCNumber", DtcRequestKind.DtcAndRecord, DtcResponseKind.RecordData),
        new(0x05, "reportDTCStoredDataByRecordNumber", DtcRequestKind.RecordNumber, DtcResponseKind.RecordData),
        new(0x06, "reportDTCExtDataRecordByDTCNumber", DtcRequestKind.DtcAndRecord, DtcResponseKind.RecordData),
        new(0x07, "reportNumberOfDTCBySeverityMaskRecord", DtcRequestKind.SeverityMask, DtcResponseKind.Count, 3, 0, 1, true),
        new(0x08, "reportDTCBySeverityMaskRecord", DtcRequestKind.SeverityMask, DtcResponseKind.StatusList, 1, 2, -1, true),
        new(0x09, "reportSeverityInformationOfDTC", DtcRequestKind.DtcOnly, DtcResponseKind.StatusList, 1, 2, -1, true),
        new(0x0A, "reportSupportedDTC", DtcRequestKind.None, DtcResponseKind.StatusList, 1, 0, -1, true),
        new(0x0B, "reportFirstTestFailedDTC", DtcRequestKind.None, DtcResponseKind.StatusList, 1, 0, -1, true),
        new(0x0C, "reportFirstConfirmedDTC", DtcRequestKind.None, DtcResponseKind.StatusList, 1, 0, -1, true),
        new(0x0D, "reportMostRecentTestFailedDTC", DtcRequestKind.None, DtcResponseKind.StatusList, 1, 0, -1, true),
        new(0x0E, "reportMostRecentConfirmedDTC", DtcRequestKind.None, DtcResponseKind.StatusList, 1, 0, -1, true),
        new(0x0F, "reportMirrorMemoryDTCByStatusMask", DtcRequestKind.StatusMask, DtcResponseKind.StatusList, 1, 0, -1, true),
        new(0x10, "reportMirrorMemoryDTCExtDataRecordByDTCNumber", DtcRequestKind.DtcAndRecord, DtcResponseKind.RecordData),
        new(0x11, "reportNumberOfMirrorMemoryDTCByStatusMask", DtcRequestKind.StatusMask, DtcResponseKind.Count, 3, 0, 1, true),
        new(0x12, "reportNumberOfEmissionsOBDDTCByStatusMask", DtcRequestKind.StatusMask, DtcResponseKind.Count, 3, 0, 1, true),
        new(0x13, "reportEmissionsOBDDTCByStatusMask", DtcRequestKind.StatusMask, DtcResponseKind.StatusList, 1, 0, -1, true),
        new(0x14, "reportDTCFaultDetectionCounter", DtcRequestKind.None, DtcResponseKind.FaultCounters),
        new(0x15, "reportDTCWithPermanentStatus", DtcRequestKind.None, DtcResponseKind.StatusList, 1, 0, -1, true),
        new(0x16, "reportDTCExtDataRecordByRecordNumber", DtcRequestKind.RecordNumber, DtcResponseKind.RecordData),
        new(0x17, "reportUserDefMemoryDTCByStatusMask", DtcRequestKind.MemorySelectionAndMask, DtcResponseKind.StatusList, 2, 0, -1, true),
        new(0x18, "reportUserDefMemoryDTCSnapshotRecordByDTCNumber", DtcRequestKind.DtcAndRecord, DtcResponseKind.RecordData),
        new(0x19, "reportUserDefMemoryDTCExtDataRecordByDTCNumber", DtcRequestKind.DtcAndRecord, DtcResponseKind.RecordData),
        new(0x1A, "reportSupportedDTCExtDataRecord", DtcRequestKind.RecordNumber, DtcResponseKind.StatusList, 2, 0, -1, true),
        new(0x42, "reportWWHOBDDTCByMaskRecord", DtcRequestKind.FunctionalGroup, DtcResponseKind.StatusList, 4, 1, 3, true),
        new(0x55, "reportWWHOBDDTCWithPermanentStatus", DtcRequestKind.FunctionalGroup, DtcResponseKind.StatusList, 3, 0, 2, true),
        new(0x56, "reportDTCInformationByDTCReadinessGroupIdentifier", DtcRequestKind.FunctionalGroup, DtcResponseKind.StatusList, 4, 0, 2, true),
    ];

    private static readonly Dictionary<byte, DtcReportLayout> BySub = Rows.ToDictionary(row => row.SubFunction);

    public static IReadOnlyList<DtcReportLayout> All => Rows;

    public static DtcReportLayout? Find(byte subFunction) => BySub.GetValueOrDefault((byte)(subFunction & 0x7F));
}

/// <summary>One DTC entry of a parsed ReadDTCInformation response.</summary>
public sealed record DtcReportEntry(
    int Code,
    byte? Status,
    byte? Severity = null,
    byte? FunctionalUnit = null,
    byte? Counter = null,
    byte? RecordNumber = null)
{
    /// <summary>ISO 14229-1 fault detection counter interpreted as a signed value (-128..+127).</summary>
    public sbyte? SignedCounter => Counter is byte b ? unchecked((sbyte)b) : null;
}

/// <summary>Structured result of <see cref="DtcReportParser.Parse"/>.</summary>
public sealed record DtcReport(
    byte SubFunction,
    string Name,
    DtcResponseKind Kind,
    byte? AvailabilityMask,
    byte? FormatIdentifier,
    int? Count,
    IReadOnlyList<DtcReportEntry> Entries,
    IReadOnlyList<string> Issues,
    byte? FunctionalGroup = null)
{
    public DtcFormat? Format => FormatIdentifier is { } id ? DtcFormats.FromIdentifier(id) : null;
    public bool IsClean => Issues.Count == 0;
}

/// <summary>Parses the list / count part of a positive 0x59 response with <see cref="DtcReportCatalog"/>.
/// Never throws: odd lengths and truncation are reported as <see cref="DtcReport.Issues"/> and the partial
/// records that are fully present are still returned. Snapshot / extended-data payloads are not interpreted
/// here (see <see cref="DtcRecordDecoder"/>).</summary>
public static class DtcReportParser
{
    /// <param name="learnedFormat">DTCFormatIdentifier the tester learned earlier (list responses do not carry it).
    /// DTCs are three bytes in every format; a <see cref="DtcFormat.J1939"/> response whose length fits only four-byte
    /// DTCs is reported as an issue and yields no entries (see <see cref="DtcFormats.IsNonStandardJ1939Layout"/>).</param>
    public static DtcReport? Parse(ReadOnlySpan<byte> response, DtcFormat? learnedFormat = null)
    {
        if (response.Length < 2 || response[0] != 0x59) return null;
        var sub = (byte)(response[1] & 0x7F);
        var layout = DtcReportCatalog.Find(sub);
        if (layout is null)
            return new DtcReport(sub, string.Create(CultureInfo.InvariantCulture, $"sub 0x{sub:X2}"),
                DtcResponseKind.Other, null, null, null, [], ["Unknown ReadDTCInformation sub-function."]);

        var issues = new List<string>();
        var entries = new List<DtcReportEntry>();
        byte? availability = null;
        byte? format = null;
        int? count = null;
        var data = response;

        var nonStandard = DtcFormats.IsNonStandardJ1939Layout(data, learnedFormat);
        if (nonStandard)
        {
            issues.Add(DtcFormats.NonStandardLayoutNote);
            if (layout.Response == DtcResponseKind.StatusList)
            {
                var maskIndex = layout.SubFunction is 0x17 or 0x42 or 0x55 or 0x56 ? 3 : 2;
                if (layout.HasAvailabilityMask && data.Length > maskIndex) availability = data[maskIndex];
                if (layout.FormatOffset >= 0 && 2 + layout.FormatOffset < data.Length) format = data[2 + layout.FormatOffset];
            }
        }
        else switch (layout.Response)
        {
            case DtcResponseKind.Count:
                if (data.Length < 6)
                {
                    issues.Add($"Count response needs 6 bytes, got {data.Length}.");
                    if (data.Length > 2) availability = data[2];
                    if (data.Length > 3) format = data[3];
                    break;
                }
                availability = data[2];
                format = data[3];
                count = (data[4] << 8) | data[5];
                if (data.Length > 6) issues.Add($"{data.Length - 6} unexpected trailing byte(s) after the count.");
                break;

            case DtcResponseKind.StatusList:
                ParseStatusList(data, layout, entries, issues, out availability, out format);
                break;

            case DtcResponseKind.SnapshotIdentification:
            {
                var offset = 2;
                while (offset + 4 <= data.Length)
                {
                    entries.Add(new DtcReportEntry(Dtc3(data, offset), null, RecordNumber: data[offset + 3]));
                    offset += 4;
                }
                if (offset != data.Length) issues.Add($"{data.Length - offset} trailing byte(s) do not form a whole record.");
                break;
            }

            case DtcResponseKind.FaultCounters:
            {
                var offset = 2;
                while (offset + 4 <= data.Length)
                {
                    entries.Add(new DtcReportEntry(Dtc3(data, offset), null, Counter: data[offset + 3]));
                    offset += 4;
                }
                if (offset != data.Length) issues.Add($"{data.Length - offset} trailing byte(s) do not form a whole record.");
                break;
            }

            case DtcResponseKind.RecordData:
                ParseRecordHeader(data, layout, entries, issues);
                break;
        }

        // ISO 14229-1 sub-functions 0x42 / 0x55 / 0x56 carry the FunctionalGroupIdentifier right after the sub-function.
        byte? group = sub is 0x42 or 0x55 or 0x56 && data.Length > 2 ? data[2] : null;
        return new DtcReport(sub, layout.Name, layout.Response, availability, format, count, entries, issues, group);
    }

    private static void ParseStatusList(ReadOnlySpan<byte> data, DtcReportLayout layout,
        List<DtcReportEntry> entries, List<string> issues, out byte? availability, out byte? format)
    {
        availability = null;
        format = null;
        var prefixEnd = 2 + layout.Prefix;
        if (data.Length < prefixEnd)
        {
            issues.Add($"Response is shorter than its {layout.Prefix}-byte header.");
            if (data.Length > 2 && layout.HasAvailabilityMask) availability = data[2];
            return;
        }
        // 0x17 starts with a memory selection and 0x42/0x55/0x56 with a functional group: the mask follows it.
        var maskIndex = layout.SubFunction is 0x17 or 0x42 or 0x55 or 0x56 ? 3 : 2;
        if (layout.HasAvailabilityMask && maskIndex < prefixEnd) availability = data[maskIndex];
        if (layout.FormatOffset >= 0 && 2 + layout.FormatOffset < data.Length) format = data[2 + layout.FormatOffset];

        var recordLength = layout.Leading + 4;
        var offset = prefixEnd;
        while (offset + recordLength <= data.Length)
        {
            var at = offset + layout.Leading;
            entries.Add(new DtcReportEntry(Dtc3(data, at), data[at + 3],
                Severity: layout.Leading >= 1 ? data[offset] : null,
                FunctionalUnit: layout.Leading >= 2 ? data[offset + 1] : null));
            offset += recordLength;
        }
        if (offset != data.Length)
            issues.Add($"{data.Length - offset} trailing byte(s) do not form a whole {recordLength}-byte record.");
    }

    private static void ParseRecordHeader(ReadOnlySpan<byte> data, DtcReportLayout layout, 
        List<DtcReportEntry> entries, List<string> issues)
    {
        // Only the leading DTC and status are structural; the record bytes that follow depend on the catalog.
        var offset = layout.SubFunction switch
        {
            0x05 or 0x16 => 3, // record number first for 0x16; 0x05 starts with record number inside the record
            0x18 or 0x19 => 3, // memory selection
            _ => 2
        };
        if (layout.SubFunction == 0x05)
        {
            if (data.Length < 7) { issues.Add($"Stored-data record shorter than 5 bytes."); return; }
            entries.Add(new DtcReportEntry(Dtc3(data, 3), data[6], RecordNumber: data[2]));
            return;
        }
        if (layout.SubFunction == 0x16)
        {
            if (data.Length < 3) { issues.Add("Missing record number."); return; }
            if (data.Length >= 7) entries.Add(new DtcReportEntry(Dtc3(data, 3), data[6], RecordNumber: data[2]));
            else if (data.Length > 3) issues.Add("Truncated DTC and status record.");
            return;
        }
        if (data.Length < offset + 4)
        {
            if (data.Length > 2) issues.Add("Truncated DTC and status record.");
            return;
        }
        entries.Add(new DtcReportEntry(Dtc3(data, offset), data[offset + 3]));
    }

    private static int Dtc3(ReadOnlySpan<byte> data, int offset) =>
        (data[offset] << 16) | (data[offset + 1] << 8) | data[offset + 2];
}
