using System.Globalization;
using System.Text;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Tests.Synthetic;

/// <summary>
/// Deterministic builder of realistic-but-invented CAN traces for tests: ISO-TP / UDS exchanges, J1939 DM1
/// (single frame and BAM), network-management frames, error frames, bus-off style bursts, silences and signal
/// ramps. Everything is invented; there is no randomness and no wall-clock dependence, so the same calls always
/// give byte-identical frames.
/// <para>A time cursor (nanoseconds) moves forward as frames are appended; <see cref="At"/> and
/// <see cref="Advance"/> position it. <see cref="ToFrames"/> returns the frames stable-sorted by time with
/// sequence numbers 1..n.</para>
/// </summary>
public sealed class TraceBuilder
{
    public const long Millisecond = 1_000_000L;

    private readonly List<(long Time, int Order, CanFrame Frame)> _frames = [];
    private long _cursor;
    private int _channel;
    private byte _padding = 0x55;
    private bool _padFrames = true;

    /// <summary>Current time cursor in nanoseconds.</summary>
    public long Cursor => _cursor;

    /// <summary>Number of frames appended so far.</summary>
    public int Count => _frames.Count;

    public TraceBuilder At(double milliseconds)
    {
        _cursor = (long)Math.Round(milliseconds * Millisecond);
        return this;
    }

    public TraceBuilder Advance(double milliseconds)
    {
        _cursor += (long)Math.Round(milliseconds * Millisecond);
        return this;
    }

    /// <summary>Same as <see cref="Advance"/>: a stretch with no traffic.</summary>
    public TraceBuilder Silence(double milliseconds) => Advance(milliseconds);

    public TraceBuilder OnChannel(int channel)
    {
        if (channel < 0) throw new ArgumentOutOfRangeException(nameof(channel));
        _channel = channel;
        return this;
    }

    /// <summary>Padding used to fill ISO-TP frames up to 8 bytes (default 0x55). Disable for short frames.</summary>
    public TraceBuilder Padding(byte value, bool enabled = true)
    {
        _padding = value;
        _padFrames = enabled;
        return this;
    }

    // ------------------------------------------------------------------------------------------ raw frames

    public TraceBuilder Frame(uint id, byte[] data, bool extended = false, bool fd = false, bool transmit = false)
    {
        var flags = CanFrameFlags.None;
        if (extended) flags |= CanFrameFlags.Extended;
        if (fd) flags |= CanFrameFlags.FlexibleDataRate;
        if (transmit) flags |= CanFrameFlags.Transmit;
        Add(new CanFrame(_channel, id, data, _cursor, flags));
        return this;
    }

    /// <summary>A frame followed by <paramref name="gapMilliseconds"/> of time.</summary>
    public TraceBuilder FrameThen(double gapMilliseconds, uint id, byte[] data, bool extended = false) =>
        Frame(id, data, extended).Advance(gapMilliseconds);

    /// <summary>Periodic frame: <paramref name="count"/> copies, one every <paramref name="periodMilliseconds"/>.
    /// The cursor ends one period after the last frame.</summary>
    public TraceBuilder Periodic(uint id, byte[] data, int count, double periodMilliseconds, bool extended = false)
    {
        for (var i = 0; i < count; i++)
            Frame(id, data, extended).Advance(periodMilliseconds);
        return this;
    }

    /// <summary>Counter ramp in <paramref name="byteIndex"/> of an 8 byte frame (linear from..to over
    /// <paramref name="steps"/> frames, 8-bit saturating).</summary>
    public TraceBuilder SignalRamp(uint id, int byteIndex, int from, int to, int steps, double periodMilliseconds,
        bool extended = false)
    {
        if (byteIndex is < 0 or > 7) throw new ArgumentOutOfRangeException(nameof(byteIndex));
        if (steps < 1) throw new ArgumentOutOfRangeException(nameof(steps));
        for (var i = 0; i < steps; i++)
        {
            var value = steps == 1 ? from : from + (int)Math.Round((to - from) * (double)i / (steps - 1));
            var data = new byte[8];
            data[byteIndex] = (byte)Math.Clamp(value, 0, 255);
            Frame(id, data, extended).Advance(periodMilliseconds);
        }
        return this;
    }

    // ------------------------------------------------------------------------------------------ errors

    public TraceBuilder ErrorFrame()
    {
        Add(new CanFrame(_channel, 0, ReadOnlySpan<byte>.Empty, _cursor, CanFrameFlags.Error));
        return this;
    }

    /// <summary>A burst of error frames (<paramref name="count"/> frames, <paramref name="spacingMilliseconds"/> apart).</summary>
    public TraceBuilder ErrorBurst(int count, double spacingMilliseconds)
    {
        for (var i = 0; i < count; i++)
            ErrorFrame().Advance(spacingMilliseconds);
        return this;
    }

    /// <summary>The traffic pattern of a node going bus-off: an error burst followed by
    /// <paramref name="silenceMilliseconds"/> without any frame on the channel.</summary>
    public TraceBuilder BusOffBurst(int errorFrames = 16, double spacingMilliseconds = 0.5,
        double silenceMilliseconds = 100)
    {
        ErrorBurst(errorFrames, spacingMilliseconds);
        return Silence(silenceMilliseconds);
    }

    // ------------------------------------------------------------------------------------------ network management

    /// <summary>AUTOSAR-CanNm style frame at <c>baseId + node</c>: byte 0 = source node, byte 1 = control bit vector.</summary>
    public TraceBuilder NmFrame(uint baseId, byte node, byte controlBits, params byte[] userData)
    {
        var data = new byte[8];
        data[0] = node;
        data[1] = controlBits;
        for (var i = 0; i < userData.Length && i + 2 < 8; i++) data[i + 2] = userData[i];
        return Frame(baseId + node, data);
    }

    // ------------------------------------------------------------------------------------------ J1939

    /// <summary>29-bit identifier for a J1939 PGN (priority 6 unless given) from <paramref name="source"/>;
    /// PDU2 PGNs (PF >= 240) carry the group extension, PDU1 PGNs put <paramref name="destination"/> in PS.</summary>
    public static uint J1939Id(int pgn, byte source, byte destination = 0xFF, int priority = 6)
    {
        var pf = (pgn >> 8) & 0xFF;
        var ps = pf >= 240 ? pgn & 0xFF : destination;
        var dp = (pgn >> 16) & 0x3;
        return (uint)((priority << 26) | (dp << 24) | (pf << 16) | (ps << 8) | source);
    }

    /// <summary>Single-frame DM1 (PGN 0xFECA): lamp bytes then up to one DTC (SPN/FMI/occurrence), padded with 0xFF.</summary>
    public TraceBuilder Dm1(byte source, int spn, int fmi, int occurrence = 1, byte lamp0 = 0x40)
    {
        var data = new byte[8];
        Array.Fill(data, (byte)0xFF);
        data[0] = lamp0;
        WriteDtc(data, 2, spn, fmi, occurrence);
        return Frame(J1939Id(0xFECA, source), data, extended: true);
    }

    /// <summary>DM1 reporting no active DTC (SPN 0, FMI 0), the usual "all clear" broadcast.</summary>
    public TraceBuilder Dm1NoFaults(byte source) =>
        Frame(J1939Id(0xFECA, source), [0x00, 0xFF, 0x00, 0x00, 0x00, 0x00, 0xFF, 0xFF], extended: true);

    /// <summary>Multi-packet DM1 over BAM (TP.CM 0xEC00 / TP.DT 0xEB00): lamp bytes plus several DTCs.</summary>
    public TraceBuilder Dm1Bam(byte source, IReadOnlyList<(int Spn, int Fmi, int Occurrence)> dtcs,
        double packetSpacingMilliseconds = 50)
    {
        ArgumentNullException.ThrowIfNull(dtcs);
        var payload = new List<byte> { 0x40, 0xFF };
        foreach (var (spn, fmi, occ) in dtcs)
        {
            var d = new byte[4];
            WriteDtc(d, 0, spn, fmi, occ);
            payload.AddRange(d);
        }
        while (payload.Count < 9) payload.Add(0xFF); // BAM is only used above 8 bytes
        var packets = (payload.Count + 6) / 7;
        Frame(J1939Id(0xEC00, source, 0xFF, 7), [0x20, (byte)payload.Count, (byte)(payload.Count >> 8), (byte)packets,
            0xFF, 0xCA, 0xFE, 0x00], extended: true).Advance(packetSpacingMilliseconds);
        for (var p = 0; p < packets; p++)
        {
            var data = new byte[8];
            data[0] = (byte)(p + 1);
            for (var i = 0; i < 7; i++)
            {
                var idx = p * 7 + i;
                data[i + 1] = idx < payload.Count ? payload[idx] : (byte)0xFF;
            }
            Frame(J1939Id(0xEB00, source, 0xFF, 7), data, extended: true).Advance(packetSpacingMilliseconds);
        }
        return this;
    }

    private static void WriteDtc(byte[] data, int offset, int spn, int fmi, int occurrence)
    {
        data[offset] = (byte)(spn & 0xFF);
        data[offset + 1] = (byte)((spn >> 8) & 0xFF);
        data[offset + 2] = (byte)((((spn >> 16) & 0x7) << 5) | (fmi & 0x1F));
        data[offset + 3] = (byte)(occurrence & 0x7F);
    }

    // ------------------------------------------------------------------------------------------ ISO-TP / UDS

    /// <summary>Sends <paramref name="payload"/> from <paramref name="txId"/> using ISO-TP. Up to 7 bytes: one
    /// single frame. Longer: first frame, flow control from <paramref name="rxId"/> (after
    /// <paramref name="flowControlDelayMilliseconds"/>), then consecutive frames separated by
    /// <paramref name="stMinMilliseconds"/>, with a new flow control after every <paramref name="blockSize"/>
    /// frames when it is not 0. Frame spacing inside the message is at least 0.1 ms.</summary>
    public TraceBuilder IsoTp(uint txId, uint rxId, byte[] payload, bool extended = false,
        int stMinMilliseconds = 1, int blockSize = 0, double flowControlDelayMilliseconds = 0.5,
        byte? extendedAddress = null)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var prefix = extendedAddress is { } ea ? new[] { ea } : [];
        var room = 7 - prefix.Length;
        if (payload.Length <= room)
        {
            var sf = new byte[1 + payload.Length];
            sf[0] = (byte)payload.Length;
            payload.CopyTo(sf, 1);
            Frame(txId, Pad([.. prefix, .. sf]), extended).Advance(0.5);
            return this;
        }

        if (payload.Length > 4095) throw new ArgumentOutOfRangeException(nameof(payload), "ISO-TP classic limit is 4095 bytes.");
        var ffRoom = 6 - prefix.Length;
        var ff = new byte[2 + ffRoom];
        ff[0] = (byte)(0x10 | (payload.Length >> 8));
        ff[1] = (byte)payload.Length;
        Array.Copy(payload, 0, ff, 2, ffRoom);
        Frame(txId, Pad([.. prefix, .. ff]), extended).Advance(flowControlDelayMilliseconds);
        FlowControl(rxId, extended, blockSize, stMinMilliseconds, extendedAddress);

        var offset = ffRoom;
        var seq = 1;
        var inBlock = 0;
        var spacing = Math.Max(0.1, stMinMilliseconds);
        while (offset < payload.Length)
        {
            var take = Math.Min(room, payload.Length - offset);
            var cf = new byte[1 + take];
            cf[0] = (byte)(0x20 | (seq & 0xF));
            Array.Copy(payload, offset, cf, 1, take);
            Frame(txId, Pad([.. prefix, .. cf]), extended).Advance(spacing);
            offset += take;
            seq++;
            inBlock++;
            if (blockSize > 0 && inBlock == blockSize && offset < payload.Length)
            {
                FlowControl(rxId, extended, blockSize, stMinMilliseconds, extendedAddress);
                inBlock = 0;
            }
        }
        return this;
    }

    private void FlowControl(uint rxId, bool extended, int blockSize, int stMin, byte? extendedAddress)
    {
        byte[] fc = [0x30, (byte)blockSize, (byte)stMin];
        byte[] data = extendedAddress is { } ea ? [ea, .. fc] : fc;
        Frame(rxId, Pad(data), extended).Advance(0.2);
    }

    /// <summary>Request/response UDS exchange; the response arrives <paramref name="p2Milliseconds"/> after the
    /// request has been sent. A null response models a request that is never answered.</summary>
    public TraceBuilder UdsExchange(uint requestId, uint responseId, byte[] request, byte[]? response,
        double p2Milliseconds = 8, bool extended = false, int stMinMilliseconds = 1, int blockSize = 0)
    {
        IsoTp(requestId, responseId, request, extended, stMinMilliseconds, blockSize);
        if (response is null) return this;
        Advance(p2Milliseconds);
        return IsoTp(responseId, requestId, response, extended, stMinMilliseconds, blockSize);
    }

    /// <summary>Negative response (0x7F SID NRC), optionally preceded by <paramref name="pendingCount"/> 0x78
    /// "response pending" answers spaced by <paramref name="pendingSpacingMilliseconds"/>.</summary>
    public TraceBuilder UdsNegative(uint requestId, uint responseId, byte[] request, byte nrc, int pendingCount = 0,
        double p2Milliseconds = 8, double pendingSpacingMilliseconds = 2000, bool extended = false)
    {
        IsoTp(requestId, responseId, request, extended);
        Advance(p2Milliseconds);
        for (var i = 0; i < pendingCount; i++)
        {
            IsoTp(responseId, requestId, [0x7F, request[0], 0x78], extended);
            Advance(pendingSpacingMilliseconds);
        }
        return IsoTp(responseId, requestId, [0x7F, request[0], nrc], extended);
    }

    /// <summary>TesterPresent with suppressPositiveResponse (3E 80): a request nobody answers.</summary>
    public TraceBuilder TesterPresent(uint requestId, bool extended = false) =>
        IsoTp(requestId, requestId, [0x3E, 0x80], extended);

    /// <summary>Broadcast (functional) request such as 0x7DF, answered by one or more ECUs.</summary>
    public TraceBuilder FunctionalRequest(uint functionalId, byte[] request,
        params (uint ResponseId, byte[] Response)[] answers)
    {
        IsoTp(functionalId, functionalId, request);
        foreach (var (responseId, response) in answers)
        {
            Advance(5);
            IsoTp(responseId, functionalId, response);
        }
        return this;
    }

    private byte[] Pad(byte[] data)
    {
        if (!_padFrames || data.Length >= 8) return data;
        var padded = new byte[8];
        Array.Fill(padded, _padding);
        data.CopyTo(padded, 0);
        return padded;
    }

    // ------------------------------------------------------------------------------------------ output

    private void Add(CanFrame frame) => _frames.Add((frame.TimestampNanoseconds, _frames.Count, frame));

    /// <summary>Frames in time order (ties keep insertion order), sequence numbers 1..n.</summary>
    public List<CanFrame> ToFrames()
    {
        var sorted = _frames.OrderBy(f => f.Time).ThenBy(f => f.Order).ToArray();
        var result = new List<CanFrame>(sorted.Length);
        for (var i = 0; i < sorted.Length; i++)
        {
            var f = sorted[i].Frame;
            result.Add(new CanFrame(f.Channel, f.Identifier, f.GetPayload(), f.TimestampNanoseconds, f.Flags, i + 1));
        }
        return result;
    }

    /// <summary>The same trace as Vector ASC text (importable by the real ASC reader).</summary>
    public string ToAsc()
    {
        var sb = new StringBuilder();
        sb.Append("date Mon Jan 01 12:00:00.000 am 2035\n");
        sb.Append("base hex  timestamps absolute\n");
        sb.Append("internal events logged\n");
        sb.Append("// Synthetic trace. Not real data.\n");
        sb.Append("Begin TriggerBlock Mon Jan 01 12:00:00.000 am 2035\n");
        foreach (var f in ToFrames())
        {
            var seconds = (f.TimestampNanoseconds / 1000L / 1_000_000d).ToString("F6", CultureInfo.InvariantCulture);
            sb.Append(seconds.PadLeft(11)).Append(' ');
            var channel = (f.Channel + 1).ToString(CultureInfo.InvariantCulture);
            if (f.IsError)
            {
                sb.Append(channel).Append(" ErrorFrame\n");
                continue;
            }
            var id = f.Identifier.ToString("X", CultureInfo.InvariantCulture) + (f.IsExtended ? "x" : "");
            sb.Append(channel).Append("  ").Append(id.PadRight(12)).Append(f.IsTransmit ? "Tx" : "Rx").Append("   d ")
                .Append(f.DataLength.ToString(CultureInfo.InvariantCulture));
            foreach (var b in f.GetPayload()) sb.Append(' ').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            sb.Append('\n');
        }
        sb.Append("End TriggerBlock\n");
        return sb.ToString();
    }
}
