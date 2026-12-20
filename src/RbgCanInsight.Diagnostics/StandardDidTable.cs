using System.Globalization;
using System.Text;

namespace RbgCanInsight.Diagnostics;

public enum StandardDidEncoding
{
    Binary,
    Ascii,
    /// <summary>Packed BCD date: YYMMDD (3 bytes) or YYYYMMDD (4 bytes).</summary>
    DateBcd,
    /// <summary>Single byte diagnostic session identifier.</summary>
    SessionByte,
    /// <summary>Bit mask (one bit per functional unit).</summary>
    BitMask
}

/// <summary>A data identifier defined by ISO 14229-1 Annex C that can be decoded without a CDD/ODX catalog.
/// <paramref name="FixedLength"/> is the data length when the standard fixes it.</summary>
public sealed record StandardDidInfo(
    int Did,
    string Name,
    StandardDidEncoding Encoding,
    bool IsSensitive,
    int? FixedLength = null);

/// <summary>The outcome of decoding one standard DID value. Nothing is invented: unreadable or implausible bytes
/// stay hexadecimal and say why in <see cref="Note"/>.</summary>
public sealed record StandardDidValue(
    int Did,
    string Name,
    string Text,
    StandardDidEncoding Encoding,
    bool IsSensitive,
    bool IsPartial,
    bool IsPlausible,
    string Note,
    byte[] Raw)
{
    /// <summary>Text safe to share: sensitive identifiers (VIN, serial numbers) are masked; a VIN keeps its
    /// three-character manufacturer prefix.</summary>
    public string RedactedText => !IsSensitive
        ? Text
        : Did == StandardDidTable.Vin && Text.Length >= 3 && Encoding == StandardDidEncoding.Ascii
            ? Text[..3] + new string('*', Text.Length - 3)
            : new string('*', Math.Max(4, Text.Length));
}

/// <summary>Built-in decoding of the identification data identifiers (0xF180-0xF19F), the periodic (0xF200-0xF2FF) and
/// dynamically defined (0xF300-0xF3FF) ranges, OBD-mapped DIDs and the standard routine identifiers, for traces
/// without any diagnostic description file.</summary>
public static class StandardDidTable
{
    public const int ActiveDiagnosticSession = 0xF186;
    public const int Vin = 0xF190;

    private static readonly Dictionary<int, StandardDidInfo> Table = Build();

    private static Dictionary<int, StandardDidInfo> Build()
    {
        var list = new StandardDidInfo[]
        {
            new(0xF180, "BootSoftwareIdentification", StandardDidEncoding.Binary, false),
            new(0xF181, "ApplicationSoftwareIdentification", StandardDidEncoding.Binary, false),
            new(0xF182, "ApplicationDataIdentification", StandardDidEncoding.Binary, false),
            new(0xF183, "BootSoftwareFingerprint", StandardDidEncoding.Binary, false),
            new(0xF184, "ApplicationSoftwareFingerprint", StandardDidEncoding.Binary, false),
            new(0xF185, "ApplicationDataFingerprint", StandardDidEncoding.Binary, false),
            new(0xF186, "ActiveDiagnosticSession", StandardDidEncoding.SessionByte, false, 1),
            new(0xF187, "VehicleManufacturerSparePartNumber", StandardDidEncoding.Ascii, false),
            new(0xF188, "VehicleManufacturerEcuSoftwareNumber", StandardDidEncoding.Ascii, false),
            new(0xF189, "VehicleManufacturerEcuSoftwareVersionNumber", StandardDidEncoding.Ascii, false),
            new(0xF18A, "SystemSupplierIdentifier", StandardDidEncoding.Ascii, false),
            new(0xF18B, "EcuManufacturingDate", StandardDidEncoding.DateBcd, false),
            new(0xF18C, "EcuSerialNumber", StandardDidEncoding.Ascii, true),
            new(0xF18D, "SupportedFunctionalUnits", StandardDidEncoding.BitMask, false),
            new(0xF18E, "VehicleManufacturerKitAssemblyPartNumber", StandardDidEncoding.Ascii, false),
            new(0xF190, "VehicleIdentificationNumber", StandardDidEncoding.Ascii, true, 17),
            new(0xF191, "VehicleManufacturerEcuHardwareNumber", StandardDidEncoding.Ascii, false),
            new(0xF192, "SystemSupplierEcuHardwareNumber", StandardDidEncoding.Ascii, false),
            new(0xF193, "SystemSupplierEcuHardwareVersionNumber", StandardDidEncoding.Ascii, false),
            new(0xF194, "SystemSupplierEcuSoftwareNumber", StandardDidEncoding.Ascii, false),
            new(0xF195, "SystemSupplierEcuSoftwareVersionNumber", StandardDidEncoding.Ascii, false),
            new(0xF196, "ExhaustRegulationOrTypeApprovalNumber", StandardDidEncoding.Ascii, false),
            new(0xF197, "SystemNameOrEngineType", StandardDidEncoding.Ascii, false),
            new(0xF198, "RepairShopCodeOrTesterSerialNumber", StandardDidEncoding.Ascii, true),
            new(0xF199, "ProgrammingDate", StandardDidEncoding.DateBcd, false),
            new(0xF19A, "CalibrationRepairShopCodeOrCalibrationEquipmentSerialNumber", StandardDidEncoding.Ascii, true),
            new(0xF19B, "CalibrationDate", StandardDidEncoding.DateBcd, false),
            new(0xF19C, "CalibrationEquipmentSoftwareNumber", StandardDidEncoding.Ascii, false),
            new(0xF19D, "EcuInstallationDate", StandardDidEncoding.DateBcd, false),
            new(0xF19E, "OdxFile", StandardDidEncoding.Ascii, false),
            new(0xF19F, "Entity", StandardDidEncoding.Ascii, false)
        };
        return list.ToDictionary(info => info.Did);
    }

    public static IReadOnlyCollection<StandardDidInfo> All => Table.Values;

    public static bool TryGet(int did, out StandardDidInfo info) => Table.TryGetValue(did, out info!);

    /// <summary>0xF200-0xF2FF: the periodic data identifiers of service 0x2A (1-byte identifier = low byte).</summary>
    public static bool IsPeriodicDid(int did) => did is >= 0xF200 and <= 0xF2FF;

    /// <summary>0xF300-0xF3FF: the dynamically defined data identifiers of service 0x2C.</summary>
    public static bool IsDynamicDid(int did) => did is >= 0xF300 and <= 0xF3FF;

    /// <summary>0xF400-0xF4FF: an OBD PID (low byte) read through UDS.</summary>
    public static bool IsObdPidDid(int did) => did is >= 0xF400 and <= 0xF4FF;

    /// <summary>Name of a standard DID or DID range member; null when the identifier is not a standard one.</summary>
    public static string? NameOf(int did)
    {
        if (Table.TryGetValue(did, out var info)) return info.Name;
        if (IsPeriodicDid(did)) return $"PeriodicDataIdentifier 0x{did & 0xFF:X2}";
        if (IsDynamicDid(did)) return $"DynamicallyDefinedDataIdentifier 0x{did:X4}";
        if (IsObdPidDid(did)) return $"ObdPid 0x{did & 0xFF:X2}";
        if (did is >= 0xF600 and <= 0xF6FF) return $"ObdMonitorId 0x{did & 0xFF:X2}";
        if (did is >= 0xF800 and <= 0xF8FF) return $"ObdInfoType 0x{did & 0xFF:X2}";
        return null;
    }

    /// <summary>Decodes the data bytes (without DID) of a standard DID; null when the DID is not in the table.</summary>
    public static StandardDidValue? Decode(int did, ReadOnlySpan<byte> data)
    {
        if (!Table.TryGetValue(did, out var info)) return null;
        var raw = data.ToArray();
        var partial = info.FixedLength is { } fixedLength && raw.Length < fixedLength;
        var note = partial ? $"Only {raw.Length} of {info.FixedLength} bytes present." : string.Empty;
        if (info.FixedLength is { } expected && raw.Length > expected)
            note = $"{raw.Length - expected} byte(s) beyond the defined length of {expected}.";

        switch (info.Encoding)
        {
            case StandardDidEncoding.Ascii:
                return DecodeAscii(info, raw, partial, note);
            case StandardDidEncoding.DateBcd:
                return DecodeDate(info, raw, note);
            case StandardDidEncoding.SessionByte:
                if (raw.Length == 0) return Make(info, "", partial: true, plausible: false, note: "No data.", raw);
                return Make(info, SessionText(raw[0]), partial, true, note, raw);
            default:
                return Make(info, raw.Length == 0 ? "" : Hex(raw), partial, raw.Length > 0, note, raw);
        }
    }

    private static StandardDidValue DecodeAscii(StandardDidInfo info, byte[] raw, bool partial, string note)
    {
        var end = raw.Length;
        // Trailing padding that ECUs commonly use for fixed-size text fields.
        while (end > 0 && raw[end - 1] is 0x00 or 0xFF or 0x20) end--;
        var body = raw.AsSpan(0, end);
        var printable = body.Length > 0;
        foreach (var value in body)
            if (value is < 0x20 or > 0x7E) { printable = false; break; }
        if (!printable)
            return Make(info, raw.Length == 0 ? "" : Hex(raw), partial, false,
                raw.Length == 0 ? "No data." : "Not printable ASCII; shown as hexadecimal.", raw);
        var text = Encoding.ASCII.GetString(body);
        var plausible = true;
        if (info.Did == Vin)
        {
            if (!partial && !IsVinShape(text))
            {
                plausible = false;
                note = string.IsNullOrEmpty(note) ? "Not a 17-character VIN (I, O, Q are not allowed)." : note;
            }
        }
        return Make(info, text, partial, plausible, note, raw);
    }

    private static StandardDidValue DecodeDate(StandardDidInfo info, byte[] raw, string note)
    {
        if (raw.Length is not (3 or 4) || raw.Any(b => (b & 0x0F) > 9 || (b >> 4) > 9))
            return Make(info, raw.Length == 0 ? "" : Hex(raw), raw.Length is > 0 and < 3, false,
                raw.Length == 0 ? "No data." : "Not a packed BCD date; shown as hexadecimal.", raw);
        int Bcd(byte b) => (b >> 4) * 10 + (b & 0x0F);
        var year = raw.Length == 4 ? Bcd(raw[0]) * 100 + Bcd(raw[1]) : 2000 + Bcd(raw[0]);
        var month = Bcd(raw[^2]);
        var day = Bcd(raw[^1]);
        if (month is < 1 or > 12 || day is < 1 or > 31)
            return Make(info, Hex(raw), false, false, "BCD digits do not form a calendar date; shown as hexadecimal.", raw);
        var text = string.Create(CultureInfo.InvariantCulture, $"{year:D4}-{month:D2}-{day:D2}");
        return Make(info, text, false, true, raw.Length == 3 ? "Two-digit year read as 20YY." : note, raw);
    }

    private static string SessionText(byte value) => value switch
    {
        0x01 => "defaultSession (0x01)",
        0x02 => "programmingSession (0x02)",
        0x03 => "extendedDiagnosticSession (0x03)",
        0x04 => "safetySystemDiagnosticSession (0x04)",
        _ => $"session 0x{value:X2}"
    };

    private static StandardDidValue Make(StandardDidInfo info, string text, bool partial, bool plausible,
        string note, byte[] raw) =>
        new(info.Did, info.Name, text, info.Encoding, info.IsSensitive, partial, plausible, note, raw);

    /// <summary>17 characters of A-Z and 0-9 without I, O and Q.</summary>
    public static bool IsVinShape(string text)
    {
        if (text.Length != 17) return false;
        foreach (var c in text)
            if (!(c is >= '0' and <= '9' || c is >= 'A' and <= 'Z') || c is 'I' or 'O' or 'Q') return false;
        return true;
    }

    private static string Hex(ReadOnlySpan<byte> data) =>
        string.Join(' ', data.ToArray().Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));

    // ------------------------------------------------------------------------------------------ routines

    /// <summary>Name of a standard routine identifier (ISO 14229-1 Annex F); null when not standard.</summary>
    public static string? RoutineName(int routineId) => routineId switch
    {
        0xFF00 => "EraseMemory",
        0xFF01 => "CheckProgrammingDependencies",
        0xFF02 => "EraseMirrorMemoryDtcs",
        0xE200 => "DeployLoopRoutine",
        0xE201 => "ExecuteSpl",
        >= 0x0100 and <= 0x01FF => $"TachographTest 0x{routineId:X4}",
        >= 0xE000 and <= 0xE1FF => $"ObdTest 0x{routineId:X4}",
        _ => null
    };
}
