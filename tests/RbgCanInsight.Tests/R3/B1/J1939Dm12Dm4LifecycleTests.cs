using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.R3.B1;

/// <summary>R3-03: DM12 behaves like DM1 with its own lifecycle key; DM4 freeze frames link to the DM1 lifecycle.</summary>
public sealed class J1939Dm12Dm4LifecycleTests
{
    private const byte Ecu = 0x00;
    private static readonly uint Dm1 = J1939DiagnosticDecoder.Dm1Pgn;
    private static readonly uint Dm12 = J1939DiagnosticDecoder.Dm12Pgn;
    private static readonly uint Dm4 = J1939DiagnosticDecoder.Dm4Pgn;

    private static byte[] NoFaults => [0x00, 0xFF, 0x00, 0x00, 0x00, 0x00, 0xFF, 0xFF];

    private static J1939DmLifecycleResult Run(J1939Builder b) => J1939DmLifecycle.Analyze(b.Frames);

    private static IEnumerable<J1939DmEvent> Of(J1939DmLifecycleResult r, J1939DmEventKind kind) => r.Events.Where(e => e.Kind == kind);

    [Fact]
    public void Dm12_Appears_AndClears()
    {
        var b = new J1939Builder().At(1)
            .Single(Dm12, Ecu, 0xFF, J1939Builder.DtcList(0x40, J1939Builder.Dtc(110, 3, 2))).Advance(1000)
            .Single(Dm12, Ecu, 0xFF, NoFaults);
        var r = Run(b);
        var on = Assert.Single(Of(r, J1939DmEventKind.Activated));
        Assert.Equal("DM12", on.DmLabel);
        Assert.Contains("DM12 SPN 110 FMI 3", on.Description);
        var off = Assert.Single(Of(r, J1939DmEventKind.Deactivated));
        Assert.Equal("DM12", off.DmLabel);
        var life = Assert.Single(r.Dtcs);
        Assert.Equal("DM12", life.DmLabel);
        Assert.False(life.ActiveAtEnd);
        Assert.All(r.Observations, o => Assert.Equal("DM12", o.Memory));
    }

    [Fact]
    public void Dm12_AndDm1_OfTheSameDtc_AreIndependent()
    {
        var b = new J1939Builder().At(1)
            .Single(Dm1, Ecu, 0xFF, J1939Builder.DtcList(0x40, J1939Builder.Dtc(110, 3, 1))).Advance(10)
            .Single(Dm12, Ecu, 0xFF, J1939Builder.DtcList(0x40, J1939Builder.Dtc(110, 3, 1))).Advance(1000)
            .Single(Dm12, Ecu, 0xFF, NoFaults).Advance(10)
            .Single(Dm1, Ecu, 0xFF, J1939Builder.DtcList(0x40, J1939Builder.Dtc(110, 3, 1)));
        var r = Run(b);
        Assert.Equal(2, r.Dtcs.Count);
        var d1 = Assert.Single(r.Dtcs, d => d.DmLabel == "DM1");
        var d12 = Assert.Single(r.Dtcs, d => d.DmLabel == "DM12");
        Assert.True(d1.ActiveAtEnd);
        Assert.False(d12.ActiveAtEnd);
        Assert.Single(Of(r, J1939DmEventKind.Deactivated));
        Assert.Equal(2, Of(r, J1939DmEventKind.Activated).Count());
    }

    [Fact]
    public void Dm12Dropping_DoesNotDeactivateAStoryThatDm1StillLists()
    {
        var b = new J1939Builder().At(1)
            .Single(Dm1, Ecu, 0xFF, J1939Builder.DtcList(0x40, J1939Builder.Dtc(110, 3, 1))).Advance(10)
            .Single(Dm12, Ecu, 0xFF, J1939Builder.DtcList(0x40, J1939Builder.Dtc(110, 3, 1))).Advance(1000)
            .Single(Dm12, Ecu, 0xFF, NoFaults);
        var story = Assert.Single(RbgCanInsight.Diagnostics.DtcLifecycleBuilder.Build(Run(b).Observations).Stories);
        Assert.DoesNotContain(story.Steps, s => s.Kind == RbgCanInsight.Diagnostics.DtcStoryStepKind.Deactivated);
    }

    [Fact]
    public void Dm12_Multipacket_ViaBam_IsReassembled()
    {
        var payload = J1939Builder.DtcList(0x40, J1939Builder.Dtc(110, 3, 1), J1939Builder.Dtc(100, 4, 2), J1939Builder.Dtc(190, 2, 5));
        var r = Run(new J1939Builder().At(1).Bam(Dm12, Ecu, payload));
        Assert.Equal(3, Of(r, J1939DmEventKind.Activated).Count());
        Assert.All(r.Events.Where(e => e.Kind == J1939DmEventKind.Activated), e => Assert.Equal("DM12", e.DmLabel));
        Assert.Empty(Of(r, J1939DmEventKind.TransportFailed));
    }

    [Fact]
    public void Dm4_LinksToTheDm1LifecycleOfTheSameDtc()
    {
        var b = new J1939Builder().At(1)
            .Single(Dm1, Ecu, 0xFF, J1939Builder.DtcList(0x40, J1939Builder.Dtc(110, 3, 1))).Advance(100)
            .Single(Dm4, Ecu, 0xF9, J1939Builder.FreezeFrame(110, 3, 1, 0x11, 0x22, 0x33));
        var r = Run(b);
        var ev = Assert.Single(Of(r, J1939DmEventKind.FreezeFrameStored));
        Assert.Equal(110, ev.Spn);
        Assert.Equal(3, ev.Fmi);
        Assert.Contains("freeze frame stored for SPN 110 FMI 3", ev.Description);
        Assert.Contains("linked to the DM1 lifecycle", ev.Description);
        var life = Assert.Single(r.Dtcs);
        Assert.Contains(ev, life.History);
    }

    [Fact]
    public void Dm4_WithoutDm1Evidence_IsReportedAsUnlinked_AndRepeatsAreDeduplicated()
    {
        var b = new J1939Builder().At(1)
            .Single(Dm4, Ecu, 0xF9, J1939Builder.FreezeFrame(520, 2, 1, 1, 2, 3)).Advance(50)
            .Single(Dm4, Ecu, 0xF9, J1939Builder.FreezeFrame(520, 2, 1, 1, 2, 3)).Advance(50)
            .Single(Dm4, Ecu, 0xF9, J1939Builder.FreezeFrame(520, 2, 1, 9, 9, 9));
        var r = Run(b);
        var events = Of(r, J1939DmEventKind.FreezeFrameStored).ToArray();
        Assert.Equal(2, events.Length); // identical repeat suppressed, changed data reported
        Assert.All(events, e => Assert.Contains("no matching DM1 lifecycle observed", e.Description));
        Assert.Empty(r.Dtcs);
    }

    [Theory]
    [InlineData(0xD3, null, 2)]   // DM11, global request without any answer
    [InlineData(0xD3, 0x00, 2)]   // DM11, acknowledged
    [InlineData(0xCC, 0x00, 2)]   // DM3, acknowledged
    [InlineData(0xD3, 0x01, 1)]   // DM11, rejected: nothing was cleared
    public void Dm4_SameFreezeFrameAfterAClear_IsReportedAgain(int pgnLow, int? ackControl, int expected)
    {
        var frame = J1939Builder.FreezeFrame(520, 2, 1, 1, 2, 3);
        var b = new J1939Builder().At(1).Single(Dm4, Ecu, 0xF9, frame).Advance(100)
            .Single(0xEA00, 0xF9, ackControl is null ? (byte)0xFF : Ecu, (byte)pgnLow, 0xFE, 0x00).Advance(20);
        if (ackControl is { } control)
            b.Single(0xE800, Ecu, 0xF9, (byte)control, 0xFF, 0xFF, 0xFF, 0xF9, (byte)pgnLow, 0xFE, 0x00).Advance(20);
        b.Single(Dm4, Ecu, 0xF9, frame).Advance(50).Single(Dm4, Ecu, 0xF9, frame);
        Assert.Equal(expected, Of(Run(b), J1939DmEventKind.FreezeFrameStored).Count());
    }

    [Fact]
    public void Dm4_NoFreezeFrameAnswer_IsIgnored()
    {
        var b = new J1939Builder().At(1).Single(Dm4, Ecu, 0xF9, [0x00, 0, 0, 0, 0]);
        Assert.Empty(Of(Run(b), J1939DmEventKind.FreezeFrameStored));
    }

    [Fact]
    public void Dm4_Multipacket_FreezeFrameIsReported()
    {
        var data = Enumerable.Range(0, 20).Select(i => (byte)i).ToArray();
        var r = Run(new J1939Builder().At(1).Bam(Dm4, Ecu, J1939Builder.FreezeFrame(110, 3, 1, data)));
        Assert.Single(Of(r, J1939DmEventKind.FreezeFrameStored));
    }

    [Fact]
    public void Dm3Dm11AckLogic_IsUntouched()
    {
        // A DM11 request with an ACK still produces the clear events; DM12 does not interfere.
        var b = new J1939Builder().At(1)
            .Single(Dm12, Ecu, 0xFF, J1939Builder.DtcList(0x40, J1939Builder.Dtc(110, 3, 1))).Advance(100)
            .Single(0xEA00, 0xF9, Ecu, 0xD3, 0xFE, 0x00).Advance(20)
            .Single(0xE800, Ecu, 0xF9, 0x00, 0xFF, 0xFF, 0xFF, 0xF9, 0xD3, 0xFE, 0x00).Advance(100)
            .Single(Dm12, Ecu, 0xFF, NoFaults);
        var r = Run(b);
        Assert.Single(Of(r, J1939DmEventKind.ClearRequested));
        Assert.Single(Of(r, J1939DmEventKind.ClearAcknowledged));
        var off = Assert.Single(Of(r, J1939DmEventKind.Deactivated));
        Assert.Contains("after a clear acknowledgment", off.Description);
    }

    [Fact]
    public void DmLabels_IncludeDm4AndDm12()
    {
        Assert.Equal("DM4", J1939DiagnosticDecoder.DmLabel(Dm4));
        Assert.Equal("DM12", J1939DiagnosticDecoder.DmLabel(Dm12));
        Assert.Contains("DM12", J1939TransportLabels.PgnLabel(Dm12));
    }

    [Fact]
    public void Detector_MapsFreezeFrameEvents_WithValidEvidence()
    {
        var frames = new J1939Builder().At(1)
            .Single(Dm1, Ecu, 0xFF, J1939Builder.DtcList(0x40, J1939Builder.Dtc(110, 3, 1))).Advance(100)
            .Single(Dm4, Ecu, 0xF9, J1939Builder.FreezeFrame(110, 3, 1, 1, 2, 3)).Frames;
        var events = new J1939DmLifecycleDetector().Detect(new VehicleEventContext(frames, []), CancellationToken.None).ToArray();
        Assert.Contains(events, e => e.KindId == "dtc.j1939.freeze-frame");
        Assert.Empty(VehicleEventValidator.Validate(events, frames.Count));
    }

    [Fact]
    public void ExistingDm1Descriptions_AreUnchanged()
    {
        var r = Run(new J1939Builder().At(1).Single(Dm1, Ecu, 0xFF, J1939Builder.DtcList(0x40, J1939Builder.Dtc(110, 3, 2))));
        var e = Assert.Single(r.Events, x => x.Kind == J1939DmEventKind.Activated);
        Assert.Equal("DM1", e.DmLabel);
        Assert.StartsWith("DM1 SPN 110 FMI 3 became active", e.Description);
        Assert.Equal("DM1", Assert.Single(r.Dtcs).DmLabel);
    }
}
