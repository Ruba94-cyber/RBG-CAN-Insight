using System.Globalization;

namespace RbgCanInsight.Analysis;

/// <summary>Command of a DM14 memory access request.</summary>
public enum J1939MemoryCommand { Erase = 0, Read = 1, Write = 2, StatusRequest = 3, OperationCompleted = 4, OperationFailed = 5, BootLoad = 6, EdcpGeneration = 7, Unknown = 255 }

/// <summary>DM14 memory access request. <see cref="Raw"/> always holds the original bytes; a command or pointer
/// type that is not in the tables below keeps its numeric value and is flagged, never guessed.</summary>
public sealed record J1939Dm14(
    J1939MemoryCommand Command, byte RawCommand, string CommandName, bool CommandKnown,
    int PointerType, string PointerTypeName, bool PointerTypeKnown,
    int Length, int UserLevel, uint Address, ushort Key, byte[] Raw)
{
    public string LayoutNote => J1939MemoryAccessDecoders.LayoutNote;
}

/// <summary>DM15 memory access response (status, error indicator and EDCP extension).</summary>
public sealed record J1939Dm15(
    byte RawStatus, string StatusName, bool StatusKnown, int Length, uint ErrorIndicator, bool HasError,
    byte EdcpExtension, byte[] Raw)
{
    public string LayoutNote => J1939MemoryAccessDecoders.LayoutNote;
}

/// <summary>DM16 binary data transfer: a length byte then raw data. The data is never interpreted.</summary>
public sealed record J1939Dm16(int DeclaredLength, byte[] Data, int PaddingBytes, bool Truncated, byte[] Raw)
{
    public bool LengthMatches => !Truncated && DeclaredLength == Data.Length;
    public string LayoutNote => J1939MemoryAccessDecoders.LayoutNote;
}

/// <summary>Decoders for the J1939-73 memory access messages DM14 (request), DM15 (response) and DM16 (binary
/// data transfer). The PGNs come from <see cref="J1939Catalog"/> (single source). The field layout is
/// reconstructed from public descriptions of SAE J1939-73 and has NOT been verified against the licensed
/// standard: every result carries <see cref="LayoutNote"/>. Payloads that do not fit return false; nothing is
/// written or interpreted beyond naming the fields.</summary>
public static class J1939MemoryAccessDecoders
{
    public const string LayoutNote = "layout per J1939-73, not verified";

    public const uint Dm14Pgn = J1939Catalog.Dm14Pgn;
    public const uint Dm15Pgn = J1939Catalog.Dm15Pgn;
    public const uint Dm16Pgn = J1939Catalog.Dm16Pgn;

    /// <summary>Request PGN value (0xD900 style, PDU1) for a DM14 / DM15 / DM16 message.</summary>
    public static uint RequestPgn(string dm) => dm switch
    {
        "DM14" => Dm14Pgn, "DM15" => Dm15Pgn, "DM16" => Dm16Pgn,
        _ => throw new ArgumentOutOfRangeException(nameof(dm))
    };

    public static string CommandText(byte raw) => raw switch
    {
        0 => "erase", 1 => "read", 2 => "write", 3 => "status request", 4 => "operation completed",
        5 => "operation failed", 6 => "boot load", 7 => "EDC parameter generation",
        _ => string.Create(CultureInfo.InvariantCulture, $"unknown command {raw}")
    };

    public static string PointerTypeText(int value) => value switch
    {
        0 => "direct address", 1 => "spatial address",
        _ => string.Create(CultureInfo.InvariantCulture, $"unknown pointer type {value}")
    };

    public static string StatusText(byte raw) => raw switch
    {
        0 => "proceed", 1 => "busy", 2 => "operation completed", 3 => "operation failed",
        _ => string.Create(CultureInfo.InvariantCulture, $"unknown status {raw}")
    };

    /// <summary>DM14 (8 bytes): byte 0 bits 0-3 command, bits 4-5 pointer type; bytes 1-2 length (11 bits) and
    /// user level (byte 2 bits 4-7); bytes 3-5 address (little endian); bytes 6-7 key (little endian).</summary>
    public static bool TryDecodeDm14(ReadOnlySpan<byte> payload, out J1939Dm14? dm14)
    {
        dm14 = null;
        if (payload.Length != 8) return false;
        var cmd = (byte)(payload[0] & 0x0F);
        var pointer = (payload[0] >> 4) & 0x03;
        var known = cmd <= 7;
        dm14 = new J1939Dm14(known ? (J1939MemoryCommand)cmd : J1939MemoryCommand.Unknown, cmd, CommandText(cmd), known,
            pointer, PointerTypeText(pointer), pointer <= 1,
            payload[1] | ((payload[2] & 0x07) << 8), payload[2] >> 4,
            (uint)(payload[3] | (payload[4] << 8) | (payload[5] << 16)),
            (ushort)(payload[6] | (payload[7] << 8)), payload.ToArray());
        return true;
    }

    /// <summary>DM15 (8 bytes): byte 0 bits 0-3 status; bytes 1-2 length (11 bits); bytes 3-5 error indicator
    /// (0xFFFFFF = none); byte 6 EDCP extension; byte 7 reserved.</summary>
    public static bool TryDecodeDm15(ReadOnlySpan<byte> payload, out J1939Dm15? dm15)
    {
        dm15 = null;
        if (payload.Length != 8) return false;
        var status = (byte)(payload[0] & 0x0F);
        var error = (uint)(payload[3] | (payload[4] << 8) | (payload[5] << 16));
        dm15 = new J1939Dm15(status, StatusText(status), status <= 3, payload[1] | ((payload[2] & 0x07) << 8),
            error, error != 0xFFFFFF, payload[6], payload.ToArray());
        return true;
    }

    /// <summary>DM16: byte 0 declared data length, then the data. Bytes beyond the declared length must be 0xFF
    /// padding, otherwise they are treated as data (and the length mismatch is visible).</summary>
    public static bool TryDecodeDm16(ReadOnlySpan<byte> payload, out J1939Dm16? dm16)
    {
        dm16 = null;
        if (payload.Length < 1) return false;
        var declared = payload[0];
        var available = payload.Length - 1;
        var take = Math.Min(declared, available);
        var rest = payload[(1 + take)..];
        var padding = true;
        foreach (var b in rest) if (b != 0xFF) { padding = false; break; }
        var data = padding ? payload.Slice(1, take) : payload[1..];
        dm16 = new J1939Dm16(declared, data.ToArray(), padding ? rest.Length : 0, declared > available, payload.ToArray());
        return true;
    }
}
