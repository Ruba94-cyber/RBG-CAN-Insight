namespace RbgCanInsight.Analysis.E2E;

/// <summary>CRC primitives for AUTOSAR E2E (non-reflected, MSB first).</summary>
public static partial class E2eCrc
{
    public static byte Crc8Update(byte crc, byte poly, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (crc & 0x80) != 0 ? (byte)((crc << 1) ^ poly) : (byte)(crc << 1);
        }
        return crc;
    }

    public static ushort Crc16Update(ushort crc, ushort poly, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            crc ^= (ushort)(b << 8);
            for (var i = 0; i < 8; i++) crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ poly) : (ushort)(crc << 1);
        }
        return crc;
    }

    /// <summary>CRC-8 0x1D, init 0xFF, xorout 0xFF (check '123456789' = 0x4B).</summary>
    public static byte Crc8_1D(ReadOnlySpan<byte> data) => (byte)(Crc8Update(0xFF, 0x1D, data) ^ 0xFF);

    /// <summary>CRC-8 0x2F, init 0xFF, xorout 0xFF (check '123456789' = 0xDF).</summary>
    public static byte Crc8_2F(ReadOnlySpan<byte> data) => (byte)(Crc8Update(0xFF, 0x2F, data) ^ 0xFF);

    /// <summary>CRC-16 0x1021, init 0xFFFF, no xorout (check '123456789' = 0x29B1).</summary>
    public static ushort Crc16_1021(ReadOnlySpan<byte> data) => Crc16Update(0xFFFF, 0x1021, data);

    private static byte Crc8UpdateByte(byte crc, byte poly, byte b)
    {
        crc ^= b;
        for (var i = 0; i < 8; i++) crc = (crc & 0x80) != 0 ? (byte)((crc << 1) ^ poly) : (byte)(crc << 1);
        return crc;
    }

    private static ushort Crc16UpdateByte(ushort crc, ushort poly, byte b)
    {
        crc ^= (ushort)(b << 8);
        for (var i = 0; i < 8; i++) crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ poly) : (ushort)(crc << 1);
        return crc;
    }

    /// <summary>Profile 1 CRC: data ID byte(s), then payload without the CRC byte.</summary>
    public static byte Profile1(byte[] payload, int crcByte, ushort dataId, E2eP1DataIdMode mode, int counter)
    {
        byte crc = 0xFF;
        var lo = (byte)(dataId & 0xFF);
        var hi = (byte)(dataId >> 8);
        switch (mode)
        {
            case E2eP1DataIdMode.Both:
                crc = Crc8UpdateByte(crc, 0x1D, lo);
                crc = Crc8UpdateByte(crc, 0x1D, hi);
                break;
            case E2eP1DataIdMode.Alt:
                crc = Crc8UpdateByte(crc, 0x1D, (counter & 1) == 0 ? lo : hi);
                break;
            case E2eP1DataIdMode.Low:
                crc = Crc8UpdateByte(crc, 0x1D, lo);
                break;
            case E2eP1DataIdMode.High:
                crc = Crc8UpdateByte(crc, 0x1D, hi);
                break;
        }
        for (var i = 0; i < payload.Length; i++)
            if (i != crcByte) crc = Crc8UpdateByte(crc, 0x1D, payload[i]);
        return (byte)(crc ^ 0xFF);
    }

    /// <summary>Profile 2 CRC: payload without CRC byte, then data-ID-list entry selected by the counter.</summary>
    public static byte Profile2(byte[] payload, int crcByte, byte dataIdForCounter)
    {
        byte crc = 0xFF;
        for (var i = 0; i < payload.Length; i++)
            if (i != crcByte) crc = Crc8UpdateByte(crc, 0x2F, payload[i]);
        crc = Crc8UpdateByte(crc, 0x2F, dataIdForCounter);
        return (byte)(crc ^ 0xFF);
    }

    /// <summary>Profile 5 CRC: payload without the two CRC bytes, then data ID little endian.</summary>
    public static ushort Profile5(byte[] payload, int crcByte, ushort dataId)
    {
        ushort crc = 0xFFFF;
        for (var i = 0; i < payload.Length; i++)
            if (i != crcByte && i != crcByte + 1) crc = Crc16UpdateByte(crc, 0x1021, payload[i]);
        crc = Crc16UpdateByte(crc, 0x1021, (byte)(dataId & 0xFF));
        return Crc16UpdateByte(crc, 0x1021, (byte)(dataId >> 8));
    }
}

/// <summary>
/// Offline AUTOSAR E2E verification (profiles 1, 2, 5) of recorded frames against a user supplied
/// configuration. The CRC is checked first (a wrong-CRC frame does not update the last valid counter),
/// then the counter delta.
/// </summary>
public static class E2eChecker
{
    public static E2eReport Check(IReadOnlyList<E2eFrame> frames, IReadOnlyList<E2eConfig> configs)
    {
        foreach (var cfg in configs)
        {
            var err = Validate(cfg);
            if (err != null) return new E2eReport(Array.Empty<E2eSummary>(), err);
        }
        var summaries = new List<E2eSummary>();
        foreach (var cfg in configs)
        {
            var results = new List<E2eFrameResult>();
            long lastCounter = -1;
            double? lastTs = null;
            var wrap = CounterWrap(cfg.Profile);
            for (var idx = 0; idx < frames.Count; idx++)
            {
                var f = frames[idx];
                if (f.Channel != cfg.Channel || f.Id != cfg.Id || f.Extended != cfg.Extended) continue;
                double? gap = lastTs.HasValue ? f.TimestampSeconds - lastTs.Value : null;
                var timeout = cfg.CycleTimeSeconds is double cyc && gap is double g && g > cyc * cfg.TimeoutFactor;
                lastTs = f.TimestampSeconds;

                if (f.Data == null || f.Data.Length < cfg.PayloadLength)
                {
                    results.Add(new E2eFrameResult(idx, f.TimestampSeconds, E2eStatus.WrongLength, 0, -1, 0, 0, timeout, gap));
                    continue;
                }
                var p = f.Data.AsSpan(0, cfg.PayloadLength).ToArray();
                long counter;
                ulong rx, exp;
                E2eStatus? headerFault = null; // checked after the CRC (a bad CRC makes the header untrusted)
                switch (cfg.Profile)
                {
                    case E2eProfile.P01:
                    {
                        counter = ReadCounter(cfg, p);
                        var crcByte = cfg.CrcBitOffset / 8;
                        rx = p[crcByte];
                        exp = E2eCrc.Profile1(p, crcByte, cfg.DataId, cfg.P1DataIdMode, (int)counter);
                        break;
                    }
                    case E2eProfile.P02:
                    {
                        counter = ReadCounter(cfg, p);
                        var crcByte = cfg.CrcBitOffset / 8;
                        rx = p[crcByte];
                        exp = E2eCrc.Profile2(p, crcByte, cfg.P2DataIdList != null ? cfg.P2DataIdList[counter] : (byte)(cfg.DataId & 0xFF));
                        break;
                    }
                    case E2eProfile.P11:
                    {
                        counter = ReadCounter(cfg, p);
                        var crcByte = cfg.CrcBitOffset / 8;
                        rx = p[crcByte];
                        exp = E2eCrc.Profile11(p, crcByte, cfg.DataId, cfg.P11DataIdMode);
                        if (cfg.P11DataIdMode == E2eP11DataIdMode.Nibble && (p[cfg.CounterBitOffset / 8] >> (cfg.CounterBitOffset % 8 == 0 ? 4 : 0) & 0x0F) != ((cfg.DataId >> 8) & 0x0F))
                            headerFault = E2eStatus.WrongDataId;
                        break;
                    }
                    case E2eProfile.P04:
                    case E2eProfile.P06:
                    case E2eProfile.P07:
                    {
                        var layout = E2eWideLayout.Of(cfg.Profile);
                        var h = cfg.HeaderByteOffset;
                        counter = (long)E2eWideLayout.ReadBigEndian(p, h + layout.Counter, layout.CounterBytes);
                        rx = E2eWideLayout.ReadBigEndian(p, h + layout.Crc, layout.CrcBytes);
                        exp = cfg.Profile switch
                        {
                            E2eProfile.P04 => E2eCrc.Profile4(p, h),
                            E2eProfile.P06 => E2eCrc.Profile6(p, h, cfg.DataId),
                            _ => E2eCrc.Profile7(p, h)
                        };
                        if (E2eWideLayout.ReadBigEndian(p, h + layout.Length, layout.LengthBytes) != (ulong)cfg.PayloadLength)
                            headerFault = E2eStatus.WrongHeaderLength;
                        else if (layout.DataIdBytes > 0 &&
                                 E2eWideLayout.ReadBigEndian(p, h + layout.DataId, layout.DataIdBytes) != cfg.EffectiveDataId)
                            headerFault = E2eStatus.WrongDataId;
                        break;
                    }
                    default:
                    {
                        counter = ReadCounter(cfg, p);
                        var crcByte = cfg.CrcBitOffset / 8;
                        rx = (uint)(p[crcByte] | (p[crcByte + 1] << 8));
                        exp = E2eCrc.Profile5(p, crcByte, cfg.DataId);
                        break;
                    }
                }

                E2eStatus st;
                var lost = 0;
                if (rx != exp) st = E2eStatus.WrongCrc;
                else if (headerFault is { } hf) st = hf;
                else if ((cfg.Profile == E2eProfile.P01 || cfg.Profile == E2eProfile.P11) && counter == 15) st = E2eStatus.InvalidCounter;
                else if (lastCounter < 0) { st = E2eStatus.Ok; lastCounter = counter; }
                else
                {
                    var delta = ((counter - lastCounter) % wrap + wrap) % wrap;
                    if (delta == 0) st = E2eStatus.Repeated;
                    else if (delta == 1) st = E2eStatus.Ok;
                    else if (delta <= cfg.MaxDeltaCounter) { st = E2eStatus.OkSomeLost; lost = (int)(delta - 1); }
                    else st = E2eStatus.WrongSequence;
                    if (st != E2eStatus.Repeated) lastCounter = counter;
                }
                results.Add(new E2eFrameResult(idx, f.TimestampSeconds, st, lost, (int)Math.Min(counter, int.MaxValue),
                    (uint)rx, (uint)exp, timeout, gap)
                { CounterWide = counter, ReceivedCrcWide = rx, ExpectedCrcWide = exp });
            }
            summaries.Add(Summarize(cfg, results));
        }
        return new E2eReport(summaries, null);
    }

    /// <summary>Counter modulus of a profile (P01 and P11 use 0..14, 15 is invalid).</summary>
    public static long CounterWrap(E2eProfile profile) => profile switch
    {
        E2eProfile.P05 => 256,
        E2eProfile.P01 or E2eProfile.P11 => 15,
        E2eProfile.P04 => 65536,
        E2eProfile.P06 => 256,
        E2eProfile.P07 => 1L << 32,
        _ => 16
    };

    public static string? Validate(E2eConfig c)
    {
        if (c.PayloadLength < 1 || c.PayloadLength > 64) return "Payload length must be 1..64.";
        if (c.IsWideProfile)
        {
            var layout = E2eWideLayout.Of(c.Profile);
            if (c.HeaderByteOffset < 0 || c.HeaderByteOffset + layout.HeaderBytes > c.PayloadLength)
                return $"The {layout.HeaderBytes}-byte {c.Profile} header does not fit in the payload.";
            if (c.MaxDeltaCounter < 1) return "MaxDeltaCounter must be >= 1.";
            return null;
        }
        if (c.CrcBitOffset < 0 || c.CrcBitOffset % 8 != 0) return "CRC bit offset must be a non-negative multiple of 8.";
        var crcLen = c.Profile == E2eProfile.P05 ? 2 : 1;
        if (c.CrcBitOffset / 8 + crcLen > c.PayloadLength) return "CRC does not fit in the payload.";
        if (c.CounterBitOffset < 0 || c.CounterBitOffset / 8 >= c.PayloadLength) return "Counter does not fit in the payload.";
        var cb = c.CounterBitOffset / 8;
        var rb = c.CrcBitOffset / 8;
        if (c.Profile == E2eProfile.P05)
        {
            if (c.CounterBitOffset % 8 != 0) return "Profile 5 counter must be byte aligned.";
            if (cb == rb || cb == rb + 1) return "Counter overlaps CRC.";
        }
        else
        {
            if (c.CounterBitOffset % 8 != 0 && c.CounterBitOffset % 8 != 4) return "4-bit counter must start at bit 0 or 4 of a byte.";
            if (cb == rb) return "Counter overlaps CRC byte.";
        }
        if (c.Profile == E2eProfile.P02 && c.P2DataIdList != null && c.P2DataIdList.Length != 16) return "Profile 2 data ID list needs 16 entries.";
        if (c.MaxDeltaCounter < 1) return "MaxDeltaCounter must be >= 1.";
        return null;
    }

    private static int ReadCounter(E2eConfig c, byte[] p)
    {
        var b = p[c.CounterBitOffset / 8];
        return c.Profile == E2eProfile.P05 ? b : (c.CounterBitOffset % 8 == 0 ? b & 0x0F : b >> 4);
    }

    private static E2eSummary Summarize(E2eConfig cfg, List<E2eFrameResult> r)
    {
        int Count(E2eStatus s) => r.Count(x => x.Status == s);
        var other = r.Count(x => x.Status is E2eStatus.WrongLength or E2eStatus.InvalidCounter or E2eStatus.WrongDataId or E2eStatus.WrongHeaderLength);
        var first = r.FirstOrDefault(x => x.Status != E2eStatus.Ok && x.Status != E2eStatus.OkSomeLost);
        int run = 0, best = 0;
        foreach (var x in r)
        {
            if (x.Status == E2eStatus.Ok) { run++; best = Math.Max(best, run); }
            else run = 0;
        }
        return new E2eSummary(cfg, r.Count, Count(E2eStatus.Ok), Count(E2eStatus.WrongCrc), Count(E2eStatus.WrongSequence),
            Count(E2eStatus.Repeated), Count(E2eStatus.OkSomeLost), other, r.Sum(x => x.LostFrames),
            r.Count(x => x.TimeoutBefore), first?.FrameIndex, first?.TimestampSeconds, best, r);
    }
}
