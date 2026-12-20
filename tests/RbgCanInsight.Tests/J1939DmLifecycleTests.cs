using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class J1939DmLifecycleTests
{
    private const byte Tester = 0xF9;

    private static byte[] DtcBytes(int spn, int fmi, int occurrence) =>
    [
        (byte)(spn & 0xFF), (byte)((spn >> 8) & 0xFF), (byte)((((spn >> 16) & 7) << 5) | (fmi & 0x1F)),
        (byte)(occurrence & 0x7F)
    ];

    private static TraceBuilder Dm2(TraceBuilder b, byte source, params (int Spn, int Fmi, int Oc)[] dtcs)
    {
        var data = new byte[8];
        Array.Fill(data, (byte)0xFF);
        data[0] = 0x00;
        if (dtcs.Length > 0) DtcBytes(dtcs[0].Spn, dtcs[0].Fmi, dtcs[0].Oc).CopyTo(data, 2);
        else { data[2] = data[3] = data[4] = data[5] = 0; }
        return b.Frame(TraceBuilder.J1939Id(0xFECB, source), data, extended: true);
    }

    private static TraceBuilder Request(TraceBuilder b, byte requester, byte target, int pgn) =>
        b.Frame(TraceBuilder.J1939Id(0xEA00, requester, target), [(byte)pgn, (byte)(pgn >> 8), (byte)(pgn >> 16)], extended: true);

    private static TraceBuilder Ack(TraceBuilder b, byte ecu, byte requester, int pgn, byte control = 0) =>
        b.Frame(TraceBuilder.J1939Id(0xE800, ecu, requester),
            [control, 0xFF, 0xFF, 0xFF, requester, (byte)pgn, (byte)(pgn >> 8), (byte)(pgn >> 16)], extended: true);

    private static J1939DmLifecycleResult Run(TraceBuilder b) => J1939DmLifecycle.Analyze(b.ToFrames());

    private static IEnumerable<J1939DmEvent> Of(J1939DmLifecycleResult r, J1939DmEventKind kind) =>
        r.Events.Where(e => e.Kind == kind);

    [Fact]
    public void FirstDm1_ActivatesTheDtcWithItsOccurrenceCount()
    {
        var r = Run(new TraceBuilder().At(1).Dm1(0x00, 110, 3, 2));
        var e = Assert.Single(r.Events, x => x.Kind == J1939DmEventKind.Activated);
        Assert.Equal(110, e.Spn);
        Assert.Equal(3, e.Fmi);
        Assert.Equal(2, e.Occurrence);
        Assert.Equal((byte)0x00, e.SourceAddress);
        Assert.Contains("SPN 110 FMI 3", e.Description);
        Assert.Contains("MIL on", e.Description);
    }

    [Fact]
    public void RepeatedIdenticalDm1_IsOneActivation()
    {
        var b = new TraceBuilder().At(1);
        for (var i = 0; i < 5; i++) b.Dm1(0x00, 110, 3).Advance(1000);
        var r = Run(b);
        Assert.Single(Of(r, J1939DmEventKind.Activated));
        Assert.Empty(Of(r, J1939DmEventKind.Deactivated));
        var life = Assert.Single(r.Dtcs);
        Assert.True(life.ActiveAtEnd);
        Assert.Equal(1, life.Activations);
    }

    [Fact]
    public void DtcDisappearingFromDm1_IsDeactivatedAtTheNextBroadcast()
    {
        var b = new TraceBuilder().At(1).Dm1(0x00, 110, 3).Advance(1000).Dm1NoFaults(0x00);
        var r = Run(b);
        var gone = Assert.Single(Of(r, J1939DmEventKind.Deactivated));
        Assert.Equal(1_001_000_000, gone.TimestampNanoseconds);
        Assert.Contains("no longer listed", gone.Description);
        Assert.False(Assert.Single(r.Dtcs).ActiveAtEnd);
    }

    [Fact]
    public void DtcComingBack_IsReactivatedAndCounted()
    {
        var b = new TraceBuilder().At(1).Dm1(0x00, 110, 3, 1).Advance(1000).Dm1NoFaults(0x00).Advance(1000)
            .Dm1(0x00, 110, 3, 2);
        var r = Run(b);
        Assert.Single(Of(r, J1939DmEventKind.Activated));
        var again = Assert.Single(Of(r, J1939DmEventKind.Reactivated));
        Assert.Equal(2, again.Occurrence);
        var life = Assert.Single(r.Dtcs);
        Assert.Equal(2, life.Activations);
        Assert.Equal(2, life.MaxOccurrence);
        Assert.True(life.ActiveAtEnd);
    }

    [Fact]
    public void OccurrenceCounterRisingWhileActive_IsReported()
    {
        var b = new TraceBuilder().At(1).Dm1(0x00, 110, 3, 1).Advance(1000).Dm1(0x00, 110, 3, 4);
        var e = Assert.Single(Of(Run(b), J1939DmEventKind.OccurrenceIncreased));
        Assert.Equal(4, e.Occurrence);
        Assert.Contains("1 -> 4", e.Description);
    }

    [Fact]
    public void SameSpnOnTwoSources_StaysIndependent()
    {
        var b = new TraceBuilder().At(1).Dm1(0x00, 110, 3).Advance(10).Dm1(0x03, 110, 3).Advance(1000)
            .Dm1NoFaults(0x00).Advance(10).Dm1(0x03, 110, 3);
        var r = Run(b);
        Assert.Equal(2, Of(r, J1939DmEventKind.Activated).Count());
        var gone = Assert.Single(Of(r, J1939DmEventKind.Deactivated));
        Assert.Equal((byte)0x00, gone.SourceAddress);
        Assert.Equal(2, r.Dtcs.Count);
        Assert.True(r.Dtcs.Single(d => d.SourceAddress == 0x03).ActiveAtEnd);
        Assert.False(r.Dtcs.Single(d => d.SourceAddress == 0x00).ActiveAtEnd);
    }

    [Fact]
    public void SameSourceOnTwoChannels_StaysIndependent()
    {
        var b = new TraceBuilder().At(1).Dm1(0x00, 110, 3).Advance(10).OnChannel(1).Dm1(0x00, 110, 3).Advance(1000)
            .OnChannel(0).Dm1NoFaults(0x00);
        var r = Run(b);
        Assert.Equal(2, Of(r, J1939DmEventKind.Activated).Count());
        Assert.Single(Of(r, J1939DmEventKind.Deactivated));
        Assert.Equal(1, r.Dtcs.Count(d => d.ActiveAtEnd));
    }

    [Fact]
    public void LampChanges_AreEventsButTheFirstBroadcastIsNot()
    {
        var b = new TraceBuilder().At(1).Dm1NoFaults(0x00).Advance(1000).Dm1(0x00, 110, 3, 1, 0x40).Advance(1000)
            .Dm1NoFaults(0x00);
        var lamps = Of(Run(b), J1939DmEventKind.LampChanged).ToArray();
        Assert.Equal(2, lamps.Length);
        Assert.Contains("Off -> On", lamps[0].Description);
        Assert.Contains("On -> Off", lamps[1].Description);
    }

    [Fact]
    public void MultiPacketDm1_ActivatesEveryDtcAndCitesTransportFrames()
    {
        var b = new TraceBuilder().At(1).Dm1Bam(0x00, [(110, 3, 1), (100, 4, 1), (190, 2, 5)]);
        var frames = b.ToFrames();
        var r = J1939DmLifecycle.Analyze(frames);
        var activated = Of(r, J1939DmEventKind.Activated).ToArray();
        Assert.Equal(3, activated.Length);
        Assert.All(activated, e => Assert.True(e.FrameIndices.Count >= 3));
        Assert.Equal([100, 110, 190], activated.Select(e => e.Spn!.Value).Order());
    }

    [Fact]
    public void MultiPacketDm1_ThatLosesAPacket_IsATransportFailureNotAnActivation()
    {
        var b = new TraceBuilder().At(1).Dm1Bam(0x00, [(110, 3, 1), (100, 4, 1), (190, 2, 5)]);
        var frames = b.ToFrames();
        frames.RemoveAt(frames.Count - 1);
        var r = J1939DmLifecycle.Analyze(frames);
        Assert.Empty(Of(r, J1939DmEventKind.Activated));
        var failed = Assert.Single(Of(r, J1939DmEventKind.TransportFailed));
        Assert.Contains("DM1", failed.Description);
    }

    [Fact]
    public void MultiPacketDm1_ThenSinglePacketDm1WithFewerDtcs_DeactivatesTheMissingOnes()
    {
        var b = new TraceBuilder().At(1).Dm1Bam(0x00, [(110, 3, 1), (100, 4, 1)]).Advance(1000).Dm1(0x00, 110, 3);
        var r = Run(b);
        var gone = Assert.Single(Of(r, J1939DmEventKind.Deactivated));
        Assert.Equal(100, gone.Spn);
    }

    [Fact]
    public void Dm2_ListsStoredDtcsOnceAndNoticesWhenTheyLeave()
    {
        var b = new TraceBuilder().At(1);
        Dm2(b, 0x00, (110, 3, 4)).Advance(1000);
        Dm2(b, 0x00, (110, 3, 4)).Advance(1000);
        Dm2(b, 0x00).Advance(1000);
        var r = Run(b);
        var stored = Assert.Single(Of(r, J1939DmEventKind.StoredReported));
        Assert.Equal(4, stored.Occurrence);
        Assert.Single(Of(r, J1939DmEventKind.StoredDisappeared));
        Assert.Contains(r.Observations, o => o.Memory == "DM2" && o.Kind == DtcObservationKind.Reported);
    }

    [Fact]
    public void Dm3Request_WithAck_IsAcknowledgedAndProducesAClearObservation()
    {
        var b = new TraceBuilder().At(1);
        Request(b, Tester, 0x00, 0xFECC).Advance(20);
        Ack(b, 0x00, Tester, 0xFECC);
        var r = Run(b);
        Assert.Single(Of(r, J1939DmEventKind.ClearRequested));
        var ack = Assert.Single(Of(r, J1939DmEventKind.ClearAcknowledged));
        Assert.Equal((byte)0x00, ack.SourceAddress);
        Assert.Contains("DM3", ack.Description);
        var observation = Assert.Single(r.Observations, o => o.Kind == DtcObservationKind.ClearAcknowledged);
        Assert.Equal("SA 0x00", observation.Ecu);
        Assert.Equal(DtcProtocol.J1939, observation.Protocol);
    }

    [Fact]
    public void Dm11Request_WithNack_IsRejected()
    {
        var b = new TraceBuilder().At(1);
        Request(b, Tester, 0x00, 0xFED3).Advance(20);
        Ack(b, 0x00, Tester, 0xFED3, control: 1);
        var r = Run(b);
        var rejected = Assert.Single(Of(r, J1939DmEventKind.ClearRejected));
        Assert.Contains("NACK", rejected.Description);
        Assert.Empty(Of(r, J1939DmEventKind.ClearAcknowledged));
    }

    [Theory]
    [InlineData((byte)2, "access denied")]
    [InlineData((byte)3, "cannot respond")]
    public void OtherNegativeControls_AreNamed(byte control, string text)
    {
        var b = new TraceBuilder().At(1);
        Request(b, Tester, 0x00, 0xFECC).Advance(20);
        Ack(b, 0x00, Tester, 0xFECC, control);
        Assert.Contains(text, Assert.Single(Of(Run(b), J1939DmEventKind.ClearRejected)).Description);
    }

    [Fact]
    public void DirectedRequestWithoutAnswer_IsUnanswered()
    {
        var b = new TraceBuilder().At(1);
        Request(b, Tester, 0x00, 0xFED3);
        var r = Run(b);
        var e = Assert.Single(Of(r, J1939DmEventKind.ClearUnanswered));
        Assert.Contains("result unknown", e.Description);
        Assert.Equal("SA 0x00", Assert.Single(r.Observations, o => o.Kind == DtcObservationKind.ClearUnanswered).Ecu);
    }

    [Fact]
    public void GlobalRequestWithoutAnswer_ClaimsNothingAndIsUnknown()
    {
        var b = new TraceBuilder().At(1);
        Request(b, Tester, 0xFF, 0xFECC);
        var r = Run(b);
        Assert.Contains("ECUs need not answer", Assert.Single(Of(r, J1939DmEventKind.ClearUnanswered)).Description);
        Assert.Equal(string.Empty, Assert.Single(r.Observations).Ecu);
    }

    [Fact]
    public void GlobalRequest_WithTwoAcks_ProducesTwoAcknowledgments()
    {
        var b = new TraceBuilder().At(1);
        Request(b, Tester, 0xFF, 0xFECC).Advance(10);
        Ack(b, 0x00, Tester, 0xFECC).Advance(5);
        Ack(b, 0x03, Tester, 0xFECC);
        var r = Run(b);
        Assert.Equal([(byte)0x00, (byte)0x03], Of(r, J1939DmEventKind.ClearAcknowledged).Select(e => e.SourceAddress));
        Assert.Empty(Of(r, J1939DmEventKind.ClearUnanswered));
    }

    [Fact]
    public void AckAfterTheWindow_IsNotMatched()
    {
        var b = new TraceBuilder().At(1);
        Request(b, Tester, 0x00, 0xFECC).Advance(2000);
        Ack(b, 0x00, Tester, 0xFECC);
        var r = Run(b);
        Assert.Empty(Of(r, J1939DmEventKind.ClearAcknowledged));
        Assert.Single(Of(r, J1939DmEventKind.ClearUnanswered));
    }

    [Fact]
    public void AckFromAnotherEcuForADirectedRequest_IsNotMatched()
    {
        var b = new TraceBuilder().At(1);
        Request(b, Tester, 0x00, 0xFECC).Advance(10);
        Ack(b, 0x03, Tester, 0xFECC);
        Assert.Empty(Of(Run(b), J1939DmEventKind.ClearAcknowledged));
    }

    [Fact]
    public void DeactivationAfterAClearAck_MentionsIt()
    {
        var b = new TraceBuilder().At(1).Dm1(0x00, 110, 3).Advance(500);
        Request(b, Tester, 0x00, 0xFED3).Advance(20);
        Ack(b, 0x00, Tester, 0xFED3).Advance(200);
        b.Dm1NoFaults(0x00);
        var gone = Assert.Single(Of(Run(b), J1939DmEventKind.Deactivated));
        Assert.Contains("clear acknowledgment", gone.Description);
    }

    [Fact]
    public void Dm13_IsReportedWithRawCommandBytes()
    {
        var b = new TraceBuilder().At(1).Frame(TraceBuilder.J1939Id(0xDF00, Tester, 0xFF),
            [0xCF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], extended: true);
        var e = Assert.Single(Run(b).Events);
        Assert.Equal(J1939DmEventKind.StopStartBroadcast, e.Kind);
        Assert.Contains("CFFFFFFFFFFFFFFF", e.Description);
        Assert.Contains("not interpreted", e.Description);
    }

    [Fact]
    public void MalformedDm1_IsIgnored()
    {
        var b = new TraceBuilder().At(1).Frame(TraceBuilder.J1939Id(0xFECA, 0x00), [0x00, 0xFF, 0x01], extended: true);
        Assert.Empty(Run(b).Events);
    }

    [Fact]
    public void TraceWithoutJ1939_ProducesNothing()
    {
        var b = new TraceBuilder().At(1).Periodic(0x100, [1, 2, 3], 10, 10);
        var r = Run(b);
        Assert.Empty(r.Events);
        Assert.Empty(r.Dtcs);
        Assert.Empty(r.Observations);
    }

    [Fact]
    public void EmptyTrace_ProducesNothing() =>
        Assert.Empty(J1939DmLifecycle.Analyze([]).Events);

    [Fact]
    public void ErrorAndRemoteFrames_AreSkipped()
    {
        var b = new TraceBuilder().At(1).ErrorFrame().Advance(1).Dm1(0x00, 110, 3);
        Assert.Single(Of(Run(b), J1939DmEventKind.Activated));
    }

    [Fact]
    public void Events_AreOrderedByTime()
    {
        var b = new TraceBuilder().At(1).Dm1(0x00, 110, 3).Advance(500);
        Request(b, Tester, 0x00, 0xFED3).Advance(20);
        Ack(b, 0x00, Tester, 0xFED3).Advance(200);
        b.Dm1NoFaults(0x00);
        var times = Run(b).Events.Select(e => e.TimestampNanoseconds).ToArray();
        Assert.Equal(times.Order(), times);
    }

    [Fact]
    public void Cancellation_IsHonoured()
    {
        var b = new TraceBuilder().At(1).Periodic(0x18FECA00, [0x00, 0xFF, 0, 0, 0, 0, 0xFF, 0xFF], 10_000, 1, extended: true);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => J1939DmLifecycle.Analyze(b.ToFrames(), null, cts.Token));
    }

    // ------------------------------------------------------------------------------------------ decoder pieces

    [Fact]
    public void AckDecoder_ReadsControlAddressAndPgn()
    {
        Assert.True(J1939DiagnosticDecoder.TryDecodeAck([1, 0xFF, 0xFF, 0xFF, 0xF9, 0xCC, 0xFE, 0x00], out var ack));
        Assert.Equal(J1939AckControl.Negative, ack!.Control);
        Assert.Equal((byte)0xF9, ack.AddressAcknowledged);
        Assert.Equal(0xFECCu, ack.Pgn);
        Assert.False(ack.IsPositive);
        Assert.False(J1939DiagnosticDecoder.TryDecodeAck([0, 0, 0], out _));
        Assert.True(J1939DiagnosticDecoder.TryDecodeAck([9, 0, 0, 0, 0, 0, 0, 0], out var odd));
        Assert.Equal(J1939AckControl.Unknown, odd!.Control);
    }

    [Fact]
    public void RequestDecoder_ReadsThePgnLittleEndian()
    {
        Assert.True(J1939DiagnosticDecoder.TryDecodeRequest([0xD3, 0xFE, 0x00], out var pgn));
        Assert.Equal(0xFED3u, pgn);
        Assert.False(J1939DiagnosticDecoder.TryDecodeRequest([0xD3, 0xFE], out _));
    }

    [Fact]
    public void Dm5Decoder_TreatsFfAsNotAvailable()
    {
        Assert.True(J1939DiagnosticDecoder.TryDecodeDm5([2, 5, 0x13, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], out var dm5));
        Assert.Equal((byte)2, dm5!.ActiveDtcCount);
        Assert.Equal((byte)5, dm5.PreviouslyActiveDtcCount);
        Assert.True(J1939DiagnosticDecoder.TryDecodeDm5([0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], out var na));
        Assert.Null(na!.ActiveDtcCount);
        Assert.False(J1939DiagnosticDecoder.TryDecodeDm5([1, 2], out _));
    }

    [Theory]
    [InlineData(0xFECAu, "DM1")]
    [InlineData(0xFECBu, "DM2")]
    [InlineData(0xFECCu, "DM3")]
    [InlineData(0xFECEu, "DM5")]
    [InlineData(0xFED3u, "DM11")]
    [InlineData(0xDF00u, "DM13")]
    [InlineData(0xDF25u, "DM13")]
    public void DmLabels_AreResolved(uint pgn, string label) =>
        Assert.Equal(label, J1939DiagnosticDecoder.DmLabel(pgn));

    [Fact]
    public void UnknownPgn_HasNoDmLabel() => Assert.Null(J1939DiagnosticDecoder.DmLabel(0xF004));

    // ------------------------------------------------------------------------------------------ detector

    private static IReadOnlyList<VehicleEvent> Detect(IReadOnlyList<CanFrame> frames) =>
        new J1939DmLifecycleDetector().Detect(
            new VehicleEventContext(frames, []), CancellationToken.None).ToArray();

    [Fact]
    public void Detector_EmitsValidDtcEventsWithEvidence()
    {
        var b = new TraceBuilder().At(1).Dm1(0x00, 110, 3).Advance(500);
        Request(b, Tester, 0x00, 0xFED3).Advance(20);
        Ack(b, 0x00, Tester, 0xFED3).Advance(200);
        b.Dm1NoFaults(0x00);
        var frames = b.ToFrames();
        var events = Detect(frames);
        Assert.NotEmpty(events);
        Assert.Empty(VehicleEventValidator.Validate(events, frames.Count));
        Assert.All(events, e => Assert.Equal(VehicleEventCategory.Dtc, e.Category));
        Assert.All(events, e => Assert.StartsWith("dtc.j1939.", e.KindId));
        Assert.Contains(events, e => e.KindId == "dtc.j1939.activated" && e.Source == "SA 0x00");
        Assert.Contains(events, e => e.KindId == "dtc.j1939.deactivated");
        Assert.Contains(events, e => e.KindId == "dtc.j1939.clear-acknowledged");
    }

    [Fact]
    public void Detector_IsRegisteredInTheDefaultPipeline()
    {
        var stage = VehicleEventDetectorRegistry.Default.Stages.Single(s => s.Slot.Id == VehicleEventSlots.J1939Lifecycle);
        Assert.IsType<J1939DmLifecycleDetector>(stage.Detector);
    }

    [Fact]
    public void Detector_StaysQuietWithoutExtendedFrames()
    {
        var frames = new TraceBuilder().At(1).Periodic(0x100, [1, 2, 3], 10, 10).ToFrames();
        Assert.Empty(Detect(frames));
    }

    [Fact]
    public void Detector_IsDeterministic()
    {
        var b = new TraceBuilder().At(1).Dm1Bam(0x00, [(110, 3, 1), (100, 4, 1)]).Advance(1000).Dm1(0x00, 110, 3);
        var frames = b.ToFrames();
        Assert.Equal(Detect(frames), Detect(frames));
    }

    [Fact]
    public void Detector_InMixedTrace_CoexistsWithUdsConversations()
    {
        var frames = Events.EventScenarios.MixedFrames();
        var conversations = Events.EventScenarios.Conversations(frames);
        var result = VehicleEventPipeline.Default.RunDetailed(new VehicleEventContext(frames, conversations));
        Assert.Empty(result.Failures);
        Assert.Contains(result.Events, e => e.KindId == "dtc.j1939.activated");
        Assert.Contains(result.Events, e => e.KindId == "dtc.j1939.deactivated");
        Assert.Empty(VehicleEventValidator.Validate(result.Events, frames.Count));
    }
}
