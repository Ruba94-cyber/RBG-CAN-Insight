namespace RbgCanInsight.Analysis.E2E;

/// <summary>
/// Writes the E2E fields (counter, length, data ID, CRC) of a payload so that <see cref="E2eChecker"/> accepts it.
/// Used to build synthetic traces for tests and fixtures; the checker itself never modifies data.
/// </summary>
public static class E2eProtector
{
    public static byte[] Protect(E2eConfig config, byte[] payload, long counter)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(payload);
        var p = new byte[config.PayloadLength];
        Array.Copy(payload, p, Math.Min(payload.Length, p.Length));
        switch (config.Profile)
        {
            case E2eProfile.P04:
            case E2eProfile.P06:
            case E2eProfile.P07:
            {
                var l = E2eWideLayout.Of(config.Profile);
                var h = config.HeaderByteOffset;
                E2eWideLayout.WriteBigEndian(p, h + l.Length, l.LengthBytes, (ulong)config.PayloadLength);
                E2eWideLayout.WriteBigEndian(p, h + l.Counter, l.CounterBytes, (ulong)counter);
                if (l.DataIdBytes > 0) E2eWideLayout.WriteBigEndian(p, h + l.DataId, l.DataIdBytes, config.EffectiveDataId);
                var crc = config.Profile switch
                {
                    E2eProfile.P04 => E2eCrc.Profile4(p, h),
                    E2eProfile.P06 => E2eCrc.Profile6(p, h, config.DataId),
                    _ => E2eCrc.Profile7(p, h)
                };
                E2eWideLayout.WriteBigEndian(p, h + l.Crc, l.CrcBytes, crc);
                return p;
            }
            case E2eProfile.P05:
            {
                SetNibbleOrByte(config, p, counter);
                var crcByte = config.CrcBitOffset / 8;
                var crc = E2eCrc.Profile5(p, crcByte, config.DataId);
                p[crcByte] = (byte)crc;
                p[crcByte + 1] = (byte)(crc >> 8);
                return p;
            }
            default:
            {
                SetNibbleOrByte(config, p, counter);
                var crcByte = config.CrcBitOffset / 8;
                if (config.Profile == E2eProfile.P11)
                {
                    if (config.P11DataIdMode == E2eP11DataIdMode.Nibble)
                    {
                        var nibbleIndex = config.CounterBitOffset / 8;
                        var shift = config.CounterBitOffset % 8 == 0 ? 4 : 0;
                        p[nibbleIndex] = (byte)((p[nibbleIndex] & ~(0xF << shift)) | (((config.DataId >> 8) & 0xF) << shift));
                    }
                    p[crcByte] = E2eCrc.Profile11(p, crcByte, config.DataId, config.P11DataIdMode);
                }
                else if (config.Profile == E2eProfile.P01)
                    p[crcByte] = E2eCrc.Profile1(p, crcByte, config.DataId, config.P1DataIdMode, (int)counter);
                else
                    p[crcByte] = E2eCrc.Profile2(p, crcByte,
                        config.P2DataIdList != null ? config.P2DataIdList[counter & 0xF] : (byte)(config.DataId & 0xFF));
                return p;
            }
        }
    }

    private static void SetNibbleOrByte(E2eConfig c, byte[] p, long counter)
    {
        var index = c.CounterBitOffset / 8;
        if (c.Profile == E2eProfile.P05) p[index] = (byte)counter;
        else if (c.CounterBitOffset % 8 == 0) p[index] = (byte)((p[index] & 0xF0) | (int)(counter & 0x0F));
        else p[index] = (byte)((p[index] & 0x0F) | (int)((counter & 0x0F) << 4));
    }
}
