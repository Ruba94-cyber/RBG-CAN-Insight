using RbgCanInsight.Analysis;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.Tests.Synthetic;

public sealed class SyntheticBuilderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "synth-" + Guid.NewGuid().ToString("N"));

    public SyntheticBuilderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    // ------------------------------------------------------------------ TraceBuilder basics

    [Fact]
    public void Frames_AreTimeOrderedWithSequenceNumbers()
    {
        var frames = new TraceBuilder().At(5).Frame(0x100, [1]).At(1).Frame(0x200, [2]).ToFrames();
        Assert.Equal([0x200u, 0x100u], frames.Select(f => f.Identifier));
        Assert.Equal([1L, 2L], frames.Select(f => f.Sequence));
    }

    [Fact]
    public void SameInputs_GiveIdenticalOutput()
    {
        static string Make() => new TraceBuilder().At(1).UdsExchange(0x7E0, 0x7E8, [0x22, 0xF1, 0x90],
            [0x62, 0xF1, 0x90, .. new byte[20]]).BusOffBurst().ToAsc();
        Assert.Equal(Make(), Make());
    }

    [Fact]
    public void Silence_And_Advance_MoveTheCursor()
    {
        var b = new TraceBuilder().At(10).Silence(5).Advance(2.5);
        Assert.Equal(17_500_000L, b.Cursor);
    }

    [Fact]
    public void Periodic_EmitsEvenlySpacedFrames()
    {
        var frames = new TraceBuilder().Periodic(0x123, [1, 2], 5, 10).ToFrames();
        Assert.Equal(5, frames.Count);
        Assert.All(frames.Zip(frames.Skip(1)), p => Assert.Equal(10_000_000L, p.Second.TimestampNanoseconds - p.First.TimestampNanoseconds));
    }

    [Fact]
    public void SignalRamp_IsLinearAndSaturating()
    {
        var frames = new TraceBuilder().SignalRamp(0x300, 2, 0, 100, 5, 10).ToFrames();
        Assert.Equal([0, 25, 50, 75, 100], frames.Select(f => (int)f.GetByte(2)));
        var sat = new TraceBuilder().SignalRamp(0x300, 0, 250, 400, 3, 1).ToFrames();
        Assert.Equal(255, sat[^1].GetByte(0));
    }

    [Fact]
    public void SignalRamp_ValidatesArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TraceBuilder().SignalRamp(1, 8, 0, 1, 2, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TraceBuilder().SignalRamp(1, 0, 0, 1, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TraceBuilder().OnChannel(-1));
    }

    [Fact]
    public void Channel_IsApplied()
    {
        var f = new TraceBuilder().OnChannel(2).Frame(0x10, [1]).ErrorFrame().ToFrames();
        Assert.All(f, x => Assert.Equal(2, x.Channel));
    }

    // ------------------------------------------------------------------ errors

    [Fact]
    public void ErrorBurst_EmitsErrorFramesOnly()
    {
        var f = new TraceBuilder().ErrorBurst(4, 1).ToFrames();
        Assert.Equal(4, f.Count);
        Assert.All(f, x => Assert.True(x.IsError));
    }

    [Fact]
    public void BusOffBurst_EndsWithSilence()
    {
        var b = new TraceBuilder().At(0).BusOffBurst(8, 0.5, 200);
        var frames = b.ToFrames();
        Assert.Equal(8, frames.Count);
        Assert.True(b.Cursor - frames[^1].TimestampNanoseconds >= 200 * TraceBuilder.Millisecond);
    }

    // ------------------------------------------------------------------ NM / J1939

    [Fact]
    public void NmFrame_UsesBasePlusNodeAndLayout()
    {
        var f = new TraceBuilder().NmFrame(0x400, 0x12, 0x10, 0xAA, 0xBB).ToFrames().Single();
        Assert.Equal(0x412u, f.Identifier);
        Assert.Equal([0x12, 0x10, 0xAA, 0xBB, 0, 0, 0, 0], f.GetPayload());
    }

    [Fact]
    public void J1939Id_EncodesPdu1AndPdu2()
    {
        Assert.Equal(0x18FECA05u, TraceBuilder.J1939Id(0xFECA, 5));
        Assert.Equal(0x18EA0305u, TraceBuilder.J1939Id(0xEA00, 5, 3));
    }

    [Fact]
    public void Dm1_DecodesViaRealDecoder()
    {
        var frame = new TraceBuilder().Dm1(0x00, 110, 3).ToFrames().Single();
        Assert.True(frame.IsExtended);
        Assert.Equal([0x40, 0xFF, 0x6E, 0x00, 0x03, 0x01, 0xFF, 0xFF], frame.GetPayload());
    }

    [Fact]
    public void Dm1Bam_ProducesAnnouncementAndDataPackets()
    {
        var frames = new TraceBuilder().Dm1Bam(0x00, [(110, 3, 1), (100, 4, 2), (91, 1, 3)]).ToFrames();
        Assert.Equal(0x1CECFF00u, frames[0].Identifier);
        Assert.Equal(0x20, frames[0].GetByte(0));
        var total = frames[0].GetByte(1) | (frames[0].GetByte(2) << 8);
        var packets = frames[0].GetByte(3);
        Assert.Equal(packets, frames.Count - 1);
        Assert.True(total > 8);
        Assert.All(frames.Skip(1), f => Assert.Equal(0x1CEBFF00u, f.Identifier));
        Assert.Equal(Enumerable.Range(1, packets), frames.Skip(1).Select(f => (int)f.GetByte(0)));
    }

    // ------------------------------------------------------------------ ISO-TP / UDS

    [Fact]
    public void IsoTp_SingleFrame_IsPaddedAndLengthPrefixed()
    {
        var f = new TraceBuilder().IsoTp(0x7E0, 0x7E8, [0x10, 0x03]).ToFrames().Single();
        Assert.Equal([0x02, 0x10, 0x03, 0x55, 0x55, 0x55, 0x55, 0x55], f.GetPayload());
    }

    [Fact]
    public void IsoTp_PaddingCanBeDisabled()
    {
        var f = new TraceBuilder().Padding(0xAA, false).IsoTp(0x7E0, 0x7E8, [0x10, 0x03]).ToFrames().Single();
        Assert.Equal([0x02, 0x10, 0x03], f.GetPayload());
    }

    [Fact]
    public void IsoTp_MultiFrame_HasFirstFrameFlowControlAndConsecutiveFrames()
    {
        var payload = Enumerable.Range(0, 20).Select(i => (byte)i).ToArray();
        var frames = new TraceBuilder().IsoTp(0x7E8, 0x7E0, payload).ToFrames();
        Assert.Equal(0x10, frames[0].GetByte(0));
        Assert.Equal(20, frames[0].GetByte(1));
        Assert.Equal(0x7E0u, frames[1].Identifier);
        Assert.Equal(0x30, frames[1].GetByte(0));
        Assert.Equal([0x21, 0x22], frames.Skip(2).Select(f => (int)f.GetByte(0)).Take(2));
        Assert.Equal(4, frames.Count); // FF (6 bytes) + FC + 2 CF (7+7)
    }

    [Fact]
    public void IsoTp_SequenceNumberWraps()
    {
        var frames = new TraceBuilder().IsoTp(0x7E8, 0x7E0, new byte[130]).ToFrames();
        var cfs = frames.Where(f => f.Identifier == 0x7E8 && (f.GetByte(0) & 0xF0) == 0x20).ToList();
        Assert.Equal(0x20, cfs[15].GetByte(0));
    }

    [Fact]
    public void IsoTp_BlockSize_InsertsExtraFlowControls()
    {
        var frames = new TraceBuilder().IsoTp(0x7E8, 0x7E0, new byte[60], blockSize: 3).ToFrames();
        Assert.True(frames.Count(f => f.Identifier == 0x7E0) > 1);
    }

    [Fact]
    public void IsoTp_StMin_SpacesConsecutiveFrames()
    {
        var frames = new TraceBuilder().IsoTp(0x7E8, 0x7E0, new byte[30], stMinMilliseconds: 5).ToFrames();
        var cfs = frames.Where(f => f.Identifier == 0x7E8 && (f.GetByte(0) & 0xF0) == 0x20).ToList();
        Assert.Equal(5_000_000L, cfs[1].TimestampNanoseconds - cfs[0].TimestampNanoseconds);
    }

    [Fact]
    public void IsoTp_ExtendedAddressing_PrefixesEveryFrame()
    {
        var frames = new TraceBuilder().IsoTp(0x7E0, 0x7E8, new byte[12], extendedAddress: 0xF1).ToFrames();
        Assert.All(frames, f => Assert.Equal(0xF1, f.GetByte(0)));
    }

    [Fact]
    public void IsoTp_TooLong_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new TraceBuilder().IsoTp(1, 2, new byte[4096]));

    [Fact]
    public void UdsExchange_IsPairedByRealAnalyzer()
    {
        var frames = new TraceBuilder().At(1)
            .UdsExchange(0x7E0, 0x7E8, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, .. "SYNTHVIN0000000001"u8.ToArray()])
            .ToFrames();
        var transactions = UdsTransactionAnalyzer.Analyze(frames);
        var t = Assert.Single(transactions);
        Assert.NotNull(t.Request);
        Assert.Single(t.Responses);
        Assert.Equal(0x62, t.Responses[0].Payload[0]);
    }

    [Fact]
    public void UdsNegative_WithPending_ProducesFinalNrc()
    {
        var frames = new TraceBuilder().At(1)
            .UdsNegative(0x7E0, 0x7E8, [0x31, 0x01, 0xFF, 0x00], 0x22, pendingCount: 2, pendingSpacingMilliseconds: 100)
            .ToFrames();
        var t = Assert.Single(UdsTransactionAnalyzer.Analyze(frames));
        Assert.Equal(3, t.Responses.Count);
        Assert.Equal(0x22, t.Responses[^1].Payload[2]);
    }

    [Fact]
    public void UdsExchange_WithoutResponse_HasOnlyRequestFrames()
    {
        var frames = new TraceBuilder().UdsExchange(0x7E0, 0x7E8, [0x10, 0x03], null).ToFrames();
        Assert.Single(frames);
    }

    [Fact]
    public void FunctionalRequest_IsAnsweredByEachEcu()
    {
        var frames = new TraceBuilder().FunctionalRequest(0x7DF, [0x01, 0x0C],
            (0x7E8, [0x04, 0x41, 0x0C, 0x1A, 0xF8]), (0x7E9, [0x04, 0x41, 0x0C, 0x1A, 0xF8])).ToFrames();
        Assert.Equal([0x7DFu, 0x7E8u, 0x7E9u], frames.Select(f => f.Identifier));
    }

    [Fact]
    public void TesterPresent_IsSuppressedRequest()
    {
        var f = new TraceBuilder().TesterPresent(0x7E0).ToFrames().Single();
        Assert.Equal([0x02, 0x3E, 0x80], f.GetPayload().Take(3));
    }

    // ------------------------------------------------------------------ ASC round trip through the real importer

    [Fact]
    public async Task Asc_RoundTripsThroughRealImporter()
    {
        var builder = new TraceBuilder().At(1).Periodic(0x100, [1, 2, 3, 4, 5, 6, 7, 8], 3, 10)
            .Dm1(0x17, 110, 3).ErrorFrame().Advance(1)
            .UdsExchange(0x7E0, 0x7E8, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41]);
        var expected = builder.ToFrames();
        var path = Path.Combine(_dir, "t.asc");
        File.WriteAllText(path, builder.ToAsc());
        var read = new List<CanFrame>();
        await foreach (var f in TraceImporter.ReadAsync(path)) read.Add(f);

        Assert.Equal(expected.Count, read.Count);
        for (var i = 0; i < read.Count; i++)
        {
            Assert.Equal(expected[i].Identifier, read[i].Identifier);
            Assert.Equal(expected[i].IsError, read[i].IsError);
            Assert.Equal(expected[i].IsExtended, read[i].IsExtended);
            Assert.Equal(expected[i].GetPayload(), read[i].GetPayload());
            Assert.True(Math.Abs(expected[i].TimestampNanoseconds - read[i].TimestampNanoseconds) <= 1_000);
        }
    }

    // ------------------------------------------------------------------ CddBuilder

    [Fact]
    public void CddBuilder_IsDeterministic() =>
        Assert.Equal(new CddBuilder().Did(0xF190, "Vin", 136).Build(), new CddBuilder().Did(0xF190, "Vin", 136).Build());

    [Fact]
    public void CddBuilder_DidsParseBackWithUnitScaleAndLength()
    {
        var catalog = new CddBuilder().Ecu("ENGINE_X")
            .Did(0xF40D, "VehicleSpeed", 8, "km/h", 1, 0)
            .Did(0xF405, "CoolantTemp", 8, "degC", 0.5, -40, "Coolant temperature")
            .Load();
        Assert.Equal("ENGINE_X", catalog.Ecu);
        var speed = catalog.Parameters.Single(p => p.Did == 0xF40D);
        Assert.Equal("VehicleSpeed", speed.Name);
        Assert.Equal(8, speed.BitLength);
        Assert.Equal("km/h", speed.Unit);
        Assert.Equal(1.0, speed.Factor);
        var temp = catalog.Parameters.Single(p => p.Did == 0xF405);
        Assert.Equal(0.5, temp.Factor);
        Assert.Equal(-40.0, temp.Offset);
    }

    [Fact]
    public void CddBuilder_DidServicesAreStructural()
    {
        var catalog = new CddBuilder().Did(0xF190, "Vin", 8).Load();
        var service = catalog.ServiceDefinitions.Single(s => s.Name == "Vin");
        Assert.Equal(0x22, service.ServiceId);
        Assert.Equal(0xF190, service.Identifier);
        Assert.Equal(DiagnosticServiceIdSource.Structural, service.Source);
    }

    [Fact]
    public void CddBuilder_RoutinesDtcsVariantsAndServices()
    {
        var catalog = new CddBuilder()
            .Routine(0x0203, "CheckMemory")
            .Dtc(0x123456, "P0123", "Throttle position sensor low")
            .Variant("VARIANT_A", "First")
            .Service("Security_Seed", 0x27, 1)
            .Load();
        Assert.Contains(catalog.RoutineDefinitions, r => r.Identifier == 0x0203 && r.Name == "CheckMemory");
        var dtc = Assert.Single(catalog.DtcDefinitions);
        Assert.Equal(0x123456, dtc.Code);
        Assert.Equal("P0123", dtc.Name);
        Assert.Contains(catalog.VariantDefinitions, v => v.Name == "VARIANT_A");
        var seed = catalog.ServiceDefinitions.Single(s => s.Name == "Security_Seed");
        Assert.Equal(0x27, seed.ServiceId);
        Assert.Equal((byte)1, seed.SubFunction);
    }

    [Fact]
    public void CddBuilder_EscapesMarkup()
    {
        var xml = new CddBuilder().Dtc(1, "A&B", "<x>").Build();
        Assert.Contains("A&amp;B", xml);
        System.Xml.Linq.XDocument.Parse(xml);
    }

    // ------------------------------------------------------------------ OdxBuilder

    [Fact]
    public void OdxBuilder_ProducesValidOdxThatRoundTrips()
    {
        var path = new OdxBuilder().Ecu("ECU_B")
            .Did(0xF40D, "VehicleSpeed", "km/h", 1, 0, 8, 0, 250)
            .Dtc(0x123456, "P0123", "Throttle low")
            .Routine(0x0203, "CheckMemory")
            .WriteTo(Path.Combine(_dir, "a.odx-d"));
        Assert.Empty(OdxCatalogWriter.Validate(path));
        var loaded = OdxCatalogReader.Load(path);
        Assert.Equal("VehicleSpeed", loaded.Parameters.Single().Name);
        Assert.Equal("km/h", loaded.Parameters.Single().Unit);
        Assert.Contains(loaded.DtcDefinitions, d => d.Code == 0x123456);
    }

    [Fact]
    public void OdxBuilder_Pdx_IsLoadableAndDeterministic()
    {
        var builder = new OdxBuilder().Did(0xF190, "Vin", bits: 8);
        Assert.Equal(builder.ToPdxBytes(), builder.ToPdxBytes());
        var path = builder.WritePdx(Path.Combine(_dir, "a.pdx"));
        var all = OdxCatalogReader.LoadAll(path);
        Assert.Contains(all, c => c.Parameters.Any(p => p.Did == 0xF190));
    }

    [Fact]
    public void OdxBuilder_BuildText_IsDeterministicWellFormedXml()
    {
        var text = new OdxBuilder().Did(1, "A").BuildText();
        Assert.Equal(text, new OdxBuilder().Did(1, "A").BuildText());
        System.Xml.Linq.XDocument.Parse(text);
    }

    // ------------------------------------------------------------------ conversation level

    [Fact]
    public void Conversations_AreBuiltFromSyntheticTrace()
    {
        var frames = new TraceBuilder().At(1)
            .UdsExchange(0x7E0, 0x7E8, [0x10, 0x03], [0x50, 0x03, 0x00, 0x32, 0x01, 0xF4])
            .UdsNegative(0x7E0, 0x7E8, [0x27, 0x01], 0x37)
            .ToFrames();
        var conversations = DiagnosticConversationBuilder.Build(frames, UdsTransactionAnalyzer.Analyze(frames));
        Assert.Equal(2, conversations.Count);
        Assert.Contains(conversations, c => c.NegativeResponseCode == 0x37);
    }
}
