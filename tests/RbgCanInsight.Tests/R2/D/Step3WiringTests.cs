using RbgCanInsight.Analysis;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Diagnostics.Obd;
using RbgCanInsight.Tests.Synthetic;
using RbgCanInsight.TraceIO.Doip;
using Xunit;

namespace RbgCanInsight.Tests.R2.D;

public sealed class Step3WiringTests
{
    private static IsoTpMessage Msg(long t, uint id, params byte[] payload) =>
        new(0, id, true, t, t, [(int)(t / 1000)], payload, true, string.Empty);

    [Fact]
    public void WwhDidIsDecodedInReadDataByIdentifier()
    {
        var request = Msg(1000, 0x0E801010, 0x22, 0xF4, 0x0C);
        var response = Msg(2000, 0x10100E80, 0x62, 0xF4, 0x0C, 0x1A, 0xF8);
        var op = UdsServiceDecoder.Decode(request, [response], []);
        var v = Assert.Single(op.Values);
        Assert.Equal(("1726", "rpm"), (v.Physical, v.Unit));
        Assert.Contains("Engine speed", v.Name);
        Assert.Equal(1726, v.NumericValue);
        Assert.Contains("OBD PID 0x0C", op.ObjectText);
    }

    [Fact]
    public void WwhPidsSegmentInMultiDidResponse()
    {
        var request = Msg(1000, 0x0E801010, 0x22, 0xF4, 0x0C, 0xF4, 0x0D);
        var response = Msg(2000, 0x10100E80, 0x62, 0xF4, 0x0C, 0x1A, 0xF8, 0xF4, 0x0D, 0x32);
        var op = UdsServiceDecoder.Decode(request, [response], []);
        Assert.Equal(2, op.Values.Count);
        Assert.Equal(50, op.Values[1].NumericValue);
    }

    [Fact]
    public void WwhTestResultAndInfoTypeAreDecoded()
    {
        var test = Msg(2000, 0x10100E80, 0x62, 0xF5, 0x01, 0x80, 0x0B, 0x05, 0xDC, 0x03, 0xE8, 0x07, 0xD0);
        var op = UdsServiceDecoder.Decode(Msg(1000, 0x0E801010, 0x22, 0xF5, 0x01), [test], []);
        Assert.Contains("pass", Assert.Single(op.Values).Physical);
    }

    [Fact]
    public void WwhDtcReportRowsAreDescribed()
    {
        // 0x42: sub, functional group, availability mask, format 0x04 (ISO 14229-1), severity, DTC(3), status
        var report = new byte[] { 0x59, 0x42, 0x33, 0xFF, 0xE0, 0x04, 0x41, 0x01, 0x33, 0x17, 0x09 };
        var op = UdsServiceDecoder.Decode(Msg(1000, 0x0E801010, 0x19, 0x42, 0xFF, 0x33, 0x01), [Msg(2000, 0x10100E80, report)], []);
        var dtc = Assert.Single(op.Dtcs);
        Assert.StartsWith("P0133-17", dtc.ExtraData);
        Assert.Contains("class A", dtc.ExtraData);
    }

    [Fact]
    public void ObdValueTextDescribesReadinessAndTests()
    {
        var readiness = ObdDecoder.DecodePid(0x01, 0x01, [0x00, 0x07, 0xE5, 0xE5]);
        var text = ObdValueText.Describe(readiness);
        Assert.Contains("monitor(s) supported", text);
        var wwh = WwhObdDecoder.DecodeDid(0xF501, [0x80, 0x0B, 0x05, 0xDC, 0x03, 0xE8, 0x07, 0xD0])!;
        Assert.Contains("pass", ObdValueText.Describe(wwh.Values[0]));
        Assert.Equal("06 On-board monitoring test results", ObdValueText.ModeLabel(0x06));
    }

    [Fact]
    public void J1939LabelsNameDmAndEtp()
    {
        Assert.Equal("0x0FECA · DM1", J1939TransportLabels.PgnLabel(0xFECA));
        Assert.StartsWith("ETP", J1939TransportLabels.KindLabel(J1939TransportKind.Etp));
        Assert.StartsWith("BAM", J1939TransportLabels.KindLabel(J1939TransportKind.Bam));
        Assert.StartsWith("0x12345", J1939TransportLabels.PgnLabel(0x12345));
    }

    [Theory]
    [InlineData(0, 0, DoipDiagnostics.RefreshPlan.Clear)]
    [InlineData(0, 2, DoipDiagnostics.RefreshPlan.DoipOnly)]
    [InlineData(5, 0, DoipDiagnostics.RefreshPlan.Full)]
    [InlineData(5, 2, DoipDiagnostics.RefreshPlan.Full)]
    public void RefreshPlanKeepsDoipMessagesWithoutCanFrames(int frames, int doip, DoipDiagnostics.RefreshPlan expected) =>
        Assert.Equal(expected, DoipDiagnostics.PlanRefresh(frames, doip));

    [Fact]
    public void RefreshReanalyzesDoipOnlyCaptureWithoutCanConversations()
    {
        var messages = new[]
        {
            Msg(1000, 0x0E801010, 0x22, 0xF1, 0x90),
            Msg(2000, 0x10100E80, 0x62, 0xF1, 0x90, 0x41, 0x42)
        };
        var (doip, conversations) = DoipDiagnostics.Refresh([], messages, null, null);
        Assert.NotEmpty(conversations);
        Assert.Equal(doip.Conversations.Count, conversations.Count);
        Assert.All(conversations, c => Assert.Contains("Ethernet / DoIP", c.Ecu));
        // A window that excludes the messages removes the rows, as the load did.
        var (_, windowed) = DoipDiagnostics.Refresh([], messages, null, (5000, 6000));
        Assert.Empty(windowed);
    }

    [Fact]
    public async Task DoipCaptureFeedsConversationsLabelledEthernet()
    {
        var pcap = new PcapBuilder()
            .Packet(PcapBuilder.Tcp(PcapBuilder.DiagnosticMessage(0x0E80, 0x1010, 0x22, 0xF1, 0x90), 1, 50000, 13400))
            .Packet(PcapBuilder.Tcp(PcapBuilder.DiagnosticMessage(0x1010, 0x0E80, 0x62, 0xF1, 0x90, 0x41, 0x42), 1, 13400, 50000, 2, 1))
            .ToPcapng();
        var path = Path.Combine(Path.GetTempPath(), "doip-d-" + Guid.NewGuid().ToString("N") + ".pcapng");
        try
        {
            await File.WriteAllBytesAsync(path, pcap);
            var capture = await RbgCanInsight.TraceIO.TraceImporter.ReadDoipAsync(path);
            var result = DoipDiagnostics.Analyze(DoipUdsAdapter.ToIsoTpMessages(capture));
            Assert.Equal("Ethernet / DoIP", result.SourceLabel);
            var t = Assert.Single(result.Transactions);
            Assert.Equal(DiagnosticOutcome.Positive, t.Outcome);
            var c = Assert.Single(result.Conversations);
            Assert.Contains("Ethernet / DoIP", c.Ecu);
            Assert.Contains("VIN", c.Subject, StringComparison.OrdinalIgnoreCase);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void EmptyDoipCaptureYieldsEmptyResult() =>
        Assert.Empty(DoipDiagnostics.Analyze([]).Conversations);

    private static async Task<DoipDiagnosticsResult> AnalyzeDoipAsync()
    {
        var pcap = new PcapBuilder()
            .Packet(PcapBuilder.Tcp(PcapBuilder.DiagnosticMessage(0x0E80, 0x1010, 0x22, 0xF1, 0x90), 1, 50000, 13400))
            .Packet(PcapBuilder.Tcp(PcapBuilder.DiagnosticMessage(0x1010, 0x0E80, 0x62, 0xF1, 0x90, 0x41, 0x42), 1, 13400, 50000, 2, 1))
            .ToPcapng();
        var path = Path.Combine(Path.GetTempPath(), "doip-idx-" + Guid.NewGuid().ToString("N") + ".pcapng");
        try
        {
            await File.WriteAllBytesAsync(path, pcap);
            var capture = await RbgCanInsight.TraceIO.TraceImporter.ReadDoipAsync(path);
            return DoipDiagnostics.Analyze(DoipUdsAdapter.ToIsoTpMessages(capture));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DoipConversationHasNoCanFrameIndexAndShowsPcapPacket()
    {
        var result = await AnalyzeDoipAsync();
        var c = Assert.Single(result.Conversations);
        Assert.Empty(c.FrameIndices);
        Assert.NotEmpty(c.PcapPackets);
        Assert.True(c.IsDoip);
        Assert.Empty(Assert.Single(result.Transactions).FrameIndices);
        var row = DiagnosticConversationRows.BuildRow(c, _ => "x");
        Assert.Equal(-1, row.FirstFrameIndex);
        Assert.Contains("pcap #" + c.PcapPackets[0], row.SourceText);
    }

    [Fact]
    public async Task DoipWindowFilterKeepsOnlyConversationsInsideWindow()
    {
        var result = await AnalyzeDoipAsync();
        var t = Assert.Single(result.Conversations).TimestampNanoseconds;
        Assert.Single(DoipDiagnostics.FilterToWindow(result, t, t).Conversations);
        Assert.Empty(DoipDiagnostics.FilterToWindow(result, t + 1, t + 10).Conversations);
        Assert.Empty(DoipDiagnostics.FilterToWindow(result, 0, t - 1).Transactions);
    }

    [Fact]
    public async Task DoipAnalyzeWithWindowIsRepeatableAfterCatalogChange()
    {
        var all = await AnalyzeDoipAsync();
        var t = Assert.Single(all.Conversations).TimestampNanoseconds;
        var pcap = new PcapBuilder()
            .Packet(PcapBuilder.Tcp(PcapBuilder.DiagnosticMessage(0x0E80, 0x1010, 0x22, 0xF1, 0x90), 1, 50000, 13400))
            .Packet(PcapBuilder.Tcp(PcapBuilder.DiagnosticMessage(0x1010, 0x0E80, 0x62, 0xF1, 0x90, 0x41, 0x42), 1, 13400, 50000, 2, 1))
            .ToPcapng();
        var path = Path.Combine(Path.GetTempPath(), "doip-win-" + Guid.NewGuid().ToString("N") + ".pcapng");
        try
        {
            await File.WriteAllBytesAsync(path, pcap);
            var messages = DoipUdsAdapter.ToIsoTpMessages(await RbgCanInsight.TraceIO.TraceImporter.ReadDoipAsync(path));
            Assert.Single(DoipDiagnostics.Analyze(messages, [], (t, t)).Conversations);
            Assert.Empty(DoipDiagnostics.Analyze(messages, [], (t + 1, t + 2)).Conversations);
            Assert.Single(DoipDiagnostics.Analyze(messages, [], null).Conversations);
        }
        finally { File.Delete(path); }
    }
}
