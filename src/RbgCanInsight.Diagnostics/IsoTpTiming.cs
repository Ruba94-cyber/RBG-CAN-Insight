using System.Globalization;

namespace RbgCanInsight.Diagnostics;

/// <summary>ISO 15765-2 timing constants and the STmin / flow-status encodings.</summary>
public static class IsoTpTiming
{
    /// <summary>Default N_Bs / N_Cr / N_As / N_Ar timeout: 1000 ms (ISO 15765-2 table 16).</summary>
    public const long DefaultTimeoutNanoseconds = 1_000_000_000L;

    /// <summary>STmin value a receiver must assume for reserved encodings (127 ms).</summary>
    public const long ReservedStMinFallbackNanoseconds = 127_000_000L;

    /// <summary>True for the encodings defined by the standard: 0x00-0x7F (milliseconds) and 0xF1-0xF9
    /// (100 to 900 microseconds).</summary>
    public static bool IsDefinedStMin(byte raw) => raw <= 0x7F || raw is >= 0xF1 and <= 0xF9;

    /// <summary>Minimum separation time in nanoseconds. Reserved encodings (0x80-0xF0, 0xFA-0xFF) decode to the
    /// 127 ms the standard prescribes for a receiver and set <paramref name="reserved"/>.</summary>
    public static long DecodeStMinNanoseconds(byte raw, out bool reserved)
    {
        reserved = !IsDefinedStMin(raw);
        if (raw <= 0x7F) return raw * 1_000_000L;
        if (raw is >= 0xF1 and <= 0xF9) return (raw - 0xF0) * 100_000L;
        return ReservedStMinFallbackNanoseconds;
    }

    public static string FormatStMin(byte raw)
    {
        var ns = DecodeStMinNanoseconds(raw, out var reserved);
        var text = ns % 1_000_000L == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{ns / 1_000_000L} ms")
            : string.Create(CultureInfo.InvariantCulture, $"{ns / 1_000L} us");
        return reserved ? $"reserved 0x{raw:X2} (treated as {text})" : text;
    }

    public static string FlowStatusName(int status) => status switch
    {
        0 => "ContinueToSend",
        1 => "Wait",
        2 => "Overflow",
        _ => $"invalid ({status})"
    };

    /// <summary>The CAN FD data lengths that exist on the wire.</summary>
    public static bool IsValidCanFdLength(int length) =>
        length <= 8 || length is 12 or 16 or 20 or 24 or 32 or 48 or 64;
}
