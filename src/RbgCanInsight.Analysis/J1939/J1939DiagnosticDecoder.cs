using System.Buffers.Binary;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis;

public enum J1939LampState { Off = 0, On = 1, Reserved = 2, NotAvailable = 3 }

/// <summary>Lamp status: each lamp is a 2-bit field (state byte 1, flash byte 2 of DM1/DM2).</summary>
public sealed record J1939LampStatus(
    J1939LampState MalfunctionIndicator, J1939LampState RedStop,
    J1939LampState AmberWarning, J1939LampState Protect,
    byte RawStatusByte, byte RawFlashByte);

public sealed record J1939Dtc(int Spn, int Fmi, bool ConversionMethod, int OccurrenceCount, string FmiDescription);

public sealed record J1939DiagnosticMessage(
    uint Pgn, J1939LampStatus Lamps, IReadOnlyList<J1939Dtc> Dtcs, bool NoDtcs, int PaddingGroupsIgnored);

public sealed record J1939Name(
    ulong Raw, bool ArbitraryAddressCapable, int IndustryGroup, string IndustryGroupName,
    int VehicleSystemInstance, int VehicleSystem, int Function, int FunctionInstance,
    int EcuInstance, int ManufacturerCode, int IdentityNumber);

public sealed record J1939AddressClaim(byte ClaimedAddress, J1939Name Name);

public enum J1939AckControl { Positive = 0, Negative = 1, AccessDenied = 2, CannotRespond = 3, Unknown = 255 }

/// <summary>PGN 0xE800 acknowledgment: control byte, group function, the address that was (negatively)
/// acknowledged (byte 5) and the PGN the acknowledgment is about (bytes 6-8).</summary>
public sealed record J1939Acknowledgment(
    J1939AckControl Control, byte GroupFunction, byte AddressAcknowledged, uint Pgn)
{
    public bool IsPositive => Control == J1939AckControl.Positive;
}

/// <summary>DM5 diagnostic readiness 1: counts of active and previously active DTCs (0xFF = not available).</summary>
public sealed record J1939Dm5(byte? ActiveDtcCount, byte? PreviouslyActiveDtcCount, byte ObdCompliance);

public static class J1939DiagnosticDecoder
{
    public const uint Dm1Pgn = 0xFECA;
    public const uint Dm2Pgn = 0xFECB;
    public const uint AddressClaimPgn = 0xEE00;
    public const uint Dm3Pgn = 0xFECC;
    public const uint Dm5Pgn = 0xFECE;
    public const uint Dm11Pgn = 0xFED3;
    public const uint Dm13Pgn = 0xDF00;
    public const uint Dm4Pgn = 0xFECD;
    public const uint Dm6Pgn = 0xFECF;
    public const uint Dm12Pgn = 0xFED4;
    public const uint Dm19Pgn = 0xD300;
    public const uint Dm20Pgn = 0xC200;
    public const uint Dm21Pgn = 0xC100;
    public const uint Dm22Pgn = 0xC300;
    public const uint Dm23Pgn = 0xFDB5;
    public const uint Dm27Pgn = 0xFD82;
    public const uint RequestPgn = 0xEA00;
    public const uint AcknowledgmentPgn = 0xE800;

    /// <summary>Short label of a diagnostic-message PGN ("DM3"), or null when it is not one this decoder tracks.</summary>
    public static string? DmLabel(uint pgn) => J1939Catalog.Normalize(pgn) switch
    {
        Dm1Pgn => "DM1", Dm2Pgn => "DM2", Dm3Pgn => "DM3", Dm5Pgn => "DM5", Dm11Pgn => "DM11", Dm13Pgn => "DM13",
        Dm23Pgn => "DM23", Dm4Pgn => "DM4", Dm12Pgn => "DM12",
        _ => null
    };

    /// <summary>True for PGNs that use the DM1 payload layout (two lamp bytes then 4-byte DTCs): DM1, DM2, DM6,
    /// DM12, DM23 and DM27 (SAE J1939-73).</summary>
    public static bool IsDtcListPgn(uint pgn) =>
        J1939Catalog.Normalize(pgn) is Dm1Pgn or Dm2Pgn or Dm6Pgn or Dm12Pgn or Dm23Pgn or Dm27Pgn;

    /// <summary>Decodes an acknowledgment payload (8 bytes). Returns false for any other length.</summary>
    public static bool TryDecodeAck(ReadOnlySpan<byte> payload, out J1939Acknowledgment? ack)
    {
        ack = null;
        if (payload.Length != 8) return false;
        var control = payload[0] <= 3 ? (J1939AckControl)payload[0] : J1939AckControl.Unknown;
        ack = new J1939Acknowledgment(control, payload[1], payload[4],
            (uint)(payload[5] | (payload[6] << 8) | (payload[7] << 16)));
        return true;
    }

    /// <summary>Decodes the requested PGN of a Request (PGN 0xEA00) payload: three bytes, least significant first.</summary>
    public static bool TryDecodeRequest(ReadOnlySpan<byte> payload, out uint requestedPgn)
    {
        requestedPgn = 0;
        if (payload.Length < 3) return false;
        requestedPgn = (uint)(payload[0] | (payload[1] << 8) | ((payload[2] & 0x03) << 16));
        return true;
    }

    public static bool TryDecodeDm5(ReadOnlySpan<byte> payload, out J1939Dm5? dm5)
    {
        dm5 = null;
        if (payload.Length != 8) return false;
        dm5 = new J1939Dm5(payload[0] == 0xFF ? null : payload[0], payload[1] == 0xFF ? null : payload[1], payload[2]);
        return true;
    }

    internal static readonly string[] FmiNames =
    [
        "Data valid but above normal operational range - most severe",
        "Data valid but below normal operational range - most severe",
        "Data erratic, intermittent or incorrect",
        "Voltage above normal or shorted to high source",
        "Voltage below normal or shorted to low source",
        "Current below normal or open circuit",
        "Current above normal or grounded circuit",
        "Mechanical system not responding or out of adjustment",
        "Abnormal frequency, pulse width or period",
        "Abnormal update rate",
        "Abnormal rate of change",
        "Root cause not known",
        "Bad intelligent device or component",
        "Out of calibration",
        "Special instructions",
        "Data valid but above normal operating range - least severe",
        "Data valid but above normal operating range - moderately severe",
        "Data valid but below normal operating range - least severe",
        "Data valid but below normal operating range - moderately severe",
        "Received network data in error",
        "Data drifted high",
        "Data drifted low",
        "Reserved (22)", "Reserved (23)", "Reserved (24)", "Reserved (25)",
        "Reserved (26)", "Reserved (27)", "Reserved (28)", "Reserved (29)",
        "Reserved (30)", "Condition exists"
    ];

    public static bool TryDecodeDm1(ReadOnlySpan<byte> payload, out J1939DiagnosticMessage? message) =>
        TryDecode(Dm1Pgn, payload, out message);

    public static bool TryDecodeDm2(ReadOnlySpan<byte> payload, out J1939DiagnosticMessage? message) =>
        TryDecode(Dm2Pgn, payload, out message);

    /// <summary>
    /// Decodes DM1/DM2 per SAE J1939-73: 2 lamp bytes then 4-byte DTC groups. Trailing 0xFF
    /// padding (partial group or whole 0xFFFFFFFF group) is ignored; any other trailing bytes
    /// make the payload invalid (returns false) rather than being guessed.
    /// </summary>
    public static bool TryDecode(uint pgn, ReadOnlySpan<byte> payload, out J1939DiagnosticMessage? message)
    {
        message = null;
        if (!IsDtcListPgn(pgn)) return false;
        pgn = J1939Catalog.Normalize(pgn);
        if (payload.Length < 2) return false;
        var rest = payload[2..];
        var full = rest.Length / 4;
        var tail = rest[(full * 4)..];
        // Zero padding is accepted only after "SPN 0 FMI 0", which says that no DTC is active.
        var empty = full > 0 && rest[..4].IndexOfAnyExcept((byte)0) < 0;
        foreach (var b in tail) if (b != 0xFF && !(empty && b == 0)) return false;

        var dtcs = new List<J1939Dtc>();
        var padding = 0;
        for (var g = 0; g < full; g++)
        {
            var d = rest.Slice(g * 4, 4);
            if (d[0] == 0xFF && d[1] == 0xFF && d[2] == 0xFF && d[3] == 0xFF) { padding++; continue; }
            var spn = d[0] | (d[1] << 8) | ((d[2] >> 5) << 16);
            var fmi = d[2] & 0x1F;
            dtcs.Add(new J1939Dtc(spn, fmi, (d[3] & 0x80) != 0, d[3] & 0x7F, FmiNames[fmi]));
        }
        // "No DTCs": a single SPN 0 / FMI 0 / OC 0 group.
        var none = dtcs.Count == 1 && dtcs[0] is { Spn: 0, Fmi: 0, OccurrenceCount: 0, ConversionMethod: false };
        if (none) dtcs.Clear();

        var s = payload[0];
        var fl = payload[1];
        var lamps = new J1939LampStatus(
            (J1939LampState)((s >> 6) & 3), (J1939LampState)((s >> 4) & 3),
            (J1939LampState)((s >> 2) & 3), (J1939LampState)(s & 3), s, fl);
        message = new J1939DiagnosticMessage(pgn, lamps, dtcs, none, padding);
        return true;
    }

    /// <summary>Decodes an 8-byte NAME (little-endian) per J1939-81.</summary>
    public static bool TryDecodeName(ReadOnlySpan<byte> payload, out J1939Name? name)
    {
        name = null;
        if (payload.Length != 8) return false;
        var v = BinaryPrimitives.ReadUInt64LittleEndian(payload);
        var industry = (int)((v >> 60) & 7);
        name = new J1939Name(v, (v >> 63) != 0, industry, IndustryName(industry),
            (int)((v >> 56) & 0xF), (int)((v >> 49) & 0x7F), (int)((v >> 40) & 0xFF),
            (int)((v >> 35) & 0x1F), (int)((v >> 32) & 7), (int)((v >> 21) & 0x7FF), (int)(v & 0x1FFFFF));
        return true;
    }

    public static J1939Name? DecodeAddressClaim(ReadOnlySpan<byte> payload) =>
        TryDecodeName(payload, out var n) ? n : null;

    /// <summary>Decodes an address-claim frame (PGN 0xEE00); the claimed address is the frame's source address.</summary>
    public static J1939AddressClaim? DecodeAddressClaim(CanFrame frame)
    {
        if (!frame.IsExtended || frame.Flags.HasFlag(CanFrameFlags.Remote) || frame.IsError ||
            RbgCanInsight.Dbc.J1939.ExtractPgn(frame.Identifier) != AddressClaimPgn)
            return null;
        return TryDecodeName(frame.GetPayload(), out var n) ? new J1939AddressClaim((byte)(frame.Identifier & 0xFF), n!) : null;
    }

    private static string IndustryName(int g) => g switch
    {
        0 => "Global", 1 => "On-Highway", 2 => "Agricultural and Forestry", 3 => "Construction",
        4 => "Marine", 5 => "Industrial-Process Control", _ => "Reserved"
    };
}
