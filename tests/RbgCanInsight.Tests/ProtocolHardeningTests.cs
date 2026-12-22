using System.Buffers.Binary;
using System.Text;
using RbgCanInsight.Analysis;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using RbgCanInsight.TraceIO.Doip;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class ProtocolHardeningTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "rbg-hardening-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
        }
        catch (IOException)
        {
        }
    }

    private static CanFrame Std(uint id, byte[] data, long tsNs, int channel = 0) =>
        new(channel, id, data, tsNs, CanFrameFlags.None);

    private static CanFrame Ext(uint id, byte[] data, long tsNs, int channel = 0) =>
        new(channel, id, data, tsNs, CanFrameFlags.Extended);

    private static CanFrame Fd(uint id, byte[] data, long tsNs, int channel = 0) =>
        new(channel, id, data, tsNs, CanFrameFlags.FlexibleDataRate);

    private static IsoTpMessage Msg(int channel, uint id, bool ext, long startNs, long endNs, byte[] payload, int frameIndex = 0) =>
        new(channel, id, ext, startNs, endNs, [frameIndex], payload, true, string.Empty);

    private static DiagnosticTransaction Tx(
        int seq,
        string ecu,
        IsoTpMessage req,
        IsoTpMessage[] responses,
        DiagnosticOutcome outcome = DiagnosticOutcome.Positive) =>
        new(
            seq,
            req,
            responses,
            new DiagnosticEndpoint("Tester", ecu, DiagnosticDirection.TesterToEcu, DiagnosticEvidence.Inferred, "test"),
            outcome,
            UdsServiceDecoder.Decode(req, responses, [], ecu),
            req.StartTimestampNanoseconds,
            responses.Length > 0 ? responses[^1].EndTimestampNanoseconds : req.EndTimestampNanoseconds,
            responses.Length > 0 ? (responses[^1].EndTimestampNanoseconds - req.EndTimestampNanoseconds) / 1_000_000d : null,
            [.. req.FrameIndices, .. responses.SelectMany(r => r.FrameIndices)],
            string.Empty);

    // ------------------------------------------------------------------ 1. J1939 FmiNames

    [Fact]
    public void J1939FmiNames_MatchIndices22Through30()
    {
        for (var fmi = 22; fmi <= 30; fmi++)
        {
            byte[] payload = [0x00, 0xFF, 0x64, 0x00, (byte)fmi, 0x01, 0xFF, 0xFF];
            Assert.True(J1939DiagnosticDecoder.TryDecodeDm1(payload, out var decoded));
            var dtc = Assert.Single(decoded!.Dtcs);
            Assert.Equal($"Reserved ({fmi})", dtc.FmiDescription);
        }

        byte[] fmi21 = [0x00, 0xFF, 0x64, 0x00, 21, 0x01, 0xFF, 0xFF];
        Assert.True(J1939DiagnosticDecoder.TryDecodeDm1(fmi21, out var d21));
        Assert.Equal("Data drifted low", Assert.Single(d21!.Dtcs).FmiDescription);

        byte[] fmi31 = [0x00, 0xFF, 0x64, 0x00, 31, 0x01, 0xFF, 0xFF];
        Assert.True(J1939DiagnosticDecoder.TryDecodeDm1(fmi31, out var d31));
        Assert.Equal("Condition exists", Assert.Single(d31!.Dtcs).FmiDescription);
    }

    // ------------------------------------------------------------------ 2. UDS 0x19 0x14 signed FDC

    [Fact]
    public void ReadDtcFaultDetectionCounter_ExposesSignedCounterAndDecodesNegativeValues()
    {
        var report = DtcReportParser.Parse([0x59, 0x14, 0x12, 0x34, 0x56, 0x7F, 0x00, 0x00, 0x01, 0x80, 0xAA, 0xBB, 0xCC, 0xFE])!;
        Assert.Equal<byte?>([0x7F, 0x80, 0xFE], report.Entries.Select(e => e.Counter).ToArray());
        Assert.Equal<sbyte?>([127, -128, -2], report.Entries.Select(e => e.SignedCounter).ToArray());

        var req = Msg(0, 0x7E0, false, 0, 0, [0x19, 0x14]);
        var resp = Msg(0, 0x7E8, false, 1_000_000, 1_000_000, [0x59, 0x14, 0x12, 0x34, 0x56, 0x7F, 0x00, 0x00, 0x01, 0x80]);
        var decoded = UdsServiceDecoder.Decode(req, [resp], [], "ECM");
        Assert.Contains("=-128", decoded.ResponseSummary, StringComparison.Ordinal);
        Assert.Contains("=127", decoded.ResponseSummary, StringComparison.Ordinal);
        Assert.Equal("-128", decoded.Dtcs[1].ExtraData);
    }

    // ------------------------------------------------------------------ 3 & 4. ROE storeEvent, restart & window labels

    [Fact]
    public void RoeStoreEvent_Bit6IsMaskedInStateTrackerAndEcuLanes()
    {
        var setupReq = Msg(0, 0x7E0, false, 1_000, 1_000, [0x86, 0x41, 0x03, 0x08, 0x19, 0x02, 0xFF], 0);
        var setupResp = Msg(0, 0x7E8, false, 2_000, 2_000, [0xC6, 0x41, 0x00, 0x03, 0x08], 1);
        var startReq = Msg(0, 0x7E0, false, 3_000, 3_000, [0x86, 0x45], 2);
        var startResp = Msg(0, 0x7E8, false, 4_000, 4_000, [0xC6, 0x45, 0x00], 3);
        var transactions = new[]
        {
            Tx(1, "ECM", setupReq, [setupResp]),
            Tx(2, "ECM", startReq, [startResp])
        };

        var tracker = DiagnosticSessionStateTracker.Reconstruct(transactions);
        var roeChanges = tracker.Changes.Where(c => c.Kind == DiagnosticStateChangeKind.ResponseOnEventChanged).ToArray();
        Assert.Equal([0x01, 0x05], roeChanges.Select(c => c.Value));

        Assert.Equal("Response on event configured", EcuStateLanes.ResponseOnEventState(0x41));
        Assert.Equal("Response on event active", EcuStateLanes.ResponseOnEventState(0x45));
        Assert.Equal("Response on event window expired", EcuStateLanes.ResponseOnEventState(EcuStateLanes.RoeWindowExpiredValue));

        var segments = EcuStateLanes.Build(tracker.Changes)
            .Where(s => s.Lane == EcuStateLaneKind.ResponseOnEvent)
            .ToArray();
        Assert.Equal(["Response on event configured", "Response on event active"], segments.Select(s => s.State));
    }

    [Fact]
    public void RoeRestartFromStopped_AndEventWindowTimeLabels()
    {
        var t0 = 1_000_000L;
        var transactions = new[]
        {
            Tx(1, "ECM", Msg(0, 0x7E0, false, t0, t0, [0x86, 0x01, 0x03, 0x08, 0x19, 0x02, 0xFF], 0),
                [Msg(0, 0x7E8, false, t0 + 1, t0 + 1, [0xC6, 0x01, 0x00, 0x03, 0x08], 1)]),
            Tx(2, "ECM", Msg(0, 0x7E0, false, t0 + 10, t0 + 10, [0x86, 0x05], 2),
                [Msg(0, 0x7E8, false, t0 + 11, t0 + 11, [0xC6, 0x05, 0x00], 3)]),
            Tx(3, "ECM", Msg(0, 0x7E0, false, t0 + 20, t0 + 20, [0x86, 0x00], 4),
                [Msg(0, 0x7E8, false, t0 + 21, t0 + 21, [0xC6, 0x00, 0x00], 5)]),
            Tx(4, "ECM", Msg(0, 0x7E0, false, t0 + 30, t0 + 30, [0x86, 0x05], 6),
                [Msg(0, 0x7E8, false, t0 + 31, t0 + 31, [0xC6, 0x05, 0x00], 7)])
        };

        var report = ResponseOnEventTracker.Analyze(transactions);
        var setup = Assert.Single(report.Setups);
        Assert.Equal(RoeSetupState.Active, setup.State);
        Assert.Equal(t0 + 31, setup.StartedNanoseconds);

        var currentText = UdsServiceParameters.DescribeRequest(0x86, [0x86, 0x01, 0x03, 0x08, 0x19], out _)!;
        var nextText = UdsServiceParameters.DescribeRequest(0x86, [0x86, 0x01, 0x04, 0x08, 0x19], out _)!;
        Assert.Contains("eventWindowTime current cycle", currentText, StringComparison.Ordinal);
        Assert.Contains("eventWindowTime current + following cycle", nextText, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ 5. ISO-TP extended/mixed addressing & FD escape

    [Fact]
    public void IsoTpReassembler_IsolatesDistinctAddressExtensionsOnSameCanId()
    {
        var frames = new[]
        {
            Std(0x600, [0x10, 0x10, 0x0B, 0x62, 0xF1, 0x90, 0x41, 0x42], 0),
            Std(0x600, [0x11, 0x10, 0x0B, 0x62, 0xF1, 0x8C, 0x31, 0x32], 1_000_000),
            Std(0x600, [0x10, 0x21, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48], 2_000_000),
            Std(0x600, [0x11, 0x21, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38], 3_000_000)
        };

        var pdus = IsoTpReassembler.Reassemble(frames, addressingPrefixBytes: 1);
        Assert.Equal(2, pdus.Count);
        Assert.All(pdus, p => Assert.True(p.IsComplete));
        Assert.Contains(pdus, p => p.Payload[2] == 0x90 && p.Payload[3] == 0x41 && p.Payload[^1] == 0x48);
        Assert.Contains(pdus, p => p.Payload[2] == 0x8C && p.Payload[3] == 0x31 && p.Payload[^1] == 0x38);
    }

    [Fact]
    public void IsoTpConformance_RecognizesCanFdEscapeFirstFrameAndMatchesAddressExtensionAndWaitingState()
    {
        var escapeFf1 = new byte[12];
        escapeFf1[0] = 0x10; escapeFf1[1] = 0x00;
        escapeFf1[2] = 0x00; escapeFf1[3] = 0x00; escapeFf1[4] = 0x10; escapeFf1[5] = 0x00;
        escapeFf1[6] = 0x62; escapeFf1[7] = 0xF1; escapeFf1[8] = 0x90;
        var escapeFf2 = (byte[])escapeFf1.Clone();
        escapeFf2[6] = 0x62; escapeFf2[7] = 0xF1; escapeFf2[8] = 0x8C;
        var fdReport = IsoTpConformanceAnalyzer.Analyze([Fd(0x650, escapeFf1, 0), Fd(0x650, escapeFf2, 10_000_000)]);
        Assert.Contains(fdReport.Statistics, s => s.Identifier == 0x650 && s.MultiFrameMessages == 2);

        // Two open transfers sharing swapped 29-bit fixed addresses: FC should match the waiting one, not the sending one.
        var mixedFrames = new[]
        {
            Ext(0x18DA10F1, [0x10, 0x14, 0x36, 0x01, 1, 2, 3, 4], 0),
            Ext(0x18DAF110, [0x30, 0x00, 0x00, 0, 0, 0, 0, 0], 1_000_000),
            Ext(0x18DA10F1, [0x21, 5, 6, 7, 8, 9, 10, 11], 2_000_000),
            Ext(0x18DA10F1, [0x10, 0x14, 0x36, 0x02, 1, 2, 3, 4], 3_000_000)
        };
        var mixedReport = IsoTpConformanceAnalyzer.Analyze(mixedFrames);
        Assert.DoesNotContain(mixedReport.Findings, f => f.RuleId == IsoTpRules.UnexpectedFlowControl);

        // Distinct N_AE values on the same ID must not collide inside active transfers.
        var aeFrames = new[]
        {
            Std(0x7E0, [0xAA, 0x10, 0x0B, 0x22, 0xF1, 0x90, 1, 2], 0),
            Std(0x7E0, [0xBB, 0x10, 0x0B, 0x22, 0xF1, 0x8C, 3, 4], 1_000_000),
            Std(0x7E8, [0xBB, 0x30, 0x00, 0x00, 0, 0, 0, 0], 2_000_000),
            Std(0x7E0, [0xBB, 0x21, 5, 6, 7, 8, 9, 0], 3_000_000),
            Std(0x7E8, [0xAA, 0x30, 0x00, 0x00, 0, 0, 0, 0], 4_000_000),
            Std(0x7E0, [0xAA, 0x21, 5, 6, 7, 8, 9, 0], 5_000_000)
        };
        var aeReport = IsoTpConformanceAnalyzer.Analyze(aeFrames, new IsoTpConformanceOptions { AddressingPrefixBytes = 1 });
        Assert.DoesNotContain(aeReport.Findings, f => f.RuleId == IsoTpRules.TransferInterrupted);
        Assert.Contains(aeReport.Statistics, s => s.Identifier == 0x7E0 && s.CompletedMultiFrameMessages == 2);
    }

    [Fact]
    public void DiagnosticTimingAnalyzer_RespectsAddressingPrefixByKey()
    {
        var frames = new[]
        {
            Std(0x7E0, [0xA1, 0x03, 0x22, 0xF1, 0x90, 0, 0, 0], 0),
            Std(0x7E8, [0xA1, 0x10, 0x0C, 0x62, 0xF1, 0x90, 1, 2], 1_000_000),
            Std(0x7E0, [0xA1, 0x30, 0x00, 0x14, 0, 0, 0, 0], 2_000_000), // STmin 20 ms
            Std(0x7E8, [0xA1, 0x21, 3, 4, 5, 6, 7, 8], 3_000_000),
            Std(0x7E8, [0xA1, 0x22, 9, 10, 11, 12, 0, 0], 5_000_000) // only 2 ms apart (< 20 ms)
        };
        var prefix = new Dictionary<(int, uint, bool), int>
        {
            [(0, 0x7E0, false)] = 1,
            [(0, 0x7E8, false)] = 1
        };
        var pdus = IsoTpReassembler.Reassemble(frames, prefixByKey: prefix);
        var txs = UdsTransactionAnalyzer.AnalyzeMessages(pdus);
        var report = DiagnosticTimingAnalyzer.Analyze(txs, frames, prefixByKey: prefix);
        Assert.Contains(report.Findings, f => f.RuleId == "TIM-009");
    }

    // ------------------------------------------------------------------ 6. Overflow-safe timestamps & J1939 DM lifecycle

    [Fact]
    public void OverflowSafeTimestamps_DoNotWrapAcrossLongBounds()
    {
        const long early = long.MinValue + 1_000_000;
        const long late = long.MaxValue - 1_000_000;

        var secReq = Msg(0, 0x7E0, false, early, early, [0x27, 0x01], 0);
        var secResp = Msg(0, 0x7E8, false, early + 1000, early + 1000, [0x67, 0x01, 0x11, 0x22], 1);
        var keyReq = Msg(0, 0x7E0, false, late, late, [0x27, 0x02, 0x33, 0x44], 2);
        var keyResp = Msg(0, 0x7E8, false, late + 1000, late + 1000, [0x67, 0x02], 3);
        var secReport = SecurityAccessAnalyzer.Analyze([Tx(1, "ECM", secReq, [secResp]), Tx(2, "ECM", keyReq, [keyResp])]);
        Assert.True(Assert.Single(secReport.Attempts).SeedToKeyMilliseconds > 0);

        var dlReq = Msg(0, 0x7E0, false, early, early, [0x34, 0x00, 0x11, 0x00, 0x04], 0);
        var dlResp = Msg(0, 0x7E8, false, early + 1, early + 1, [0x74, 0x20, 0x01, 0x00], 1);
        var td1 = Msg(0, 0x7E0, false, early + 2, early + 2, [0x36, 0x01, 0xAA, 0xBB], 2);
        var td1Resp = Msg(0, 0x7E8, false, early + 3, early + 3, [0x76, 0x01], 3);
        var td2 = Msg(0, 0x7E0, false, late, late, [0x36, 0x02, 0xCC, 0xDD], 4);
        var td2Resp = Msg(0, 0x7E8, false, late + 1, late + 1, [0x76, 0x02], 5);
        var exitReq = Msg(0, 0x7E0, false, late + 2, late + 2, [0x37], 6);
        var exitResp = Msg(0, 0x7E8, false, late + 3, late + 3, [0x77], 7);
        var trReport = UdsTransferAnalyzer.Analyze([
            Tx(1, "ECM", dlReq, [dlResp]), Tx(2, "ECM", td1, [td1Resp]),
            Tx(3, "ECM", td2, [td2Resp]), Tx(4, "ECM", exitReq, [exitResp])
        ]);
        Assert.True(Assert.Single(trReport.Sessions).ThroughputBytesPerSecond > 0);

        var isoTpReport = IsoTpConformanceAnalyzer.Analyze([
            Std(0x7E0, [0x10, 0x0C, 0x22, 0xF1, 0x90, 1, 2, 3], early),
            Std(0x7E8, [0x01, 0x3E, 0, 0, 0, 0, 0, 0], late)
        ]);
        Assert.Contains(isoTpReport.Findings, f => f.RuleId == IsoTpRules.NBsTimeout);
    }

    [Fact]
    public void J1939DmLifecycle_IsolatesSourcesAndTracksDm4ReReportAfterClear()
    {
        var dm1Active = new byte[] { 0x00, 0xFF, 0x64, 0x00, 0x03, 0x01, 0xFF, 0xFF };
        var dm1Empty = new byte[] { 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF };
        var dm4 = new byte[] { 0x01, 0x64, 0x00, 0x03, 0x01, 0xAA, 0xBB, 0xCC };
        var dm11Req = new byte[] { 0xD3, 0xFE, 0x00 };

        var frames = new[]
        {
            Ext(0x18FECA00, dm1Active, 1_000_000),
            Ext(0x18FECA00, dm1Active, 2_000_000), // source 1 starts with same SA/channel
            Ext(0x18FECD00, dm4, 3_000_000),       // source 0 DM4 #1
            Ext(0x18FECD00, dm4, 4_000_000),       // source 0 duplicate DM4 ignored
            Ext(0x18EA00F9, dm11Req, 5_000_000),   // source 0 directed DM11 clear to SA 0x00
            Ext(0x18FECD00, dm4, 6_000_000),       // source 0 DM4 re-reported after clear
            Ext(0x18FECA00, dm1Empty, 7_000_000)   // source 0 deactivates; source 1 remains active
        };
        int[] sources = [0, 1, 0, 0, 0, 0, 0];

        var result = J1939DmLifecycle.Analyze(frames, i => sources[i]);
        Assert.Equal(2, result.Dtcs.Count);
        Assert.Equal(1, result.Dtcs.Count(d => d.ActiveAtEnd));
        Assert.Equal(2, result.Events.Count(e => e.Kind == J1939DmEventKind.FreezeFrameStored));
    }

    // ------------------------------------------------------------------ 7. DoIP pcapng precision & multi-segment timestamp

    [Fact]
    public void DoipPcapng_PreservesExactNanosecondEpochAndFirstSegmentTimestamp()
    {
        const long seg1Ns = 1_700_000_000_123_456_789L;
        const long seg2Ns = 1_700_000_000_223_456_789L;
        const long seg3Ns = 1_700_000_000_323_456_789L;
        var msg = PcapBuilder.DiagnosticMessage(0x0E80, 0x1010, 0x22, 0xF1, 0x90, 0x11, 0x22, 0x33, 0x44);
        var p1 = msg[..4];
        var p2 = msg[4..10];
        var p3 = msg[10..];

        var f1 = PcapBuilder.Tcp(p1, 100, 50000, 13400);
        var f2 = PcapBuilder.Tcp(p2, 104, 50000, 13400);
        var f3 = PcapBuilder.Tcp(p3, 110, 50000, 13400);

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
        // SHB (little endian)
        Block(0x0A0D0D0A, [0x4D, 0x3C, 0x2B, 0x1A, 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);
        // IDB: Ethernet, if_tsresol = 9 (nanoseconds)
        Block(1, [1, 0, 0, 0, 0xFF, 0xFF, 0, 0, 9, 0, 1, 0, 9, 0, 0, 0, 0, 0, 0, 0]);
        foreach (var (ns, data) in new[] { (seg1Ns, f1), (seg2Ns, f2), (seg3Ns, f3) })
        {
            using var body = new MemoryStream();
            using var bw = new BinaryWriter(body);
            bw.Write(0u);
            bw.Write((uint)((ulong)ns >> 32));
            bw.Write((uint)ns);
            bw.Write((uint)data.Length);
            bw.Write((uint)data.Length);
            bw.Write(data);
            Block(6, body.ToArray());
        }

        var result = DoipFrameReader.Read(ms.ToArray());
        var uds = Assert.Single(result.UdsMessages);
        Assert.Equal(seg1Ns, uds.TimestampNanoseconds);
        Assert.Equal(0, uds.PacketIndex);
        Assert.Equal(DoipPayloadType.DiagnosticMessage, Assert.Single(result.Messages).PayloadType);
    }

    // ------------------------------------------------------------------ 8. UDS conformance, transfer, dynamic DID, ODX

    [Fact]
    public void UdsTransactionAnalyzer_MatchesSubFunctionsAndPreventsDoipAndJ1939CrossPairing()
    {
        // Sub-function echo mismatch for 0x29, 0x2C, 0x83, 0x86 prevents bogus pairing.
        foreach (var sid in new byte[] { 0x29, 0x2C, 0x83, 0x86 })
        {
            var txs = UdsTransactionAnalyzer.AnalyzeMessages([
                Msg(0, 0x7E0, false, 0, 0, [sid, 0x01, 0x00]),
                Msg(0, 0x7E8, false, 1_000_000, 1_000_000, [(byte)(sid + 0x40), 0x02, 0x00])
            ]);
            Assert.Contains(txs, t => t.Outcome == DiagnosticOutcome.OrphanResponse);
        }

        // DoIP synthetic IDs: swapped 16-bit logical addresses pair; different ECU logical address does not.
        var doipMatched = UdsTransactionAnalyzer.AnalyzeMessages([
            Msg(0, 0x0E801010, true, 0, 0, [0x22, 0xF1, 0x90]),
            Msg(0, 0x10100E80, true, 1_000, 1_000, [0x62, 0xF1, 0x90, 0x01])
        ]);
        Assert.Single(doipMatched);
        Assert.Equal(DiagnosticOutcome.Positive, doipMatched[0].Outcome);

        var doipMismatch = UdsTransactionAnalyzer.AnalyzeMessages([
            Msg(0, 0x0E801010, true, 0, 0, [0x22, 0xF1, 0x90]),
            Msg(0, 0x10200E80, true, 1_000, 1_000, [0x62, 0xF1, 0x90, 0x01])
        ]);
        Assert.DoesNotContain(doipMismatch, t => t.Outcome == DiagnosticOutcome.Positive);

        var doipDaMatched = UdsTransactionAnalyzer.AnalyzeMessages([
            Msg(0, 0x00DA1010, true, 0, 0, [0x22, 0xF1, 0x90]),
            Msg(0, 0x101000DA, true, 1_000, 1_000, [0x62, 0xF1, 0x90, 0x01])
        ]);
        Assert.Single(doipDaMatched);
        Assert.Equal(DiagnosticOutcome.Positive, doipDaMatched[0].Outcome);

        var doipOtherMismatch = UdsTransactionAnalyzer.AnalyzeMessages([
            Msg(0, 0x20001010, true, 0, 0, [0x22, 0xF1, 0x90]),
            Msg(0, 0x10202000, true, 1_000, 1_000, [0x62, 0xF1, 0x90, 0x01])
        ]);
        Assert.DoesNotContain(doipOtherMismatch, t => t.Outcome == DiagnosticOutcome.Positive);

        // Custom J1939 UDS PDU1 PGN (0xEF00) requires swapped DA/SA.
        var j1939Matched = UdsTransactionAnalyzer.AnalyzeMessages([
            Msg(0, 0x18EF10F9, true, 0, 0, [0x22, 0xF1, 0x90]),
            Msg(0, 0x18EFF910, true, 1_000, 1_000, [0x62, 0xF1, 0x90, 0x01])
        ]);
        Assert.Single(j1939Matched);
        Assert.Equal(DiagnosticOutcome.Positive, j1939Matched[0].Outcome);

        var j1939Mismatch = UdsTransactionAnalyzer.AnalyzeMessages([
            Msg(0, 0x18EF10F9, true, 0, 0, [0x22, 0xF1, 0x90]),
            Msg(0, 0x18EFF920, true, 1_000, 1_000, [0x62, 0xF1, 0x90, 0x01])
        ]);
        Assert.DoesNotContain(j1939Mismatch, t => t.Outcome == DiagnosticOutcome.Positive);
    }

    [Fact]
    public void UdsConformanceChecker_PendingWindowDoesNotBleedAcrossChannels()
    {
        var ch0Pending = Tx(1, "ECM",
            Msg(0, 0x7E0, false, 0, 0, [0x31, 0x01, 0xFF, 0x00]),
            [
                Msg(0, 0x7E8, false, 1_000, 1_000, [0x7F, 0x31, 0x78]),
                Msg(0, 0x7E8, false, 50_000, 50_000, [0x71, 0x01, 0xFF, 0x00])
            ]);
        var ch1Other = Tx(2, "ECM",
            Msg(1, 0x7E0, false, 10_000, 10_000, [0x22, 0xF1, 0x90]),
            [Msg(1, 0x7E8, false, 12_000, 12_000, [0x62, 0xF1, 0x90, 0x41])]);

        var findings = UdsConformanceChecker.Check([ch0Pending, ch1Other]);
        Assert.DoesNotContain(findings, f => f.RuleId == "CNF-008");
    }

    [Fact]
    public void UdsTransferAnalyzer_SupportsLengthFormat5AndSkipsSizeMismatchWhenEncrypted()
    {
        var txs = new[]
        {
            Tx(1, "ECM", Msg(0, 0x7E0, false, 0, 0, [0x34, 0x01, 0x11, 0x00, 0x04]),
                [Msg(0, 0x7E8, false, 1000, 1000, [0x74, 0x50, 0x00, 0x00, 0x00, 0x01, 0x00])]),
            Tx(2, "ECM", Msg(0, 0x7E0, false, 2000, 2000, [0x36, 0x01, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF]),
                [Msg(0, 0x7E8, false, 3000, 3000, [0x76, 0x01])]),
            Tx(3, "ECM", Msg(0, 0x7E0, false, 4000, 4000, [0x37]),
                [Msg(0, 0x7E8, false, 5000, 5000, [0x77])])
        };

        var report = UdsTransferAnalyzer.Analyze(txs);
        var session = Assert.Single(report.Sessions);
        Assert.Equal(256, session.MaxNumberOfBlockLength);
        Assert.Equal(UdsTransferOutcome.Completed, session.Outcome);
        Assert.DoesNotContain(report.Findings, f => f.RuleId == "TRF-007");
    }

    [Fact]
    public void DynamicDidTracker_MasksSuppressBitOnSubFunctionMatch()
    {
        var messages = new[]
        {
            Msg(0, 0x7E0, false, 0, 0, [0x2C, 0x81, 0xF3, 0x00, 0xF1, 0x90, 0x01, 0x02], 0),
            Msg(0, 0x7E8, false, 1_000_000, 1_000_000, [0x6C, 0x01, 0xF3, 0x00], 1)
        };
        var result = DynamicDidTracker.Analyze(messages);
        var ev = Assert.Single(result.Events);
        Assert.Equal(DynamicDidEventKind.DefinedByIdentifier, ev.Kind);
        Assert.Equal(0xF300, ev.Did);
    }

    [Fact]
    public void OdxStructuredDecoder_DecodesValidUtf8AndRespectsLittleEndian()
    {
        Directory.CreateDirectory(_tempDir);
        const string xsi = "xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"";
        var xml = $"<?xml version=\"1.0\" encoding=\"utf-8\"?><ODX MODEL-VERSION=\"2.2.0\" {xsi}>" +
            "<REQUEST ID=\"REQ\"><PARAM SEMANTIC=\"SERVICE-ID\"><CODED-VALUE>34</CODED-VALUE><DIAG-CODED-TYPE><BIT-LENGTH>8</BIT-LENGTH></DIAG-CODED-TYPE></PARAM>" +
            "<PARAM SEMANTIC=\"ID\"><CODED-VALUE>61697</CODED-VALUE><DIAG-CODED-TYPE><BIT-LENGTH>16</BIT-LENGTH></DIAG-CODED-TYPE></PARAM></REQUEST>" +
            "<POS-RESPONSE ID=\"RESP\"><PARAMS>" +
            "<PARAM xsi:type=\"CODED-CONST\" SEMANTIC=\"SERVICE-ID\"><SHORT-NAME>SID</SHORT-NAME><BYTE-POSITION>0</BYTE-POSITION><CODED-VALUE>98</CODED-VALUE><DIAG-CODED-TYPE BASE-DATA-TYPE=\"A_UINT32\" xsi:type=\"STANDARD-LENGTH-TYPE\"><BIT-LENGTH>8</BIT-LENGTH></DIAG-CODED-TYPE></PARAM>" +
            "<PARAM xsi:type=\"CODED-CONST\" SEMANTIC=\"ID\"><SHORT-NAME>DID</SHORT-NAME><BYTE-POSITION>1</BYTE-POSITION><CODED-VALUE>61697</CODED-VALUE><DIAG-CODED-TYPE BASE-DATA-TYPE=\"A_UINT32\" xsi:type=\"STANDARD-LENGTH-TYPE\"><BIT-LENGTH>16</BIT-LENGTH></DIAG-CODED-TYPE></PARAM>" +
            "<PARAM xsi:type=\"VALUE\" SEMANTIC=\"DATA\"><SHORT-NAME>Label</SHORT-NAME><BYTE-POSITION>3</BYTE-POSITION><DOP-REF ID-REF=\"UTF8_LE\"/></PARAM>" +
            "</PARAMS></POS-RESPONSE>" +
            "<DATA-OBJECT-PROP ID=\"UTF8_LE\"><SHORT-NAME>UTF8_LE</SHORT-NAME><COMPU-METHOD><CATEGORY>IDENTICAL</CATEGORY></COMPU-METHOD>" +
            "<DIAG-CODED-TYPE BASE-DATA-TYPE=\"A_UTF8STRING\" xsi:type=\"LEADING-LENGTH-INFO-TYPE\"><BIT-LENGTH>16</BIT-LENGTH><IS-HIGHLOW-BYTE-ORDER>false</IS-HIGHLOW-BYTE-ORDER></DIAG-CODED-TYPE></DATA-OBJECT-PROP>" +
            "<DIAG-SERVICE><SHORT-NAME>Read_Label</SHORT-NAME><REQUEST-REF ID-REF=\"REQ\"/><POS-RESPONSE-REF ID-REF=\"RESP\"/></DIAG-SERVICE></ODX>";
        var path = Path.Combine(_tempDir, "utf8-le.odx");
        File.WriteAllText(path, xml);
        var layout = DidCatalog.Load(path).Parameters.Single(p => p.Did == 0xF101).DynamicLayout!;

        var utf8 = Encoding.UTF8.GetBytes("café"); // 5 bytes in UTF-8
        var data = new byte[2 + utf8.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(data, (ushort)utf8.Length);
        utf8.CopyTo(data, 2);

        var decoded = OdxStructuredDecoder.Decode(layout, data);
        Assert.Equal("café", Assert.Single(decoded.Values).Physical);
    }
}
