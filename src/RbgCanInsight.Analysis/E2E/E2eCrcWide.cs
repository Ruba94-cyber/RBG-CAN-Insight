namespace RbgCanInsight.Analysis.E2E;

/// <summary>
/// CRC primitives and header layouts of the AUTOSAR E2E profiles 4, 6, 7 and 11 (AUTOSAR PRS_E2EProtocol and
/// AUTOSAR SWS_CRCLibrary). Every polynomial is a named constant; the tests verify each algorithm against the
/// published check value of the ASCII string "123456789".
/// </summary>
public static partial class E2eCrc
{
    /// <summary>CRC-32P4 (SWS_CRCLibrary, used by E2E profile 4): polynomial 0xF4ACFB13, init 0xFFFFFFFF,
    /// input and output reflected, final XOR 0xFFFFFFFF. Check value of "123456789": 0x1697D06A.</summary>
    public const uint Crc32P4Polynomial = 0xF4ACFB13u;
    public const uint Crc32P4ReflectedPolynomial = 0xC8DF352Fu; // Crc32P4Polynomial bit-reversed
    public const uint Crc32P4Check = 0x1697D06Au;

    /// <summary>CRC-64 (SWS_CRCLibrary, E2E profile 7; CRC-64/XZ): polynomial 0x42F0E1EBA9EA3693, init and final XOR
    /// all ones, input and output reflected. Check value of "123456789": 0x995DC9BBDF1939FA.</summary>
    public const ulong Crc64Polynomial = 0x42F0E1EBA9EA3693UL;
    public const ulong Crc64ReflectedPolynomial = 0xC96C5795D7870F42UL; // Crc64Polynomial bit-reversed
    public const ulong Crc64Check = 0x995DC9BBDF1939FAUL;

    /// <summary>CRC-16 for profile 6 (SWS_CRCLibrary CRC16, 0x1021, init 0xFFFF, no reflection, no final XOR); check 0x29B1.</summary>
    public const ushort Crc16Polynomial = 0x1021;
    public const ushort Crc16Check = 0x29B1;

    /// <summary>CRC-8H2F for profile 11 (SWS_CRCLibrary CRC8H2F, 0x2F, init 0xFF, final XOR 0xFF); check 0xDF.</summary>
    public const byte Crc8H2FPolynomial = 0x2F;
    public const byte Crc8H2FCheck = 0xDF;

    /// <summary>Header sizes in bytes.</summary>
    public const int P04HeaderBytes = 12, P06HeaderBytes = 5, P07HeaderBytes = 20;

    public static uint Crc32P4Update(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ Crc32P4ReflectedPolynomial : crc >> 1;
        }
        return crc;
    }

    public static uint Crc32P4(ReadOnlySpan<byte> data) => Crc32P4Update(0xFFFFFFFFu, data) ^ 0xFFFFFFFFu;

    public static ulong Crc64Update(ulong crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ Crc64ReflectedPolynomial : crc >> 1;
        }
        return crc;
    }

    public static ulong Crc64(ReadOnlySpan<byte> data) => Crc64Update(ulong.MaxValue, data) ^ ulong.MaxValue;

    /// <summary>Profile 4 CRC over the payload without the 4-byte CRC field (which sits at header offset 8).</summary>
    public static uint Profile4(byte[] payload, int headerByte)
    {
        var crcByte = headerByte + 8;
        var crc = Crc32P4Update(0xFFFFFFFFu, payload.AsSpan(0, crcByte));
        crc = Crc32P4Update(crc, payload.AsSpan(crcByte + 4));
        return crc ^ 0xFFFFFFFFu;
    }

    /// <summary>Profile 6 CRC: payload without the 2-byte CRC field (header offset 0), then the 16-bit data ID
    /// (low byte first), which is configuration and not transmitted.</summary>
    public static ushort Profile6(byte[] payload, int headerByte, ushort dataId)
    {
        ushort crc = 0xFFFF;
        crc = Crc16Update(crc, Crc16Polynomial, payload.AsSpan(0, headerByte));
        crc = Crc16Update(crc, Crc16Polynomial, payload.AsSpan(headerByte + 2));
        return Crc16Update(crc, Crc16Polynomial, new[] { (byte)(dataId & 0xFF), (byte)(dataId >> 8) });
    }

    /// <summary>Profile 7 CRC over the payload without the 8-byte CRC field (header offset 0).</summary>
    public static ulong Profile7(byte[] payload, int headerByte)
    {
        var crc = Crc64Update(ulong.MaxValue, payload.AsSpan(0, headerByte));
        crc = Crc64Update(crc, payload.AsSpan(headerByte + 8));
        return crc ^ ulong.MaxValue;
    }

    /// <summary>Profile 11 CRC: payload without the CRC byte, then the data-ID low byte and either the high byte
    /// (<see cref="E2eP11DataIdMode.Both"/>) or 0x00 (<see cref="E2eP11DataIdMode.Nibble"/>).</summary>
    /// <remarks>
    /// UNVERIFIED against the AUTOSAR PRS_E2EProtocol / SWS_E2ELibrary text (not available when this was written).
    /// Internal consistency check: the data-ID byte order here is low byte then high byte (or 0x00 in Nibble mode), the
    /// same low/high order as <see cref="E2eCrc.Profile1"/> in Both mode. The position differs, though: P01 feeds the data ID
    /// BEFORE the payload, P02 (<see cref="E2eCrc.Profile2"/>) feeds it AFTER the payload, and this method follows P02 (after).
    /// If a real P11 capture fails the CRC while the counter and data ID are right, try data ID first (as P01) before
    /// suspecting the byte order; confirm against a reference implementation or a known-good frame.
    /// </remarks>
    public static byte Profile11(byte[] payload, int crcByte, ushort dataId, E2eP11DataIdMode mode)
    {
        byte crc = 0xFF;
        for (var i = 0; i < payload.Length; i++)
            if (i != crcByte) crc = Crc8Update(crc, Crc8H2FPolynomial, new[] { payload[i] });
        crc = Crc8Update(crc, Crc8H2FPolynomial, new[] { (byte)(dataId & 0xFF) });
        crc = Crc8Update(crc, Crc8H2FPolynomial, new[] { mode == E2eP11DataIdMode.Both ? (byte)(dataId >> 8) : (byte)0 });
        return (byte)(crc ^ 0xFF);
    }
}

/// <summary>Header field positions (bytes, relative to the header start) and big-endian accessors of profiles 4, 6, 7.</summary>
public readonly record struct E2eWideLayout(int Length, int LengthBytes, int Counter, int CounterBytes, int Crc, int CrcBytes,
    int DataId, int DataIdBytes, int HeaderBytes)
{
    public static E2eWideLayout Of(E2eProfile profile) => profile switch
    {
        E2eProfile.P04 => new(0, 2, 2, 2, 8, 4, 4, 4, E2eCrc.P04HeaderBytes),
        E2eProfile.P06 => new(2, 2, 4, 1, 0, 2, -1, 0, E2eCrc.P06HeaderBytes),
        E2eProfile.P07 => new(8, 4, 12, 4, 0, 8, 16, 4, E2eCrc.P07HeaderBytes),
        _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, "Not a wide E2E profile.")
    };

    public static ulong ReadBigEndian(ReadOnlySpan<byte> data, int offset, int count)
    {
        ulong value = 0;
        for (var i = 0; i < count; i++) value = (value << 8) | data[offset + i];
        return value;
    }

    public static void WriteBigEndian(Span<byte> data, int offset, int count, ulong value)
    {
        for (var i = count - 1; i >= 0; i--) { data[offset + i] = (byte)value; value >>= 8; }
    }

    public ulong CounterModulus => CounterBytes >= 8 ? 0 : 1UL << (8 * CounterBytes);
}
