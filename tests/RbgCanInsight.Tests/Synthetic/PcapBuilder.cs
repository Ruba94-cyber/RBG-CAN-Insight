using System.Buffers.Binary;

namespace RbgCanInsight.Tests.Synthetic;

/// <summary>Builds synthetic Ethernet / IPv4 / TCP / UDP packets, DoIP messages and pcap / pcapng files.</summary>
public sealed class PcapBuilder
{
    private readonly List<(long Ns, byte[] Data)> _packets = [];
    private long _ns = 1_700_000_000L * 1_000_000_000L;

    public PcapBuilder Packet(byte[] ethernetFrame, long advanceMs = 1)
    {
        _ns += advanceMs * 1_000_000;
        _packets.Add((_ns, ethernetFrame));
        return this;
    }

    public static byte[] Doip(ushort payloadType, byte[] payload, byte version = 0x02)
    {
        var d = new byte[8 + payload.Length];
        d[0] = version;
        d[1] = (byte)~version;
        BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(2), payloadType);
        BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(4), (uint)payload.Length);
        payload.CopyTo(d, 8);
        return d;
    }

    public static byte[] DiagnosticMessage(ushort source, ushort target, params byte[] uds) =>
        Doip(0x8001, [(byte)(source >> 8), (byte)source, (byte)(target >> 8), (byte)target, .. uds]);

    public static byte[] Tcp(byte[] payload, uint seq, int srcPort, int dstPort, byte srcHost = 1, byte dstHost = 2,
        byte flags = 0x18, bool vlan = false) =>
        Ethernet(Ipv4(6, srcHost, dstHost, TcpHeader(payload, seq, srcPort, dstPort, flags)), vlan);

    public static byte[] Udp(byte[] payload, int srcPort, int dstPort, byte srcHost = 1, byte dstHost = 2)
    {
        var udp = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt16BigEndian(udp.AsSpan(0), (ushort)srcPort);
        BinaryPrimitives.WriteUInt16BigEndian(udp.AsSpan(2), (ushort)dstPort);
        BinaryPrimitives.WriteUInt16BigEndian(udp.AsSpan(4), (ushort)udp.Length);
        payload.CopyTo(udp, 8);
        return Ethernet(Ipv4(17, srcHost, dstHost, udp), false);
    }

    private static byte[] TcpHeader(byte[] payload, uint seq, int srcPort, int dstPort, byte flags)
    {
        var tcp = new byte[20 + payload.Length];
        BinaryPrimitives.WriteUInt16BigEndian(tcp.AsSpan(0), (ushort)srcPort);
        BinaryPrimitives.WriteUInt16BigEndian(tcp.AsSpan(2), (ushort)dstPort);
        BinaryPrimitives.WriteUInt32BigEndian(tcp.AsSpan(4), seq);
        tcp[12] = 5 << 4;
        tcp[13] = flags;
        payload.CopyTo(tcp, 20);
        return tcp;
    }

    private static byte[] Ipv4(byte protocol, byte src, byte dst, byte[] body)
    {
        var ip = new byte[20 + body.Length];
        ip[0] = 0x45;
        BinaryPrimitives.WriteUInt16BigEndian(ip.AsSpan(2), (ushort)ip.Length);
        ip[8] = 64;
        ip[9] = protocol;
        ip[12] = 10; ip[13] = 0; ip[14] = 0; ip[15] = src;
        ip[16] = 10; ip[17] = 0; ip[18] = 0; ip[19] = dst;
        body.CopyTo(ip, 20);
        return ip;
    }

    private static byte[] Ethernet(byte[] ip, bool vlan)
    {
        var head = vlan ? 18 : 14;
        var f = new byte[head + ip.Length];
        f[5] = 2; f[11] = 1;
        if (vlan)
        {
            f[12] = 0x81; f[13] = 0x00; f[14] = 0x00; f[15] = 0x05; f[16] = 0x08; f[17] = 0x00;
        }
        else { f[12] = 0x08; f[13] = 0x00; }
        ip.CopyTo(f, head);
        return f;
    }

    public byte[] ToPcap(bool nano = false)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(nano ? 0xA1B23C4Du : 0xA1B2C3D4u);
        w.Write((ushort)2); w.Write((ushort)4); w.Write(0); w.Write(0u); w.Write(65535u); w.Write(1u);
        foreach (var (ns, data) in _packets)
        {
            w.Write((uint)(ns / 1_000_000_000L));
            w.Write((uint)(nano ? ns % 1_000_000_000L : ns % 1_000_000_000L / 1000));
            w.Write((uint)data.Length); w.Write((uint)data.Length);
            w.Write(data);
        }
        return ms.ToArray();
    }

    public byte[] ToPcapng()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        void Block(uint type, byte[] body)
        {
            var padded = (body.Length + 3) & ~3;
            var total = (uint)(12 + padded);
            w.Write(type); w.Write(total); w.Write(body);
            w.Write(new byte[padded - body.Length]);
            w.Write(total);
        }
        Block(0x0A0D0D0A, [0x4D, 0x3C, 0x2B, 0x1A, 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);
        // IDB: Ethernet, snaplen, if_tsresol = 9 (nanoseconds)
        Block(1, [1, 0, 0, 0, 0xFF, 0xFF, 0, 0, 9, 0, 1, 0, 9, 0, 0, 0, 0, 0, 0, 0]);
        foreach (var (ns, data) in _packets)
        {
            using var body = new MemoryStream();
            using var bw = new BinaryWriter(body);
            bw.Write(0u); bw.Write((uint)((ulong)ns >> 32)); bw.Write((uint)ns);
            bw.Write((uint)data.Length); bw.Write((uint)data.Length); bw.Write(data);
            Block(6, body.ToArray());
        }
        return ms.ToArray();
    }
}
