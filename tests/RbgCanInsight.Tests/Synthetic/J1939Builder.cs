using RbgCanInsight.Domain;

namespace RbgCanInsight.Tests.Synthetic;

/// <summary>Synthetic J1939 traffic and payload encoders for tests (invented data only). The payload encoders are
/// written independently of the decoders so that round trips exercise both directions of the documented
/// (unverified) layouts.</summary>
public sealed class J1939Builder
{
    private long _ts;
    public List<CanFrame> Frames { get; } = [];

    public J1939Builder At(long milliseconds) { _ts = milliseconds * 1_000_000; return this; }
    public J1939Builder Advance(long milliseconds) { _ts += milliseconds * 1_000_000; return this; }

    public static uint Id(uint pgn, byte sa, byte da = 0xFF, int priority = 6)
    {
        var pf = (int)((pgn >> 8) & 0xFF);
        var ps = pf >= 240 ? (int)(pgn & 0xFF) : da;
        var dp = (int)((pgn >> 16) & 0x3);
        return (uint)((priority << 26) | (dp << 24) | (pf << 16) | (ps << 8) | sa);
    }

    /// <summary>One 8-byte frame, padded with 0xFF.</summary>
    public J1939Builder Single(uint pgn, byte sa, byte da, params byte[] data)
    {
        var d = new byte[8];
        Array.Fill(d, (byte)0xFF);
        data.AsSpan(0, Math.Min(8, data.Length)).CopyTo(d);
        Frames.Add(new CanFrame(0, Id(pgn, sa, da), d, _ts += 1_000_000, CanFrameFlags.Extended));
        return this;
    }

    /// <summary>Broadcast announce message (TP.CM_BAM + TP.DT).</summary>
    public J1939Builder Bam(uint pgn, byte sa, byte[] payload, int spacingMs = 10)
    {
        var packets = (payload.Length + 6) / 7;
        Single(0xEC00, sa, 0xFF, 0x20, (byte)payload.Length, (byte)(payload.Length >> 8), (byte)packets, 0xFF,
            (byte)pgn, (byte)(pgn >> 8), (byte)(pgn >> 16));
        Advance(spacingMs);
        Data(sa, 0xFF, payload, spacingMs);
        return this;
    }

    /// <summary>Connection mode transfer: RTS, CTS (from the receiver), TP.DT packets, end of message ACK.</summary>
    public J1939Builder RtsCts(uint pgn, byte sa, byte da, byte[] payload, int spacingMs = 5)
    {
        var packets = (payload.Length + 6) / 7;
        Single(0xEC00, sa, da, 0x10, (byte)payload.Length, (byte)(payload.Length >> 8), (byte)packets, 0xFF,
            (byte)pgn, (byte)(pgn >> 8), (byte)(pgn >> 16));
        Advance(spacingMs);
        Single(0xEC00, da, sa, 0x11, (byte)packets, 1, 0xFF, 0xFF, (byte)pgn, (byte)(pgn >> 8), (byte)(pgn >> 16));
        Advance(spacingMs);
        Data(sa, da, payload, spacingMs);
        Single(0xEC00, da, sa, 0x13, (byte)payload.Length, (byte)(payload.Length >> 8), (byte)packets, 0xFF,
            (byte)pgn, (byte)(pgn >> 8), (byte)(pgn >> 16));
        Advance(spacingMs);
        return this;
    }

    private void Data(byte sa, byte da, byte[] payload, int spacingMs)
    {
        var packets = (payload.Length + 6) / 7;
        for (var p = 0; p < packets; p++)
        {
            var d = new byte[8];
            d[0] = (byte)(p + 1);
            for (var i = 0; i < 7; i++)
            {
                var idx = p * 7 + i;
                d[i + 1] = idx < payload.Length ? payload[idx] : (byte)0xFF;
            }
            Frames.Add(new CanFrame(0, Id(0xEB00, sa, da), d, _ts += 1_000_000, CanFrameFlags.Extended));
            Advance(spacingMs);
        }
    }

    // ---------------------------------------------------------------------------------- payload encoders

    public static byte[] Dtc(int spn, int fmi, int occurrence, bool conversionMethod = false) =>
    [
        (byte)(spn & 0xFF), (byte)((spn >> 8) & 0xFF), (byte)((((spn >> 16) & 7) << 5) | (fmi & 0x1F)),
        (byte)((conversionMethod ? 0x80 : 0) | (occurrence & 0x7F))
    ];

    /// <summary>DM1-style DTC list payload: two lamp bytes then the DTCs, 0xFF padded to at least 8 bytes.</summary>
    public static byte[] DtcList(byte lamp, params byte[][] dtcs)
    {
        var list = new List<byte> { lamp, 0xFF };
        foreach (var d in dtcs) list.AddRange(d);
        while (list.Count < 8) list.Add(0xFF);
        return list.ToArray();
    }

    public static byte[] Dm14(int command, int pointerType, int length, int userLevel, uint address, ushort key) =>
    [
        (byte)((command & 0x0F) | ((pointerType & 3) << 4)), (byte)(length & 0xFF),
        (byte)(((length >> 8) & 7) | ((userLevel & 0x0F) << 4)),
        (byte)address, (byte)(address >> 8), (byte)(address >> 16), (byte)key, (byte)(key >> 8)
    ];

    public static byte[] Dm15(int status, int length, uint errorIndicator, byte edcp) =>
    [
        (byte)(status & 0x0F), (byte)(length & 0xFF), (byte)((length >> 8) & 7),
        (byte)errorIndicator, (byte)(errorIndicator >> 8), (byte)(errorIndicator >> 16), edcp, 0xFF
    ];

    public static byte[] Dm16(byte[] data, int declared = -1, int padTo = 0)
    {
        var list = new List<byte> { (byte)(declared < 0 ? data.Length : declared) };
        list.AddRange(data);
        while (list.Count < padTo) list.Add(0xFF);
        return list.ToArray();
    }

    public static byte[] Dm24(params (int Spn, int Length, int Flags)[] entries)
    {
        var list = new List<byte>();
        foreach (var (spn, length, flags) in entries)
            list.AddRange([(byte)spn, (byte)(spn >> 8), (byte)((((spn >> 16) & 7) << 5) | (flags & 0x1F)), (byte)length]);
        return list.ToArray();
    }

    public static byte[] Dm26(int seconds, int warmUps, ushort word1, ushort word2) =>
        [(byte)seconds, (byte)(seconds >> 8), (byte)warmUps, 0xFF, (byte)word1, (byte)(word1 >> 8), (byte)word2, (byte)(word2 >> 8)];

    /// <summary>DM4 / DM25 style freeze frame: length byte, DTC (4 bytes), opaque data.</summary>
    public static byte[] FreezeFrame(int spn, int fmi, int occurrence, params byte[] data) =>
        [(byte)(data.Length + 4), .. Dtc(spn, fmi, occurrence), .. data];
}
