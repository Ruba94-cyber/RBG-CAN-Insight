using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.Events;

public sealed class CoreVehicleEventDetectorTests
{
    private static IReadOnlyList<VehicleEvent> Run(IReadOnlyList<RbgCanInsight.Domain.CanFrame> frames,
        IReadOnlyList<VehicleEventMarker>? markers = null, long gap = VehicleEventContext.DefaultGapThresholdNanoseconds) =>
        VehicleEventPipeline.Core.Run(new VehicleEventContext(frames, EventScenarios.Conversations(frames), markers, gap));

    [Fact]
    public void ErrorFrame_CitesItsFrameAndChannel()
    {
        var frames = new TraceBuilder().At(1).Frame(0x100, [1]).OnChannel(1).ErrorFrame().ToFrames();
        var e = Assert.Single(Run(frames));
        Assert.Equal(VehicleEventKinds.ErrorFrame, e.KindId);
        Assert.Equal(VehicleEventSeverity.Error, e.Severity);
        Assert.Equal("Error frame on CAN 2", e.Description);
        Assert.Equal("CAN 2", e.Source);
        Assert.Equal([1], e.FrameIndices);
    }

    [Fact]
    public void Gap_OpensTheFrameAfterTheSilenceAndCitesBoth()
    {
        var frames = new TraceBuilder().At(0).Frame(0x100, [1]).Advance(5000).Frame(0x100, [1]).ToFrames();
        var e = Assert.Single(Run(frames));
        Assert.Equal(VehicleEventKinds.TrafficGap, e.KindId);
        Assert.Equal(0, e.TimestampNanoseconds);
        Assert.Equal([1, 0], e.FrameIndices);
        Assert.Equal("No frames for 5.0 s", e.Description);
    }

    [Fact]
    public void GapDetection_CanBeSwitchedOff()
    {
        var frames = new TraceBuilder().At(0).Frame(0x100, [1]).Advance(5000).Frame(0x100, [1]).ToFrames();
        Assert.Empty(Run(frames, gap: 0));
    }

    [Fact]
    public void SlowCadenceTrace_DoesNotReportGapsBetweenEveryFrame()
    {
        var frames = new TraceBuilder().Periodic(0x100, [1], 20, 2000).ToFrames();
        Assert.Empty(Run(frames));
    }

    [Fact]
    public void Markers_KeepTheirTimeLabelAndFrame()
    {
        var frames = new TraceBuilder().Periodic(0x100, [1], 5, 1).ToFrames();
        var events = Run(frames, [new(2_500_000, "Look here", 2), new(3_000_000, "  ", -1)]);
        Assert.Equal(["Look here", "Bookmark"], events.Select(e => e.Description));
        Assert.Equal([2], events[0].FrameIndices);
        Assert.Empty(events[1].FrameIndices);
        Assert.All(events, e => Assert.Equal(VehicleEventCategory.Marker, e.Category));
    }

    [Fact]
    public void Conversation_RequestAndResponse_CiteTheirFramesFirst()
    {
        var frames = new TraceBuilder().At(1).UdsExchange(0x7E0, 0x7E8, [0x22, 0xF1, 0x90],
            [0x62, 0xF1, 0x90, .. new byte[20]]).ToFrames();
        var events = Run(frames);
        var request = events.Single(e => e.Category == VehicleEventCategory.UdsRequest);
        var response = events.Single(e => e.Category == VehicleEventCategory.UdsResponse);
        Assert.Equal(0, request.PrimaryFrameIndex);
        Assert.Equal(frames.Count - 1, response.PrimaryFrameIndex);
        Assert.True(request.TimestampNanoseconds < response.TimestampNanoseconds);
        Assert.Equal(VehicleEventKinds.UdsRequest, request.KindId);
        Assert.Equal(VehicleEventKinds.UdsResponse, response.KindId);
        Assert.Empty(VehicleEventValidator.Validate(events, frames.Count));
    }

    [Fact]
    public void NegativeResponse_IsAWarningWithTheCodeInTheText()
    {
        var frames = new TraceBuilder().At(1).UdsNegative(0x7E0, 0x7E8, [0x27, 0x01], 0x35).ToFrames();
        var nrc = Run(frames).Single(e => e.Category == VehicleEventCategory.Nrc);
        Assert.Equal(VehicleEventSeverity.Warning, nrc.Severity);
        Assert.StartsWith("NRC 0x35", nrc.Description);
        Assert.Equal(VehicleEventKinds.UdsNegativeResponse, nrc.KindId);
    }

    [Fact]
    public void PendingResponses_AreNotTheFinalAnswer()
    {
        var frames = new TraceBuilder().At(1).UdsNegative(0x7E0, 0x7E8, [0x31, 0x01, 0xFF, 0x00], 0x22,
            pendingCount: 2, pendingSpacingMilliseconds: 100).ToFrames();
        var events = Run(frames);
        Assert.Single(events, e => e.Category == VehicleEventCategory.Nrc);
        Assert.StartsWith("NRC 0x22", events.Single(e => e.Category == VehicleEventCategory.Nrc).Description);
    }

    [Fact]
    public void UnansweredRequest_HasNoResponseEvent()
    {
        var frames = new TraceBuilder().At(1).UdsExchange(0x7E0, 0x7E8, [0x2E, 0xF1, 0x23, 0x01], null).ToFrames();
        var events = Run(frames);
        Assert.Single(events);
        Assert.Equal(VehicleEventCategory.UdsRequest, events[0].Category);
    }

    [Fact]
    public void Dtc_ResponseIsReportedWithItsCount()
    {
        var frames = new TraceBuilder().At(1).UdsExchange(0x7E0, 0x7E8, [0x19, 0x02, 0xFF],
            [0x59, 0x02, 0xFF, 0x12, 0x34, 0x56, 0x09, 0x1A, 0x2B, 0x3C, 0x2F]).ToFrames();
        var dtc = Run(frames).Single(e => e.Category == VehicleEventCategory.Dtc);
        Assert.Equal("ReadDTCInformation: 2 DTC(s)", dtc.Description);
        Assert.Equal(VehicleEventKinds.DtcReported, dtc.KindId);
    }

    [Fact]
    public void J1939Dm1_WithFaults_IsADtcEventAndWithoutFaults_IsNot()
    {
        var withFault = new TraceBuilder().At(1).Dm1(0x17, 110, 3).ToFrames();
        var none = new TraceBuilder().At(1).Dm1NoFaults(0x17).ToFrames();
        Assert.Single(Run(withFault), e => e.Category == VehicleEventCategory.Dtc);
        Assert.Empty(Run(none));
    }

    [Fact]
    public void OrdinaryTraffic_HasNoEvents() =>
        Assert.Empty(Run(new TraceBuilder().Periodic(0x100, [1, 2, 3], 100, 10).ToFrames()));

    [Fact]
    public void MixedScenario_EventsHonourTheEvidenceContract()
    {
        var frames = EventScenarios.MixedFrames();
        var events = Run(frames, EventScenarios.Markers(frames).Select(m =>
            new VehicleEventMarker(m.TimestampNanoseconds, m.Label, m.FrameIndex)).ToArray());
        // Bookmarks on the synthetic scenario may carry no frame (-1); everything else must be in range.
        Assert.Empty(VehicleEventValidator.Validate(events, frames.Count));
        Assert.Equal(events.Select(e => e.TimestampNanoseconds).Order(), events.Select(e => e.TimestampNanoseconds));
    }

    [Fact]
    public void Cancelled_ThrowsFromTheFrameDetector()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var frames = new TraceBuilder().ErrorFrame().ToFrames();
        Assert.Throws<OperationCanceledException>(() =>
            new CoreFrameEventDetector().Detect(new VehicleEventContext(frames, []), cts.Token));
    }

    [Fact]
    public void ErrorFramesOnDifferentChannels_AreSeparateEvents()
    {
        var frames = new TraceBuilder().At(1).OnChannel(0).ErrorFrame().OnChannel(2).ErrorFrame().ToFrames();
        Assert.Equal(["CAN 1", "CAN 3"], Run(frames).Select(e => e.Source).Order());
    }

    [Fact]
    public void FormatDuration_UsesSecondsThenMinutes()
    {
        Assert.Equal("1.5 s", CoreFrameEventDetector.FormatDuration(1_500_000_000));
        Assert.Equal("2.0 min", CoreFrameEventDetector.FormatDuration(120_000_000_000));
    }
}
