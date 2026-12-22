namespace RbgCanInsight.DiagData;

/// <summary>Packed-BCD helper for callers that decode wider BCD fields from raw bytes (the field layer converts
/// whole-nibble BCD up to 64 bit itself since R3-09).</summary>
public static class CddBcd
{
    /// <summary>Decodes big-endian packed BCD (two digits per byte, high nibble first, at most 9 bytes).
    /// A nibble above 9 makes the value invalid (false): it must stay raw.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> bytes, out long value) => CddConversion.TryDecodeBcd(bytes, out value);
}
