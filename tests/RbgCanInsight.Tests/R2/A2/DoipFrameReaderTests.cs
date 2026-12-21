using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using RbgCanInsight.TraceIO;
using RbgCanInsight.TraceIO.Doip;
using Xunit;

namespace RbgCanInsight.Tests.R2.A2;

public sealed class DoipFrameReaderTests
{
    private const int Tester = 50000;
    private const int Gw = 13400;

    private static byte[] RoutingRequest() =>
        PcapBuilder.Doip(0x0005, [0x0E, 0x80, 0x00, 0, 0, 0, 0]);

    [Fact]
    public void ParsesRoutingActivationAndDiagnosticExchange()
    {
        var request = PcapBuilder.DiagnosticMessage(0x0E80, 0x1010, 0x22, 0xF1, 0x90);
        var response = PcapBuilder.DiagnosticMessage(0x1010, 0x0E80, 0x62, 0xF1, 0x90, 0x41, 0x42);
        var pcap = new PcapBuilder()
            .Packet(PcapBuilder.Tcp(RoutingRequest(), 1000, Tester, Gw))
            .Packet(PcapBuilder.Tcp(PcapBuilder.Doip(0x0006, [0x0E, 0x80, 0x10, 0x10, 0x10, 0, 0, 0, 0]), 5000, Gw, Tester, 2, 1))
            .Packet(PcapBuilder.Tcp(request, 1015, Tester, Gw))
            .Packet(PcapBuilder.Tcp(PcapBuilder.Doip(0x8002, [0x10, 0x10, 0x0E, 0x80, 0x00]), 5017, Gw, Tester, 2, 1))
            .Packet(PcapBuilder.Tcp(response, 5030, Gw, Tester, 2, 1))
            .ToPcap();
        var result = DoipFrameReader.Read(pcap);
        Assert.Empty(result.Issues);
        Assert.Equal(5, result.Messages.Count);
        Assert.Equal(DoipPayloadType.RoutingActivationRequest, result.Messages[0].PayloadType);
        Assert.Equal((ushort)0x0E80, result.Messages[0].SourceAddress);
        Assert.Equal(DoipPayloadType.RoutingActivationResponse, result.Messages[1].PayloadType);
        Assert.Contains("successfully activated", result.Messages[1].Detail);
        Assert.Equal(DoipPayloadType.DiagnosticPositiveAck, result.Messages[3].PayloadType);
        Assert.Equal(2, result.UdsMessages.Count);
        Assert.Equal(new byte[] { 0x22, 0xF1, 0x90 }, result.UdsMessages[0].Payload);
        Assert.Equal((ushort)0x0E80, result.UdsMessages[0].SourceAddress);
        Assert.Equal((ushort)0x1010, result.UdsMessages[0].TargetAddress);
        Assert.Equal(new byte[] { 0x62, 0xF1, 0x90, 0x41, 0x42 }, result.UdsMessages[1].Payload);
        Assert.True(result.UdsMessages[1].TimestampNanoseconds > result.UdsMessages[0].TimestampNanoseconds);
    }

    [Fact]
    public void HugeCapturedLengthDoesNotOverflowAndIsReportedAsTruncated()
    {
        var file = new byte[24 + 16];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(file, 0xA1B2C3D4);
        file[20] = 1; // Ethernet
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(24 + 8), 0x7FFFFFF0u);
        var result = DoipFrameReader.Read(file);
        Assert.Empty(result.Messages);
        Assert.Contains(result.Issues, i => i.Contains("Truncated", StringComparison.Ordinal));

    }

    [Fact]
    public void FragmentedTcpSegmentIsReassembled()
    {
        var msg = PcapBuilder.DiagnosticMessage(0x0E80, 0x1010, 0x22, 0xF1, 0x90, 0xAA, 0xBB, 0xCC);
        var a = msg[..9];
        var b = msg[9..];
        var pcap = new PcapBuilder()
            .Packet(PcapBuilder.Tcp(a, 100, Tester, Gw))
            .Packet(PcapBuilder.Tcp(b, 100 + (uint)a.Length, Tester, Gw))
            .ToPcapng();
        var result = DoipFrameReader.Read(pcap);
        var m = Assert.Single(result.Messages);
        Assert.Equal(DoipPayloadType.DiagnosticMessage, m.PayloadType);
        Assert.Equal(new byte[] { 0x22, 0xF1, 0x90, 0xAA, 0xBB, 0xCC }, Assert.Single(result.UdsMessages).Payload);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public void TwoMessagesInOneSegmentAndRetransmissionIgnored()
    {
        var m1 = PcapBuilder.DiagnosticMessage(0x0E80, 0x1010, 0x3E, 0x00);
        var m2 = PcapBuilder.DiagnosticMessage(0x0E80, 0x1010, 0x10, 0x03);
        byte[] both = [.. m1, .. m2];
        var pcap = new PcapBuilder()
            .Packet(PcapBuilder.Tcp(both, 10, Tester, Gw))
            .Packet(PcapBuilder.Tcp(both, 10, Tester, Gw)) // retransmission
            .ToPcap();
        var result = DoipFrameReader.Read(pcap);
        Assert.Equal(2, result.UdsMessages.Count);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public void TcpGapRestartsStreamAndReportsIssue()
    {
        var m1 = PcapBuilder.DiagnosticMessage(0x0E80, 0x1010, 0x3E, 0x00);
        var m2 = PcapBuilder.DiagnosticMessage(0x0E80, 0x1010, 0x10, 0x03);
        var pcap = new PcapBuilder()
            .Packet(PcapBuilder.Tcp(m1, 10, Tester, Gw))
            .Packet(PcapBuilder.Tcp(m2, 10 + (uint)m1.Length + 50, Tester, Gw)) // 50 bytes missing
            .ToPcap();
        var result = DoipFrameReader.Read(pcap);
        Assert.Equal(2, result.UdsMessages.Count);
        Assert.Contains(result.Issues, i => i.Contains("TCP gap of 50"));
    }

    [Fact]
    public void AckOnlyAndNegativeAckAreDecoded()
    {
        var pcap = new PcapBuilder()
            .Packet(PcapBuilder.Tcp([], 5, Gw, Tester, 2, 1, flags: 0x10)) // pure ACK, no payload
            .Packet(PcapBuilder.Tcp(PcapBuilder.Doip(0x8003, [0x10, 0x10, 0x0E, 0x80, 0x06]), 9, Gw, Tester, 2, 1))
            .ToPcap();
        var result = DoipFrameReader.Read(pcap);
        var m = Assert.Single(result.Messages);
        Assert.Equal(DoipPayloadType.DiagnosticNegativeAck, m.PayloadType);
        Assert.Contains("target unreachable", m.Detail);
        Assert.Empty(result.UdsMessages);
    }

    [Fact]
    public void UnknownPayloadTypeAndUdpAnnouncement()
    {
        var vin = "TESTVIN0000000001"u8.ToArray();
        byte[] announce = [.. vin, 0x10, 0x10, .. new byte[6], .. new byte[6], 0, 0];
        var pcap = new PcapBuilder()
            .Packet(PcapBuilder.Udp(PcapBuilder.Doip(0x0004, announce), Gw, 40000))
            .Packet(PcapBuilder.Tcp(PcapBuilder.Doip(0x1234, [1, 2, 3]), 1, Tester, Gw))
            .ToPcap();
        var result = DoipFrameReader.Read(pcap);
        Assert.Equal(2, result.Messages.Count);
        Assert.Equal(DoipTransport.Udp, result.Messages[0].Transport);
        Assert.Equal(DoipPayloadType.VehicleAnnouncement, result.Messages[0].PayloadType);
        Assert.Contains("TESTVIN0000000001", result.Messages[0].Detail);
        Assert.Equal((ushort)0x1010, result.Messages[0].SourceAddress);
        Assert.Equal(DoipPayloadType.Unknown, result.Messages[1].PayloadType);
        Assert.Equal((ushort)0x1234, result.Messages[1].RawPayloadType);
        Assert.Contains("0x1234", result.Messages[1].Name);
    }

    [Fact]
    public void NonDoipTrafficVlanAndBadHeaderAreHandled()
    {
        var pcap = new PcapBuilder()
            .Packet(PcapBuilder.Tcp([1, 2, 3, 4, 5, 6, 7, 8, 9], 1, 5000, 80)) // other port: skipped
            .Packet(PcapBuilder.Tcp(PcapBuilder.DiagnosticMessage(0x0E80, 0x1010, 0x3E, 0x80), 1, Tester, Gw, vlan: true))
            .Packet(PcapBuilder.Tcp([0x02, 0x00, 0, 0, 0, 0, 0, 0], 100, 40001, Gw)) // inverse version wrong
            .ToPcap();
        var result = DoipFrameReader.Read(pcap);
        Assert.Equal(1, result.SkippedPackets);
        Assert.Single(result.UdsMessages);
        Assert.Contains(result.Issues, i => i.Contains("Not a DoIP header"));
    }

    [Fact]
    public void GarbageAndEmptyCapturesDoNotThrow()
    {
        Assert.Contains("unknown magic", Assert.Single(DoipFrameReader.Read([1, 2, 3, 4, 5, 6, 7, 8]).Issues));
        Assert.NotEmpty(DoipFrameReader.Read([1, 2]).Issues);
        var empty = DoipFrameReader.Read(new PcapBuilder().ToPcap());
        Assert.False(empty.HasDoip);
        var truncated = new PcapBuilder().Packet(PcapBuilder.Tcp(RoutingRequest(), 1, Tester, Gw)).ToPcap();
        var cut = DoipFrameReader.Read(truncated.AsSpan(0, truncated.Length - 5));
        Assert.Contains(cut.Issues, i => i.Contains("Truncated"));
    }

    [Fact]
    public void CancellationIsHonoured()
    {
        var pcap = new PcapBuilder().Packet(PcapBuilder.Tcp(RoutingRequest(), 1, Tester, Gw)).ToPcap();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => DoipFrameReader.Read(pcap, cts.Token));
    }

    [Fact]
    public async Task ImporterEntryPointReadsFileAndAdapterProducesIsoTpMessages()
    {
        var pcap = new PcapBuilder()
            .Packet(PcapBuilder.Tcp(PcapBuilder.DiagnosticMessage(0x0E80, 0x1010, 0x22, 0xF1, 0x90), 1, Tester, Gw))
            .Packet(PcapBuilder.Tcp(PcapBuilder.DiagnosticMessage(0x1010, 0x0E80, 0x62, 0xF1, 0x90, 0x55), 1, Gw, Tester, 2, 1))
            .ToPcapng();
        var path = Path.Combine(Path.GetTempPath(), "doip-" + Guid.NewGuid().ToString("N") + ".pcapng");
        try
        {
            await File.WriteAllBytesAsync(path, pcap);
            var result = await TraceImporter.ReadDoipAsync(path);
            var messages = DoipUdsAdapter.ToIsoTpMessages(result);
            Assert.Equal(2, messages.Count);
            Assert.All(messages, m => Assert.True(m.IsComplete));
            Assert.Equal(messages[0].Channel, messages[1].Channel);
            Assert.Equal(0x0E801010u, messages[0].Identifier);
            Assert.Equal(0x10100E80u, messages[1].Identifier);
            Assert.Equal(0x22, messages[0].Payload[0]);
            Assert.Equal("Ethernet / DoIP", DoipUdsAdapter.TransportName);
        }
        finally { File.Delete(path); }
    }
}
