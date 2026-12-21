using RbgCanInsight.Analysis;
using RbgCanInsight.Domain;
using Xunit;

namespace RbgCanInsight.Tests.R2.A2;

public sealed class J1939BreadthTests
{
    private static uint Id(byte pf, byte ps, byte sa) => (6u << 26) | ((uint)pf << 16) | ((uint)ps << 8) | sa;

    private sealed class Bus
    {
        private long _ts;
        public List<CanFrame> Frames { get; } = [];
        public long Now => _ts;
        public void Advance(long ms) => _ts += ms * 1_000_000;
        public void Send(uint id, params byte[] data)
        {
            var d = new byte[8];
            Array.Fill(d, (byte)0xFF);
            data.CopyTo(d, 0);
            Frames.Add(new CanFrame(0, id, d, _ts += 1_000_000, CanFrameFlags.Extended));
        }
    }

    // ----------------------------------------------------------------------------- ETP

    private static byte[] Payload(int n) => Enumerable.Range(0, n).Select(i => (byte)(i * 7 + 3)).ToArray();

    private static void SendEtp(Bus bus, byte sa, byte da, uint pgn, byte[] payload, bool skipLastPacket = false,
        bool sendCts = true)
    {
        var size = payload.Length;
        var packets = (size + 6) / 7;
        bus.Send(Id(0xC8, da, sa), 20, (byte)size, (byte)(size >> 8), (byte)(size >> 16), (byte)(size >> 24),
            (byte)pgn, (byte)(pgn >> 8), (byte)(pgn >> 16));
        var sent = 0;
        while (sent < packets)
        {
            var count = Math.Min(255, packets - sent);
            if (sendCts)
                bus.Send(Id(0xC8, sa, da), 21, (byte)count, (byte)(sent + 1), (byte)((sent + 1) >> 8),
                    (byte)((sent + 1) >> 16), (byte)pgn, (byte)(pgn >> 8), (byte)(pgn >> 16));
            bus.Send(Id(0xC8, da, sa), 22, (byte)count, (byte)sent, (byte)(sent >> 8), (byte)(sent >> 16),
                (byte)pgn, (byte)(pgn >> 8), (byte)(pgn >> 16));
            for (var s = 1; s <= count; s++)
            {
                var abs = sent + s;
                if (skipLastPacket && abs == packets) continue;
                var d = new byte[8];
                Array.Fill(d, (byte)0xFF);
                d[0] = (byte)s;
                for (var b = 0; b < 7; b++)
                {
                    var idx = (abs - 1) * 7 + b;
                    if (idx < size) d[1 + b] = payload[idx];
                }
                bus.Send(Id(0xC7, da, sa), d);
            }
            sent += count;
        }
    }

    [Fact]
    public void Etp3000ByteMessageReassembles()
    {
        var bus = new Bus();
        var payload = Payload(3000);
        SendEtp(bus, 0x80, 0x90, 0x00FECA, payload);
        bus.Send(Id(0xC8, 0x80, 0x90), 23, 0xB8, 0x0B, 0, 0, 0xCA, 0xFE, 0x00);
        var msg = Assert.Single(J1939TransportAnalyzer.Reassemble(bus.Frames));
        Assert.Equal(J1939TransportKind.Etp, msg.Kind);
        Assert.Equal(J1939TransportStatus.Complete, msg.Status);
        Assert.Equal(3000, msg.DeclaredSize);
        Assert.Equal(429, msg.DeclaredPacketCount);
        Assert.Equal(payload, msg.Payload);
        Assert.Equal(0x80, msg.SourceAddress);
        Assert.Equal(0x90, msg.DestinationAddress);
        Assert.Equal(0xFECAu, msg.Pgn);
        Assert.Empty(msg.MissingSequenceNumbers);
    }

    [Fact]
    public void EtpMissingPacketTimesOutAndListsMissing()
    {
        var bus = new Bus();
        SendEtp(bus, 0x80, 0x90, 0x00FECA, Payload(2000), skipLastPacket: true);
        bus.Advance(5000);
        bus.Send(Id(0xF0, 0x04, 0x20), 1, 2, 3); // unrelated later frame moves the clock
        var msg = Assert.Single(J1939TransportAnalyzer.Reassemble(bus.Frames));
        Assert.Equal(J1939TransportStatus.TimedOut, msg.Status);
        Assert.Null(msg.Payload);
        Assert.Equal(new[] { 286 }, msg.MissingSequenceNumbers);
    }

    [Fact]
    public void EtpAbortIsReported()
    {
        var bus = new Bus();
        bus.Send(Id(0xC8, 0x90, 0x80), 20, 0xD0, 0x07, 0, 0, 0xCA, 0xFE, 0x00); // 2000 bytes
        bus.Send(Id(0xC8, 0x80, 0x90), 255, 0x03, 0xFF, 0xFF, 0xFF, 0xCA, 0xFE, 0x00);
        var msg = Assert.Single(J1939TransportAnalyzer.Reassemble(bus.Frames));
        Assert.Equal(J1939TransportStatus.Aborted, msg.Status);
        Assert.Equal((byte)3, msg.AbortReason);
        Assert.Equal(J1939TransportKind.Etp, msg.Kind);
    }

    [Fact]
    public void EtpMissingCtsStillCollectsDataButOutOfRangeSizeIsNoted()
    {
        var bus = new Bus();
        var payload = Payload(1800);
        SendEtp(bus, 0x80, 0x90, 0x00FECA, payload, sendCts: false);
        var msg = Assert.Single(J1939TransportAnalyzer.Reassemble(bus.Frames));
        Assert.Equal(J1939TransportStatus.Complete, msg.Status);
        var small = new Bus();
        SendEtp(small, 0x80, 0x90, 0x00FECA, Payload(100));
        var m2 = Assert.Single(J1939TransportAnalyzer.Reassemble(small.Frames));
        Assert.Contains(m2.Notes, n => n.Contains("outside the 1786"));
    }

    [Fact]
    public void EtpAndTpDoNotInterfere()
    {
        var bus = new Bus();
        // BAM broadcast to global from another source while an ETP session is open
        bus.Send(Id(0xC8, 0x90, 0x80), 20, 0xD0, 0x07, 0, 0, 0xCA, 0xFE, 0x00);
        bus.Send(Id(0xEC, 0xFF, 0x25), 32, 10, 0, 2, 0xFF, 0xCA, 0xFE, 0x00);
        bus.Send(Id(0xEB, 0xFF, 0x25), 1, 1, 2, 3, 4, 5, 6, 7);
        bus.Send(Id(0xEB, 0xFF, 0x25), 2, 8, 9, 10, 0xFF, 0xFF, 0xFF, 0xFF);
        var messages = J1939TransportAnalyzer.Reassemble(bus.Frames);
        var bam = Assert.Single(messages, m => m.Kind == J1939TransportKind.Bam);
        Assert.Equal(0xFF, bam.DestinationAddress);
        Assert.Equal(Enumerable.Range(1, 10).Select(i => (byte)i), bam.Payload);
        Assert.Single(messages, m => m.Kind == J1939TransportKind.Etp && m.Status != J1939TransportStatus.Complete);
    }

    // ----------------------------------------------------------------------------- DM decoders

    private static byte[] DtcBytes(int spn, int fmi, int oc, bool cm = false) =>
        [(byte)spn, (byte)(spn >> 8), (byte)(((spn >> 16) << 5) | fmi), (byte)((cm ? 0x80 : 0) | oc)];

    [Theory]
    [InlineData(0xFED4u)] // DM12
    [InlineData(0xFECFu)] // DM6
    [InlineData(0xFDB5u)] // DM23
    [InlineData(0xFD82u)] // DM27
    public void Dm1LayoutListsDecode(uint pgn)
    {
        byte[] payload = [0x44, 0xFF, .. DtcBytes(110, 0, 3), .. DtcBytes(3216, 4, 1)];
        Assert.True(J1939DiagnosticDecoder.TryDecode(pgn, payload, out var m));
        Assert.Equal(pgn, m!.Pgn);
        Assert.Equal(J1939LampState.On, m.Lamps.AmberWarning);
        Assert.Equal(2, m.Dtcs.Count);
        Assert.Equal((110, 0, 3), (m.Dtcs[0].Spn, m.Dtcs[0].Fmi, m.Dtcs[0].OccurrenceCount));
        Assert.Equal((3216, 4), (m.Dtcs[1].Spn, m.Dtcs[1].Fmi));
        Assert.True(J1939DiagnosticDecoder.IsDtcListPgn(pgn));
        // not a DM1-layout PGN
        Assert.False(J1939DiagnosticDecoder.TryDecode(0xFECDu, payload, out _));
    }

    [Fact]
    public void Dm4FreezeFrame()
    {
        byte[] payload = [0x0A, .. DtcBytes(190, 2, 5), 0x10, 0x20, 0x30, 0x40, 0x50, 0x60];
        Assert.True(J1939DmDecoders.TryDecodeDm4(payload, out var ff));
        Assert.Equal(190, ff!.Dtc.Spn);
        Assert.Equal(2, ff.Dtc.Fmi);
        Assert.Equal(5, ff.Dtc.OccurrenceCount);
        Assert.Equal(6, ff.Data.Length);
        Assert.False(J1939DmDecoders.TryDecodeDm4([0x01, 0x02], out _));
    }

    [Fact]
    public void Dm19CalibrationInformation()
    {
        var id1 = "CAL-ID-0001"u8.ToArray().Concat(new byte[5]).ToArray();
        var id2 = "CAL-ID-0002ABCDE"u8.ToArray();
        byte[] payload = [0x78, 0x56, 0x34, 0x12, .. id1, 0xEF, 0xBE, 0xAD, 0xDE, .. id2, 0xFF, 0xFF];
        Assert.True(J1939DmDecoders.TryDecodeDm19(payload, out var list));
        Assert.Equal(2, list.Count);
        Assert.Equal("CAL-ID-0001", list[0].CalibrationId);
        Assert.Equal(0x12345678u, list[0].CvnLittleEndian);
        Assert.Equal("78563412", list[0].CvnHex);
        Assert.Equal("CAL-ID-0002ABCDE", list[1].CalibrationId);
        Assert.Equal(0xDEADBEEFu, list[1].CvnLittleEndian);
        Assert.False(J1939DmDecoders.TryDecodeDm19(new byte[10], out _));
        Assert.False(J1939DmDecoders.TryDecodeDm19([.. payload.Take(40), 0x01], out _));
    }

    [Fact]
    public void Dm20MonitorRatios()
    {
        byte[] payload = [0x10, 0x00, 0xFF, 0xFF,
            0x2D, 0x0C, 0x00, 0x05, 0x00, 0x0A, 0x00, // SPN 3117 num 5 den 10
            0x2E, 0x0C, 0x00, 0x00, 0x00, 0x00, 0x00];
        Assert.True(J1939DmDecoders.TryDecodeDm20(payload, out var dm20));
        Assert.Equal(16, dm20!.IgnitionCycles);
        Assert.Null(dm20.ObdMonitoringConditions);
        Assert.Equal(2, dm20.Ratios.Count);
        Assert.Equal(3117, dm20.Ratios[0].Spn);
        Assert.Equal(0.5, dm20.Ratios[0].Ratio);
        Assert.Null(dm20.Ratios[1].Ratio);
        Assert.False(J1939DmDecoders.TryDecodeDm20([1, 2], out _));
        Assert.False(J1939DmDecoders.TryDecodeDm20([.. payload, 0x01], out _));
    }

    [Fact]
    public void Dm21Readiness2()
    {
        Assert.True(J1939DmDecoders.TryDecodeDm21([0x0A, 0x00, 0xE8, 0x03, 0xFF, 0xFF, 0x3C, 0x00], out var dm21));
        Assert.Equal(10, dm21!.DistanceWithMilOnKm);
        Assert.Equal(1000, dm21.DistanceSinceClearKm);
        Assert.Null(dm21.MinutesWithMilOn);
        Assert.Equal(60, dm21.MinutesSinceClear);
        Assert.False(J1939DmDecoders.TryDecodeDm21(new byte[7], out _));
    }

    [Fact]
    public void Dm22IndividualClear()
    {
        Assert.True(J1939DmDecoders.TryDecodeDm22([0x02, 0xFF, 0xFF, 0xFF, 0xFF, 0x6E, 0x00, 0x03], out var req));
        Assert.True(req!.TargetsActive);
        Assert.Contains("request", req.ControlName);
        Assert.Equal(110, req.Dtc!.Spn);
        Assert.Equal(3, req.Dtc.Fmi);
        Assert.True(J1939DmDecoders.TryDecodeDm22([0x13, 0x02, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], out var nack));
        Assert.Equal("DTC unknown / not supported", nack!.NackName);
        Assert.Null(nack.Dtc);
        Assert.False(nack.TargetsActive);
        Assert.True(J1939DmDecoders.TryDecodeDm22([0x12, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], out var ack));
        Assert.Contains("positive", ack!.ControlName);
        Assert.Contains("negative", nack.ControlName);
        // J1939-73: 0x03 is not a defined control value (negative acknowledgment is 0x13 / 0x14).
        Assert.True(J1939DmDecoders.TryDecodeDm22([0x03, 0x02, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], out var undefined));
        Assert.Contains("unknown control", undefined!.ControlName);
        Assert.Equal("", undefined.NackName);
        Assert.False(J1939DmDecoders.TryDecodeDm22([1, 2, 3], out _));
    }

    // ----------------------------------------------------------------------------- SPN layouts

    public static IEnumerable<object[]> SpnCases() =>
    [
        [61441u, new byte[] { 0x00, 0xFA, 0, 0, 0, 0, 0, 0 }, 521, 100.0],
        [61442u, new byte[] { 0, 0x00, 0x20, 0, 0, 0, 0, 0 }, 191, 1024.0],
        [61442u, new byte[] { 0, 0, 0, 0xFA, 0, 0, 0, 0 }, 522, 100.0],
        [61442u, new byte[] { 0, 0, 0, 0, 0x40, 0x1F, 0, 0 }, 161, 1000.0],
        [61443u, new byte[] { 0, 0xFA, 0, 0, 0, 0, 0, 0 }, 91, 100.0],
        [61443u, new byte[] { 0, 0, 0x50, 0, 0, 0, 0, 0 }, 92, 80.0],
        [61445u, new byte[] { 0xFA, 0, 0, 0x7D, 0, 0, 0, 0 }, 524, 125.0],
        [61445u, new byte[] { 0xFA, 0xE8, 0x03, 0xFA, 0, 0, 0, 0 }, 526, 1.0],
        [61445u, new byte[] { 0xFA, 0, 0, 0x7E, 0, 0, 0, 0 }, 523, 1.0],
        [61454u, new byte[] { 0xC8, 0x00, 0, 0, 0, 0, 0, 0 }, 3216, -190.0],
        [61455u, new byte[] { 0x20, 0x4E, 0, 0, 0, 0, 0, 0 }, 3226, 800.0],
        [65247u, new byte[] { 0x7D, 0x10, 0x27, 0, 0, 0, 0, 0 }, 514, 0.0],
        [65247u, new byte[] { 0x7D, 0x10, 0x27, 0, 0, 0, 0, 0 }, 515, 1250.0],
        [65248u, new byte[] { 0x10, 0x27, 0, 0, 0x40, 0x42, 0x0F, 0 }, 244, 1250.0],
        [65248u, new byte[] { 0x10, 0x27, 0, 0, 0x40, 0x42, 0x0F, 0 }, 245, 125000.0],
        [65253u, new byte[] { 0xE8, 0x03, 0, 0, 0x0A, 0, 0, 0 }, 247, 50.0],
        [65253u, new byte[] { 0xE8, 0x03, 0, 0, 0x0A, 0, 0, 0 }, 249, 10000.0],
        [65257u, new byte[] { 0x64, 0, 0, 0, 0xC8, 0, 0, 0 }, 182, 50.0],
        [65257u, new byte[] { 0x64, 0, 0, 0, 0xC8, 0, 0, 0 }, 250, 100.0],
        [65269u, new byte[] { 0xC8, 0, 0, 0, 0, 0, 0, 0 }, 108, 100.0],
        [65269u, new byte[] { 0, 0, 0, 0x20, 0x22, 0x78, 0, 0 }, 171, 0.0],
        [65269u, new byte[] { 0, 0, 0, 0, 0, 0x78, 0, 0 }, 172, 80.0],
        [65270u, new byte[] { 0, 0x32, 0, 0, 0, 0, 0, 0 }, 102, 100.0],
        [65270u, new byte[] { 0, 0, 0x8C, 0, 0, 0, 0, 0 }, 105, 100.0],
        [65270u, new byte[] { 0, 0, 0, 0, 0, 0x20, 0x36, 0 }, 173, 160.0],
        [65271u, new byte[] { 0x96, 0, 0, 0, 0, 0, 0, 0 }, 114, 25.0],
        [65271u, new byte[] { 0, 0, 0xE0, 0x01, 0, 0, 0, 0 }, 167, 24.0],
        [65271u, new byte[] { 0, 0, 0, 0, 0, 0, 0xE0, 0x01 }, 158, 24.0],
        [65272u, new byte[] { 0x10, 0, 0, 0, 0, 0, 0, 0 }, 123, 256.0],
        [65272u, new byte[] { 0, 0, 0, 0, 0x20, 0x22, 0, 0 }, 177, 0.0],
        [65276u, new byte[] { 0xFA, 0, 0, 0, 0, 0, 0, 0 }, 80, 100.0],
        [65276u, new byte[] { 0, 0xFA, 0, 0, 0, 0, 0, 0 }, 96, 100.0],
        [65276u, new byte[] { 0, 0, 0, 0, 0, 0, 0xFA, 0 }, 38, 100.0],
        [0u, new byte[] { 0, 0x40, 0x1F, 0xFA, 0, 0, 0, 0 }, 898, 1000.0],
        [0u, new byte[] { 0, 0x40, 0x1F, 0xFA, 0, 0, 0, 0 }, 518, 125.0],
    ];

    [Theory]
    [MemberData(nameof(SpnCases))]
    public void AdditionalSpnGoldenValues(uint pgn, byte[] payload, int spn, double expected)
    {
        var values = J1939SignalDecoder.Decode(pgn, payload);
        var v = Assert.Single(values, x => x.Spn == spn);
        Assert.Equal(J1939ValueState.Valid, v.State);
        Assert.Equal(expected, v.Value!.Value, 3);
    }

    [Theory]
    [InlineData(0xFB, J1939ValueState.Reserved)]
    [InlineData(0xFD, J1939ValueState.Reserved)]
    [InlineData(0xFE, J1939ValueState.Error)]
    [InlineData(0xFF, J1939ValueState.NotAvailable)]
    [InlineData(0xFA, J1939ValueState.Valid)]
    public void ScalingBoundaryStatesByte(int raw, J1939ValueState state)
    {
        var v = Assert.Single(J1939SignalDecoder.Decode(65276, [(byte)raw, 0, 0, 0, 0, 0, 0, 0]), x => x.Spn == 80);
        Assert.Equal(state, v.State);
        if (state != J1939ValueState.Valid) Assert.Null(v.Value);
    }

    [Fact]
    public void ThirtyTwoBitStatesAndTruncatedPayload()
    {
        var na = Assert.Single(J1939SignalDecoder.Decode(65248, [0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0]), x => x.Spn == 244);
        Assert.Equal(J1939ValueState.NotAvailable, na.State);
        var err = Assert.Single(J1939SignalDecoder.Decode(65248, [0x00, 0x00, 0x00, 0xFE, 0, 0, 0, 0]), x => x.Spn == 244);
        Assert.Equal(J1939ValueState.Error, err.State);
        // payload too short for the second 32-bit value: it is omitted, the first stays
        var shortValues = J1939SignalDecoder.Decode(65248, [1, 0, 0, 0, 1, 0]);
        Assert.Single(shortValues);
        Assert.Equal(0.125, shortValues[0].Value);
    }

    [Fact]
    public void CatalogNamesNewPgns()
    {
        Assert.Equal("ETP.CM", J1939Catalog.TryDescribe(0xC8AA)!.Acronym);
        Assert.Equal("ETP.DT", J1939Catalog.TryDescribe(0xC7AA)!.Acronym);
        Assert.Equal("EBC1", J1939Catalog.TryDescribe(61441)!.Acronym);
    }

    // ----------------------------------------------------------------------------- DM23 lifecycle and UDS adapter

    [Fact]
    public void Dm23IsTrackedAsStoredEmissionDtc()
    {
        var bus = new Bus();
        bus.Send(Id(0xFD, 0xB5, 0x00), [0x00, 0xFF, .. DtcBytes(110, 0, 1)]);
        bus.Advance(1000);
        bus.Send(Id(0xFD, 0xB5, 0x00), [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);
        var r = J1939DmLifecycle.Analyze(bus.Frames);
        var reported = Assert.Single(r.Events, e => e.Kind == J1939DmEventKind.StoredReported);
        Assert.Equal("DM23", reported.DmLabel);
        Assert.Contains("DM23 lists", reported.Description);
        Assert.Single(r.Events, e => e.Kind == J1939DmEventKind.StoredDisappeared && e.DmLabel == "DM23");
    }

    [Fact]
    public void UdsAdapterConvertsOnlyNamedPgnsAndKeepsPayload()
    {
        var bus = new Bus();
        byte[] uds = [0x62, 0xF1, 0x90, 1, 2, 3, 4, 5, 6, 7, 8, 9];
        // BAM carrying 12 bytes of a (caller-named) PGN 0xEF00 and another message of PGN 0xFECA
        bus.Send(Id(0xEC, 0xFF, 0x20), 32, 12, 0, 2, 0xFF, 0x00, 0xEF, 0x00);
        bus.Send(Id(0xEB, 0xFF, 0x20), [1, .. uds.Take(7)]);
        bus.Send(Id(0xEB, 0xFF, 0x20), [2, .. uds.Skip(7)]);
        bus.Send(Id(0xEC, 0xFF, 0x21), 32, 9, 0, 2, 0xFF, 0xCA, 0xFE, 0x00);
        bus.Send(Id(0xEB, 0xFF, 0x21), 1, 1, 2, 3, 4, 5, 6, 7);
        bus.Send(Id(0xEB, 0xFF, 0x21), 2, 8, 9, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF);
        var transport = J1939TransportAnalyzer.Reassemble(bus.Frames);
        Assert.Equal(2, transport.Count);
        var converted = J1939UdsAdapter.ToIsoTpMessages(transport, [0xEF00u]);
        var m = Assert.Single(converted);
        Assert.Equal(uds, m.Payload);
        Assert.True(m.IsComplete);
        Assert.Equal(0x20, (int)(m.Identifier & 0xFF));
        Assert.Empty(J1939UdsAdapter.ToIsoTpMessages(transport, []));
    }
}
