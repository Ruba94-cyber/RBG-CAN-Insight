using System.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using RbgCanInsight.TraceIO.Doip;
using Xunit;

namespace RbgCanInsight.Tests.R3.B3;

public sealed class DoipReassemblyTests
{
    private const int Tester = 50000;
    private const int Gw = 13400;

    private static byte[] Msg(byte sid, byte b) => PcapBuilder.DiagnosticMessage(0x0E80, 0x1010, sid, b);

    [Fact]
    public void NewConnectionDoesNotSilentlyDropHeldData()
    {
        var m = Msg(0x3E, 1);
        var pcap = new PcapBuilder()
            .Packet(PcapBuilder.Tcp([], 9, Tester, Gw, flags: 0x02))
            .Packet(PcapBuilder.Tcp(m, 40, Tester, Gw)) // 30 bytes are missing before it
            .Packet(PcapBuilder.Tcp([], 5000, Tester, Gw, flags: 0x02))
            .ToPcap();
        var result = DoipFrameReader.Read(pcap);
        Assert.Single(result.UdsMessages);
        Assert.Contains(result.Issues, i => i.Contains("TCP gap of 30"));
    }

    [Fact]
    public void FinAheadOfAGapWaitsForTheRetransmission()
    {
        var m1 = Msg(0x3E, 0);
        var m2 = Msg(0x3E, 1);
        var length = (uint)m1.Length;
        var pcap = new PcapBuilder()
            .Packet(PcapBuilder.Tcp([], 9, Tester, Gw, flags: 0x02))
            .Packet(PcapBuilder.Tcp(m2, 10 + length, Tester, Gw))
            .Packet(PcapBuilder.Tcp([], 10 + 2 * length, Tester, Gw, flags: 0x11))
            .Packet(PcapBuilder.Tcp(m1, 10, Tester, Gw))
            .ToPcap();
        var result = DoipFrameReader.Read(pcap);
        Assert.Empty(result.Issues);
        Assert.Equal(new byte[] { 0, 1 }, result.UdsMessages.Select(u => u.Payload[1]).ToArray());
    }

    [Fact]
    public void SegmentHalfTheSequenceSpaceAwayIsIgnored()
    {
        var pcap = new PcapBuilder()
            .Packet(PcapBuilder.Tcp([], 9, Tester, Gw, flags: 0x02))
            .Packet(PcapBuilder.Tcp(Msg(0x3E, 0), unchecked(10 + 0x8000_0000u), Tester, Gw))
            .Packet(PcapBuilder.Tcp(Msg(0x3E, 1), 10, Tester, Gw))
            .ToPcap();
        var result = DoipFrameReader.Read(pcap);
        Assert.Equal(1, Assert.Single(result.UdsMessages).Payload[1]);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public void SwappedSegmentsReassemble()
    {
        var m = PcapBuilder.DiagnosticMessage(0x0E80, 0x1010, 0x22, 0xF1, 0x90, 0xAA, 0xBB, 0xCC);
        var a = m[..9];
        var b = m[9..];
        var pcap = new PcapBuilder()
            .Packet(PcapBuilder.Tcp(b, 100 + (uint)a.Length, Tester, Gw)) // arrives first
            .Packet(PcapBuilder.Tcp(a, 100, Tester, Gw))
            .ToPcap();
        // The first packet defines the start of an unsynchronised capture, so use a SYN to anchor the stream.
        var anchored = new PcapBuilder()
            .Packet(PcapBuilder.Tcp([], 99, Tester, Gw, flags: 0x02))
            .Packet(PcapBuilder.Tcp(b, 100 + (uint)a.Length, Tester, Gw))
            .Packet(PcapBuilder.Tcp(a, 100, Tester, Gw))
            .ToPcap();
        var result = DoipFrameReader.Read(anchored);
        Assert.Empty(result.Issues);
        Assert.Equal(new byte[] { 0x22, 0xF1, 0x90, 0xAA, 0xBB, 0xCC }, Assert.Single(result.UdsMessages).Payload);
        Assert.NotEmpty(pcap);
    }

    [Fact]
    public void ManyOutOfOrderMessagesKeepSequenceOrder()
    {
        var msgs = Enumerable.Range(0, 5).Select(i => Msg(0x3E, (byte)i)).ToList();
        var pcap = new PcapBuilder().Packet(PcapBuilder.Tcp([], 9, Tester, Gw, flags: 0x02));
        var offsets = new List<uint>();
        uint seq = 10;
        foreach (var m in msgs) { offsets.Add(seq); seq += (uint)m.Length; }
        foreach (var i in new[] { 2, 0, 4, 1, 3 })
            pcap.Packet(PcapBuilder.Tcp(msgs[i], offsets[i], Tester, Gw));
        var result = DoipFrameReader.Read(pcap.ToPcap());
        Assert.Empty(result.Issues);
        Assert.Equal(new byte[] { 0, 1, 2, 3, 4 }, result.UdsMessages.Select(u => u.Payload[1]).ToArray());
    }

    [Fact]
    public void LostSegmentReportsGapAndContinues()
    {
        var m1 = Msg(0x3E, 0);
        var m3 = Msg(0x3E, 2);
        var pcap = new PcapBuilder()
            .Packet(PcapBuilder.Tcp([], 9, Tester, Gw, flags: 0x02))
            .Packet(PcapBuilder.Tcp(m1, 10, Tester, Gw))
            .Packet(PcapBuilder.Tcp(m3, 10 + (uint)m1.Length + 30, Tester, Gw))
            .ToPcap();
        var result = DoipFrameReader.Read(pcap);
        Assert.Equal(2, result.UdsMessages.Count);
        Assert.Contains(result.Issues, i => i.Contains("TCP gap of 30"));
    }

    [Fact]
    public void ExhaustedSegmentBudgetRestartsStream()
    {
        var pcap = new PcapBuilder().Packet(PcapBuilder.Tcp([], 9, Tester, Gw, flags: 0x02));
        // Leave a hole at the start, then send more future segments than the reorder buffer holds.
        uint seq = 10 + 100;
        for (var i = 0; i < DoipFrameReader.ReorderMaxSegments + 5; i++)
        {
            var m = Msg(0x3E, (byte)i);
            pcap.Packet(PcapBuilder.Tcp(m, seq, Tester, Gw));
            seq += (uint)m.Length;
        }
        var result = DoipFrameReader.Read(pcap.ToPcap());
        Assert.Contains(result.Issues, i => i.Contains("TCP gap of 100"));
        Assert.Equal(DoipFrameReader.ReorderMaxSegments + 5, result.UdsMessages.Count);
    }

    [Fact]
    public void OverlappingRetransmissionDoesNotDuplicate()
    {
        var m1 = Msg(0x3E, 0);
        var m2 = Msg(0x3E, 1);
        byte[] both = [.. m1, .. m2];
        var pcap = new PcapBuilder()
            .Packet(PcapBuilder.Tcp([], 9, Tester, Gw, flags: 0x02))
            .Packet(PcapBuilder.Tcp(m1, 10, Tester, Gw))
            .Packet(PcapBuilder.Tcp(both, 10, Tester, Gw)) // overlaps the first segment
            .ToPcap();
        var result = DoipFrameReader.Read(pcap);
        Assert.Empty(result.Issues);
        Assert.Equal(2, result.UdsMessages.Count);
    }

    [Fact]
    public void FutureSegmentRetransmittedTwiceIsCountedOnce()
    {
        var m1 = Msg(0x3E, 0);
        var m2 = Msg(0x3E, 1);
        var pcap = new PcapBuilder()
            .Packet(PcapBuilder.Tcp([], 9, Tester, Gw, flags: 0x02))
            .Packet(PcapBuilder.Tcp(m2, 10 + (uint)m1.Length, Tester, Gw))
            .Packet(PcapBuilder.Tcp(m2, 10 + (uint)m1.Length, Tester, Gw))
            .Packet(PcapBuilder.Tcp(m1, 10, Tester, Gw))
            .ToPcap();
        var result = DoipFrameReader.Read(pcap);
        Assert.Empty(result.Issues);
        Assert.Equal(2, result.UdsMessages.Count);
    }

    [Fact]
    public void LargeMessageInSingleByteSegmentsCompletesQuickly()
    {
        // 256 KiB message in 1-byte segments: linear append keeps this well under the time bound.
        var user = new byte[256 * 1024];
        for (var i = 0; i < user.Length; i++) user[i] = (byte)(i * 7);
        var msg = PcapBuilder.DiagnosticMessage(0x0E80, 0x1010, user);
        var pcap = new PcapBuilder().Packet(PcapBuilder.Tcp([], 9, Tester, Gw, flags: 0x02));
        for (var i = 0; i < msg.Length; i++)
            pcap.Packet(PcapBuilder.Tcp([msg[i]], 10 + (uint)i, Tester, Gw), 0);
        var bytes = pcap.ToPcap();
        var sw = Stopwatch.StartNew();
        var result = DoipFrameReader.Read(bytes);
        sw.Stop();
        Assert.Empty(result.Issues);
        Assert.Equal(user, Assert.Single(result.UdsMessages).Payload);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"reassembly took {sw.Elapsed}");
    }
}
