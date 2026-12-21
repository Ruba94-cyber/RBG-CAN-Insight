using System.Buffers.Binary;
using System.Globalization;

namespace RbgCanInsight.TraceIO.Doip;

/// <summary>Offline reader for DoIP (ISO 13400-2) traffic in classic pcap and pcapng captures of Ethernet,
/// Linux cooked or raw IP links. Parses Ethernet (with VLAN tags), IPv4/IPv6, TCP and UDP on port 13400,
/// reassembles TCP streams in order only (a gap or out-of-order segment restarts the stream and is reported)
/// and yields the DoIP messages and the UDS payloads of diagnostic messages. It is independent of the CAN
/// importers; CAN import is never affected. IP fragments are not reassembled.</summary>
public static class DoipFrameReader
{
    public const int DoipPort = 13400;
    private const int MaxMessageBytes = 4 * 1024 * 1024;
    private const int MaxIssues = 64;

    private readonly record struct Packet(long TimestampNanoseconds, int LinkType, byte[] Data, int Index);

    private sealed class Flow
    {
        public uint NextSequence;
        public bool HaveSequence;
        public List<byte> Buffer = [];
        public long BufferTimestamp;
        public int BufferPacket;
    }

    public static async Task<DoipCaptureResult> ReadFileAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16,
            FileOptions.SequentialScan | FileOptions.Asynchronous);
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory, cancellationToken);
        return Read(memory.ToArray(), cancellationToken);
    }

    public static DoipCaptureResult Read(ReadOnlySpan<byte> capture, CancellationToken cancellationToken = default)
    {
        var issues = new List<string>();
        var packets = ReadPackets(capture, issues, cancellationToken);
        return Process(packets, issues, cancellationToken);
    }

    // ----------------------------------------------------------------------------------------- pcap / pcapng

    private static List<Packet> ReadPackets(ReadOnlySpan<byte> data, List<string> issues, CancellationToken ct)
    {
        var list = new List<Packet>();
        if (data.Length < 4)
        {
            Issue(issues, "File is too short to be a pcap or pcapng capture.");
            return list;
        }
        var magic = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (magic == 0x0A0D0D0A) ReadPcapng(data, list, issues, ct);
        else if (magic is 0xA1B2C3D4 or 0xD4C3B2A1 or 0xA1B23C4D or 0x4D3CB2A1) ReadClassic(data, magic, list, issues, ct);
        else Issue(issues, "Not a pcap or pcapng file (unknown magic number).");
        return list;
    }

    private static void ReadClassic(ReadOnlySpan<byte> d, uint magic, List<Packet> list, List<string> issues,
        CancellationToken ct)
    {
        var le = magic is 0xA1B2C3D4 or 0xA1B23C4D;
        var nano = magic is 0xA1B23C4D or 0x4D3CB2A1;
        if (d.Length < 24) { Issue(issues, "Truncated pcap global header."); return; }
        var link = (int)U32(d, 20, le);
        var pos = 24;
        var index = 0;
        while (pos + 16 <= d.Length)
        {
            ct.ThrowIfCancellationRequested();
            var sec = U32(d, pos, le);
            var frac = U32(d, pos + 4, le);
            var cap = (int)U32(d, pos + 8, le);
            pos += 16;
            if (cap < 0 || (long)pos + cap > d.Length) { Issue(issues, "Truncated pcap packet record."); return; }
            var ts = (long)sec * 1_000_000_000L + (nano ? frac : (long)frac * 1000L);
            list.Add(new Packet(ts, link, d.Slice(pos, cap).ToArray(), index++));
            pos += cap;
        }
        if (pos != d.Length) Issue(issues, "Trailing bytes after the last pcap packet record.");
    }

    private static void ReadPcapng(ReadOnlySpan<byte> d, List<Packet> list, List<string> issues, CancellationToken ct)
    {
        var le = true;
        var ifaces = new List<(int Link, double NsPerTick)>();
        var pos = 0;
        var index = 0;
        while (pos + 12 <= d.Length)
        {
            ct.ThrowIfCancellationRequested();
            var type = BinaryPrimitives.ReadUInt32LittleEndian(d[pos..]);
            if (type == 0x0A0D0D0A)
            {
                var m = BinaryPrimitives.ReadUInt32LittleEndian(d[(pos + 8)..]);
                if (m == 0x1A2B3C4D) le = true;
                else if (m == 0x4D3C2B1A) le = false;
                else { Issue(issues, "Invalid pcapng byte-order magic."); return; }
                ifaces.Clear();
            }
            var len = (int)U32(d, pos + 4, le);
            if (len < 12 || len % 4 != 0 || (long)pos + len > d.Length)
            {
                Issue(issues, "Truncated or inconsistent pcapng block.");
                return;
            }
            var t = type == 0x0A0D0D0A ? type : U32(d, pos, le);
            var body = d.Slice(pos + 8, len - 12);
            if (t == 1 && body.Length >= 8)
            {
                var link = U16(body, 0, le);
                var ns = 1000.0; // default if_tsresol 10^-6
                var o = 8;
                while (o + 4 <= body.Length)
                {
                    var code = U16(body, o, le);
                    var olen = U16(body, o + 2, le);
                    o += 4;
                    if (code == 0) break;
                    if (code == 9 && olen == 1 && o < body.Length)
                    {
                        var v = body[o];
                        ns = (v & 0x80) != 0 ? 1e9 / Math.Pow(2, v & 0x7F) : 1e9 / Math.Pow(10, v & 0x7F);
                    }
                    o += (olen + 3) & ~3;
                }
                ifaces.Add((link, ns));
            }
            else if (t == 6 && body.Length >= 20)
            {
                var ifId = (int)U32(body, 0, le);
                var hi = U32(body, 4, le);
                var lo = U32(body, 8, le);
                var cap = (int)U32(body, 12, le);
                if (ifId < 0 || ifId >= ifaces.Count || cap < 0 || 20L + cap > body.Length)
                    Issue(issues, "pcapng packet block references an unknown interface or overruns its block.");
                else
                {
                    var ticks = ((ulong)hi << 32) | lo;
                    var ts = (long)(ticks * ifaces[ifId].NsPerTick);
                    list.Add(new Packet(ts, ifaces[ifId].Link, body.Slice(20, cap).ToArray(), index++));
                }
            }
            pos += len;
        }
    }

    private static uint U32(ReadOnlySpan<byte> d, int o, bool le) =>
        le ? BinaryPrimitives.ReadUInt32LittleEndian(d[o..]) : BinaryPrimitives.ReadUInt32BigEndian(d[o..]);

    private static int U16(ReadOnlySpan<byte> d, int o, bool le) =>
        le ? BinaryPrimitives.ReadUInt16LittleEndian(d[o..]) : BinaryPrimitives.ReadUInt16BigEndian(d[o..]);

    // ----------------------------------------------------------------------------------------- network layers

    private sealed record Segment(string SrcIp, string DstIp, int SrcPort, int DstPort, bool IsTcp,
        uint Sequence, bool Syn, bool Fin, bool Rst, byte[] Payload);

    private static Segment? Dissect(Packet packet)
    {
        var d = packet.Data;
        var offset = 0;
        var etherType = 0;
        switch (packet.LinkType)
        {
            case 1: // Ethernet
                if (d.Length < 14) return null;
                etherType = (d[12] << 8) | d[13];
                offset = 14;
                while (etherType is 0x8100 or 0x88A8 && offset + 4 <= d.Length)
                {
                    etherType = (d[offset + 2] << 8) | d[offset + 3];
                    offset += 4;
                }
                break;
            case 113: // Linux cooked capture
                if (d.Length < 16) return null;
                etherType = (d[14] << 8) | d[15];
                offset = 16;
                break;
            case 101 or 228 or 229: // raw IP
                if (d.Length < 1) return null;
                etherType = (d[0] >> 4) == 6 ? 0x86DD : 0x0800;
                break;
            default:
                return null;
        }
        int protocol;
        string src, dst;
        int ipPayloadStart, ipPayloadEnd;
        if (etherType == 0x0800)
        {
            if (offset + 20 > d.Length || d[offset] >> 4 != 4) return null;
            var ihl = (d[offset] & 0x0F) * 4;
            var total = (d[offset + 2] << 8) | d[offset + 3];
            var fragment = ((d[offset + 6] & 0x3F) << 8) | d[offset + 7]; // MF flag + fragment offset
            if (ihl < 20 || fragment != 0) return null;
            protocol = d[offset + 9];
            src = $"{d[offset + 12]}.{d[offset + 13]}.{d[offset + 14]}.{d[offset + 15]}";
            dst = $"{d[offset + 16]}.{d[offset + 17]}.{d[offset + 18]}.{d[offset + 19]}";
            ipPayloadStart = offset + ihl;
            ipPayloadEnd = total >= ihl && offset + total <= d.Length ? offset + total : d.Length;
        }
        else if (etherType == 0x86DD)
        {
            if (offset + 40 > d.Length || d[offset] >> 4 != 6) return null;
            protocol = d[offset + 6];
            var plen = (d[offset + 4] << 8) | d[offset + 5];
            src = Convert.ToHexString(d, offset + 8, 16);
            dst = Convert.ToHexString(d, offset + 24, 16);
            ipPayloadStart = offset + 40;
            ipPayloadEnd = offset + 40 + plen <= d.Length ? offset + 40 + plen : d.Length;
        }
        else return null;

        if (protocol == 17) // UDP
        {
            if (ipPayloadStart + 8 > ipPayloadEnd) return null;
            var sp = (d[ipPayloadStart] << 8) | d[ipPayloadStart + 1];
            var dp = (d[ipPayloadStart + 2] << 8) | d[ipPayloadStart + 3];
            return new Segment(src, dst, sp, dp, false, 0, false, false, false,
                d[(ipPayloadStart + 8)..ipPayloadEnd]);
        }
        if (protocol == 6) // TCP
        {
            if (ipPayloadStart + 20 > ipPayloadEnd) return null;
            var sp = (d[ipPayloadStart] << 8) | d[ipPayloadStart + 1];
            var dp = (d[ipPayloadStart + 2] << 8) | d[ipPayloadStart + 3];
            var seq = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(ipPayloadStart + 4));
            var dataOffset = (d[ipPayloadStart + 12] >> 4) * 4;
            var flags = d[ipPayloadStart + 13];
            if (dataOffset < 20 || ipPayloadStart + dataOffset > ipPayloadEnd) return null;
            return new Segment(src, dst, sp, dp, true, seq, (flags & 0x02) != 0, (flags & 0x01) != 0,
                (flags & 0x04) != 0, d[(ipPayloadStart + dataOffset)..ipPayloadEnd]);
        }
        return null;
    }

    // ----------------------------------------------------------------------------------------- DoIP

    private static DoipCaptureResult Process(List<Packet> packets, List<string> issues, CancellationToken ct)
    {
        var messages = new List<DoipMessage>();
        var uds = new List<DoipUdsMessage>();
        var flows = new Dictionary<(string, int, string, int), Flow>();
        long skipped = 0;

        foreach (var packet in packets)
        {
            ct.ThrowIfCancellationRequested();
            var seg = Dissect(packet);
            if (seg is null || (seg.SrcPort != DoipPort && seg.DstPort != DoipPort)) { skipped++; continue; }
            var srcEp = $"{seg.SrcIp}:{seg.SrcPort}";
            var dstEp = $"{seg.DstIp}:{seg.DstPort}";
            if (!seg.IsTcp)
            {
                ParseStream(seg.Payload, packet.TimestampNanoseconds, DoipTransport.Udp, srcEp, dstEp, packet.Index,
                    messages, uds, issues, out _);
                continue;
            }

            var key = (seg.SrcIp, seg.SrcPort, seg.DstIp, seg.DstPort);
            if (!flows.TryGetValue(key, out var flow)) flows[key] = flow = new Flow();
            if (seg.Rst || seg.Fin && seg.Payload.Length == 0)
            {
                flow.Buffer.Clear();
                flow.HaveSequence = false;
                continue;
            }
            if (seg.Syn)
            {
                flow.NextSequence = unchecked(seg.Sequence + 1);
                flow.HaveSequence = true;
                flow.Buffer.Clear();
                continue;
            }
            if (seg.Payload.Length == 0) continue; // pure ack

            if (!flow.HaveSequence)
            {
                flow.NextSequence = seg.Sequence; // capture started mid-stream: accept the first segment
                flow.HaveSequence = true;
            }
            var delta = unchecked((int)(seg.Sequence - flow.NextSequence));
            var payload = seg.Payload;
            if (delta < 0)
            {
                // Retransmission (fully or partly old data): keep only bytes not seen yet.
                var overlap = -delta;
                if (overlap >= payload.Length) continue;
                payload = payload[overlap..];
            }
            else if (delta > 0)
            {
                Issue(issues, $"TCP gap of {delta} byte(s) in {srcEp} -> {dstEp} at packet {packet.Index}; stream restarted (in-order reassembly only).");
                flow.Buffer.Clear();
            }
            flow.NextSequence = unchecked(seg.Sequence + (uint)seg.Payload.Length);
            if (flow.Buffer.Count == 0)
            {
                flow.BufferTimestamp = packet.TimestampNanoseconds;
                flow.BufferPacket = packet.Index;
            }
            flow.Buffer.AddRange(payload);
            var data = flow.Buffer.ToArray();
            ParseStream(data, flow.BufferTimestamp, DoipTransport.Tcp, srcEp, dstEp, flow.BufferPacket, messages, uds,
                issues, out var consumed);
            flow.Buffer.RemoveRange(0, consumed);
            if (flow.Buffer.Count > 0) { flow.BufferTimestamp = packet.TimestampNanoseconds; flow.BufferPacket = packet.Index; }
        }
        foreach (var (key, flow) in flows)
            if (flow.Buffer.Count > 0)
                Issue(issues, $"Incomplete DoIP message ({flow.Buffer.Count} byte(s)) left at the end of the stream {key.Item1}:{key.Item2} -> {key.Item3}:{key.Item4}.");
        return new DoipCaptureResult(messages, uds, issues, packets.Count, skipped);
    }

    /// <summary>Parses consecutive DoIP messages at the start of <paramref name="data"/>; stops at a partial
    /// message (TCP) or reports it (UDP). <paramref name="consumed"/> is the number of bytes handled.</summary>
    private static void ParseStream(byte[] data, long ts, DoipTransport transport, string src, string dst, int packetIndex,
        List<DoipMessage> messages, List<DoipUdsMessage> uds, List<string> issues, out int consumed)
    {
        var pos = 0;
        while (pos + 8 <= data.Length)
        {
            var version = data[pos];
            if ((byte)(version ^ data[pos + 1]) != 0xFF)
            {
                Issue(issues, $"Not a DoIP header at packet {packetIndex} (version / inverse version mismatch); {data.Length - pos} byte(s) skipped.");
                pos = data.Length;
                break;
            }
            var raw = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos + 2));
            var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos + 4));
            if (length > MaxMessageBytes)
            {
                Issue(issues, $"DoIP payload length {length} at packet {packetIndex} exceeds the supported maximum; stream skipped.");
                pos = data.Length;
                break;
            }
            if (pos + 8 + length > data.Length) break; // partial message
            var payload = data[(pos + 8)..(pos + 8 + (int)length)];
            messages.Add(Describe(ts, transport, src, dst, version, raw, payload, packetIndex, uds));
            pos += 8 + (int)length;
        }
        if (transport == DoipTransport.Udp && pos < data.Length)
        {
            Issue(issues, $"Truncated DoIP datagram at packet {packetIndex}; {data.Length - pos} byte(s) ignored.");
            pos = data.Length;
        }
        consumed = pos;
    }

    private static DoipMessage Describe(long ts, DoipTransport transport, string src, string dst, byte version, ushort raw,
        byte[] payload, int packetIndex, List<DoipUdsMessage> uds)
    {
        var type = Enum.IsDefined(typeof(DoipPayloadType), raw) ? (DoipPayloadType)raw : DoipPayloadType.Unknown;
        ushort? source = null, target = null;
        var detail = string.Empty;
        switch (type)
        {
            case DoipPayloadType.DiagnosticMessage when payload.Length >= 4:
                source = BinaryPrimitives.ReadUInt16BigEndian(payload);
                target = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(2));
                detail = $"{payload.Length - 4} byte(s) of user data";
                if (payload.Length > 4)
                    uds.Add(new DoipUdsMessage(ts, source.Value, target.Value, payload[4..], src, dst, packetIndex));
                break;
            case DoipPayloadType.DiagnosticPositiveAck or DoipPayloadType.DiagnosticNegativeAck when payload.Length >= 5:
                source = BinaryPrimitives.ReadUInt16BigEndian(payload);
                target = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(2));
                detail = type == DoipPayloadType.DiagnosticPositiveAck
                    ? $"ack code 0x{payload[4]:X2}" : $"nack code 0x{payload[4]:X2} ({DiagNackName(payload[4])})";
                break;
            case DoipPayloadType.RoutingActivationRequest when payload.Length >= 3:
                source = BinaryPrimitives.ReadUInt16BigEndian(payload);
                detail = $"activation type 0x{payload[2]:X2}";
                break;
            case DoipPayloadType.RoutingActivationResponse when payload.Length >= 5:
                target = BinaryPrimitives.ReadUInt16BigEndian(payload);
                source = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(2));
                detail = $"response code 0x{payload[4]:X2} ({RoutingResponseName(payload[4])})";
                break;
            case DoipPayloadType.VehicleAnnouncement when payload.Length >= 17:
                detail = "VIN " + System.Text.Encoding.ASCII.GetString(payload, 0, 17);
                if (payload.Length >= 19) source = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(17));
                break;
            case DoipPayloadType.GenericHeaderNack when payload.Length >= 1:
                detail = $"nack code 0x{payload[0]:X2}";
                break;
        }
        var name = type == DoipPayloadType.Unknown
            ? string.Create(CultureInfo.InvariantCulture, $"unknown payload type 0x{raw:X4}")
            : type.ToString();
        return new DoipMessage(ts, transport, src, dst, version, raw, type, name, payload, source, target, detail, packetIndex);
    }

    private static string RoutingResponseName(byte code) => code switch
    {
        0x00 => "unknown source address",
        0x01 => "all sockets registered",
        0x02 => "different source address already registered",
        0x03 => "source address already active on another socket",
        0x04 => "missing authentication",
        0x05 => "rejected confirmation",
        0x06 => "unsupported routing activation type",
        0x10 => "successfully activated",
        0x11 => "activated, confirmation required",
        _ => "reserved / OEM"
    };

    private static string DiagNackName(byte code) => code switch
    {
        0x02 => "invalid source address",
        0x03 => "unknown target address",
        0x04 => "diagnostic message too large",
        0x05 => "out of memory",
        0x06 => "target unreachable",
        0x07 => "unknown network",
        0x08 => "transport protocol error",
        _ => "reserved / OEM"
    };

    private static void Issue(List<string> issues, string text)
    {
        if (issues.Count < MaxIssues) issues.Add(text);
        else if (issues.Count == MaxIssues) issues.Add("Further DoIP read issues were suppressed.");
    }
}
