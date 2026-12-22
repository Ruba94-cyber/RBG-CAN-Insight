using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Diagnostics.Obd;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class DtcLifecycleBuilderTests
{
    private const uint Req0 = 0x7E0, Resp0 = 0x7E8, Req1 = 0x7E1, Resp1 = 0x7E9;
    private static readonly byte[] ReadAll = [0x19, 0x02, 0xFF];
    private static readonly byte[] ClearAll = [0x14, 0xFF, 0xFF, 0xFF];

    private static byte[] Report(byte status, int code = 0x123456) =>
        [0x59, 0x02, 0xFF, (byte)(code >> 16), (byte)(code >> 8), (byte)code, status];

    private static TraceBuilder Read(TraceBuilder b, uint req, uint resp, byte status, int code = 0x123456) =>
        b.UdsExchange(req, resp, ReadAll, Report(status, code)).Advance(200);

    private static DtcStoryReport UdsStories(TraceBuilder b)
    {
        var transactions = UdsTransactionAnalyzer.Analyze(b.ToFrames());
        return DtcLifecycleBuilder.Build(DtcObservationSources.FromUds(transactions));
    }

    // ------------------------------------------------------------------------------------------ UDS end to end

    [Fact]
    public void StatusBitChanges_BecomeStepsWithNamedBits()
    {
        var b = new TraceBuilder().At(1);
        Read(b, Req0, Resp0, 0x09);
        Read(b, Req0, Resp0, 0x08);
        var story = Assert.Single(UdsStories(b).Stories);
        Assert.Equal(DtcStoryStepKind.FirstSeen, story.Steps[0].Kind);
        var change = Assert.Single(story.Steps, s => s.Kind == DtcStoryStepKind.StatusChanged);
        Assert.Contains("cleared: testFailed", change.Text);
        Assert.Equal<byte?>(0x08, story.LastStatus);
        Assert.Equal(0x123456, story.Code);
    }

    [Fact]
    public void UnchangedStatus_AddsNoStep()
    {
        var b = new TraceBuilder().At(1);
        for (var i = 0; i < 4; i++) Read(b, Req0, Resp0, 0x09);
        Assert.Single(Assert.Single(UdsStories(b).Stories).Steps);
    }

    [Fact]
    public void AcknowledgedClear_ThenReportAgain_IsAReappearance()
    {
        var b = new TraceBuilder().At(1);
        Read(b, Req0, Resp0, 0x09);
        b.UdsExchange(Req0, Resp0, ClearAll, [0x54]).Advance(200);
        Read(b, Req0, Resp0, 0x09);
        var story = Assert.Single(UdsStories(b).Stories);
        Assert.Equal([DtcStoryStepKind.FirstSeen, DtcStoryStepKind.Cleared, DtcStoryStepKind.Reappeared],
            story.Steps.Select(s => s.Kind));
        Assert.Equal(1, story.ClearCount);
        Assert.Equal(1, story.ReappearCount);
        Assert.True(story.ReappearedAfterClear);
        Assert.False(story.ClearResultUnknown);
    }

    [Fact]
    public void ClearThenOnlyNotCompletedBits_IsNotAReappearance()
    {
        var b = new TraceBuilder().At(1);
        Read(b, Req0, Resp0, 0x09);
        b.UdsExchange(Req0, Resp0, ClearAll, [0x54]).Advance(200);
        Read(b, Req0, Resp0, 0x50);
        var story = Assert.Single(UdsStories(b).Stories);
        Assert.Equal(0, story.ReappearCount);
        Assert.Contains(story.Steps, s => s.Kind == DtcStoryStepKind.Reported);
    }

    [Fact]
    public void ClearWithoutResponse_IsFlaggedUnknownAndNotCounted()
    {
        var b = new TraceBuilder().At(1);
        Read(b, Req0, Resp0, 0x09);
        b.UdsExchange(Req0, Resp0, ClearAll, null).Advance(200);
        var story = Assert.Single(UdsStories(b).Stories);
        Assert.True(story.ClearResultUnknown);
        Assert.Equal(0, story.ClearCount);
        var step = Assert.Single(story.Steps, s => s.Kind == DtcStoryStepKind.ClearUnconfirmed);
        Assert.Contains("result unknown", step.Text);
    }

    [Fact]
    public void RejectedClear_IsUnconfirmedWithTheNrc()
    {
        var b = new TraceBuilder().At(1);
        Read(b, Req0, Resp0, 0x09);
        b.UdsNegative(Req0, Resp0, ClearAll, 0x22).Advance(200);
        var story = Assert.Single(UdsStories(b).Stories);
        Assert.Equal(0, story.ClearCount);
        var step = Assert.Single(story.Steps, s => s.Kind == DtcStoryStepKind.ClearUnconfirmed);
        Assert.Contains("rejected", step.Text);
        Assert.Contains("conditionsNotCorrect", step.Text);
    }

    [Fact]
    public void ClearOfAnotherEcu_DoesNotTouchTheStory()
    {
        var b = new TraceBuilder().At(1);
        Read(b, Req0, Resp0, 0x09);
        Read(b, Req1, Resp1, 0x09);
        b.UdsExchange(Req0, Resp0, ClearAll, [0x54]).Advance(200);
        Read(b, Req0, Resp0, 0x09);
        Read(b, Req1, Resp1, 0x09);
        var report = UdsStories(b);
        Assert.Equal(2, report.Stories.Count);
        var cleared = report.Stories.Single(s => s.Ecu == "ECU 0");
        var other = report.Stories.Single(s => s.Ecu == "ECU 1");
        Assert.Equal(1, cleared.ClearCount);
        Assert.Equal(1, cleared.ReappearCount);
        Assert.Equal(0, other.ClearCount);
        Assert.Equal(0, other.ReappearCount);
        Assert.Single(other.Steps);
    }

    [Fact]
    public void SameDtcNumberOnTwoEcus_GivesTwoStories()
    {
        var b = new TraceBuilder().At(1);
        Read(b, Req0, Resp0, 0x09);
        Read(b, Req1, Resp1, 0x2F);
        var stories = UdsStories(b).Stories;
        Assert.Equal(2, stories.Count);
        Assert.Equal<byte?>(0x09, stories.Single(s => s.Ecu == "ECU 0").LastStatus);
        Assert.Equal<byte?>(0x2F, stories.Single(s => s.Ecu == "ECU 1").LastStatus);
    }

    [Fact]
    public void ClearOfTheExactDtcGroup_OnlyClearsThatDtc()
    {
        var b = new TraceBuilder().At(1);
        b.UdsExchange(Req0, Resp0, ReadAll,
            [0x59, 0x02, 0xFF, 0x12, 0x34, 0x56, 0x09, 0xAA, 0xBB, 0xCC, 0x09]).Advance(200);
        b.UdsExchange(Req0, Resp0, [0x14, 0x12, 0x34, 0x56], [0x54]).Advance(200);
        var stories = UdsStories(b).Stories;
        Assert.Equal(1, stories.Single(s => s.Code == 0x123456).ClearCount);
        Assert.Equal(0, stories.Single(s => s.Code == 0xAABBCC).ClearCount);
    }

    [Fact]
    public void ClearOfAGroupThatMatchesNothing_IsListedAsUnmatched()
    {
        var b = new TraceBuilder().At(1);
        Read(b, Req0, Resp0, 0x09);
        b.UdsExchange(Req0, Resp0, [0x14, 0x00, 0x01, 0x00], [0x54]).Advance(200);
        var report = UdsStories(b);
        Assert.Equal(0, Assert.Single(report.Stories).ClearCount);
        Assert.Single(report.UnmatchedClears);
    }

    [Fact]
    public void FunctionalClear_AppliesToEveryUdsStory()
    {
        var b = new TraceBuilder().At(1);
        Read(b, Req0, Resp0, 0x09);
        Read(b, Req1, Resp1, 0x09);
        b.FunctionalRequest(0x7DF, ClearAll, (Resp0, [0x54]), (Resp1, [0x54])).Advance(200);
        var stories = UdsStories(b).Stories;
        Assert.All(stories, s => Assert.True(s.ClearCount >= 1, s.Summary));
    }

    [Fact]
    public void AnnouncedDtcFormat_DrivesTheCodeText()
    {
        var b = new TraceBuilder().At(1);
        b.UdsExchange(Req0, Resp0, [0x19, 0x01, 0xFF], [0x59, 0x01, 0xFF, 0x00, 0x00, 0x01]).Advance(200);
        Read(b, Req0, Resp0, 0x09, 0x013300);
        var story = Assert.Single(UdsStories(b).Stories);
        Assert.Equal("P0133-00", story.CodeText);
    }

    [Fact]
    public void UnknownFormat_KeepsTheHexNumber()
    {
        var b = new TraceBuilder().At(1);
        Read(b, Req0, Resp0, 0x09, 0x013300);
        Assert.Equal("0x013300", Assert.Single(UdsStories(b).Stories).CodeText);
    }

    [Fact]
    public void SnapshotReads_AreRecordedAsASteps()
    {
        var b = new TraceBuilder().At(1);
        Read(b, Req0, Resp0, 0x09);
        b.UdsExchange(Req0, Resp0, [0x19, 0x04, 0x12, 0x34, 0x56, 0xFF],
            [0x59, 0x04, 0x12, 0x34, 0x56, 0x09, 0x01, 0x00]).Advance(200);
        var story = Assert.Single(UdsStories(b).Stories);
        Assert.NotEmpty(story.Steps);
        Assert.True(story.FrameIndices.Count > 2);
    }

    [Fact]
    public void Story_ExposesAContextWindowAroundTheEvidence()
    {
        var b = new TraceBuilder().At(10);
        Read(b, Req0, Resp0, 0x09);
        var story = Assert.Single(UdsStories(b).Stories);
        Assert.True(story.ContextStartNanoseconds < story.FirstSeenNanoseconds);
        Assert.True(story.ContextEndNanoseconds > story.LastSeenNanoseconds);
        Assert.Contains("ECU 0", story.Summary);
    }

    // ------------------------------------------------------------------------------------------ OBD

    private static byte[] Sf(params byte[] payload)
    {
        var data = new byte[8];
        data[0] = (byte)payload.Length;
        payload.CopyTo(data, 1);
        return data;
    }

    private static TraceBuilder ObdExchange(TraceBuilder b, byte[] request, byte[]? response)
    {
        b.Frame(0x7DF, Sf(request)).Advance(5);
        if (response is not null) b.Frame(0x7E8, Sf(response));
        return b.Advance(200);
    }

    private static DtcStoryReport ObdStories(TraceBuilder b) =>
        DtcLifecycleBuilder.Build(DtcObservationSources.FromObd(ObdDecoder.Decode(b.ToFrames())));

    [Fact]
    public void ObdStoredDtc_ThenModeFourClear_ThenReappearing()
    {
        var b = new TraceBuilder().At(1);
        ObdExchange(b, [0x03], [0x43, 0x01, 0x01, 0x33]);
        ObdExchange(b, [0x04], [0x44]);
        ObdExchange(b, [0x03], [0x43, 0x01, 0x01, 0x33]);
        var story = Assert.Single(ObdStories(b).Stories);
        Assert.Equal("P0133", story.CodeText);
        Assert.Equal(DtcProtocol.Obd, story.Protocol);
        Assert.Equal(1, story.ClearCount);
        Assert.Equal(1, story.ReappearCount);
    }

    [Fact]
    public void ObdModeFourClear_NeverClearsPermanentDtcs()
    {
        var b = new TraceBuilder().At(1);
        ObdExchange(b, [0x0A], [0x4A, 0x01, 0x01, 0x33]);
        ObdExchange(b, [0x04], [0x44]);
        var report = ObdStories(b);
        Assert.Equal(0, Assert.Single(report.Stories).ClearCount);
        Assert.Single(report.UnmatchedClears);
    }

    [Fact]
    public void ObdPendingAndStoredLists_AreTrackedAsOneStoryWithAMemoryNote()
    {
        var b = new TraceBuilder().At(1);
        ObdExchange(b, [0x07], [0x47, 0x01, 0x01, 0x33]);
        ObdExchange(b, [0x03], [0x43, 0x01, 0x01, 0x33]);
        var story = Assert.Single(ObdStories(b).Stories);
        Assert.Contains(story.Steps, s => s.Text.Contains("stored DTCs (mode 03)"));
    }

    [Fact]
    public void ObdClearWithoutAnswer_IsUnknown()
    {
        var b = new TraceBuilder().At(1);
        ObdExchange(b, [0x03], [0x43, 0x01, 0x01, 0x33]);
        ObdExchange(b, [0x04], null);
        var story = Assert.Single(ObdStories(b).Stories);
        Assert.True(story.ClearResultUnknown);
        Assert.Equal(0, story.ClearCount);
    }

    [Fact]
    public void ObdNegativeClear_IsRejected()
    {
        var b = new TraceBuilder().At(1);
        ObdExchange(b, [0x03], [0x43, 0x01, 0x01, 0x33]);
        ObdExchange(b, [0x04], [0x7F, 0x04, 0x22]);
        var story = Assert.Single(ObdStories(b).Stories);
        Assert.Equal(0, story.ClearCount);
        Assert.Contains(story.Steps, s => s.Kind == DtcStoryStepKind.ClearUnconfirmed);
    }

    // ------------------------------------------------------------------------------------------ J1939 and cross protocol

    private static byte[] AckData(byte requester, int pgn) =>
        [0x00, 0xFF, 0xFF, 0xFF, requester, (byte)pgn, (byte)(pgn >> 8), (byte)(pgn >> 16)];

    [Fact]
    public void J1939_ActivateClearDeactivateReactivate_TellsTheWholeStory()
    {
        var b = new TraceBuilder().At(1).Dm1(0x00, 110, 3).Advance(500);
        b.Frame(TraceBuilder.J1939Id(0xEA00, 0xF9, 0x00), [0xD3, 0xFE, 0x00], extended: true).Advance(20);
        b.Frame(TraceBuilder.J1939Id(0xE800, 0x00, 0xF9), AckData(0xF9, 0xFED3), extended: true).Advance(300);
        b.Dm1NoFaults(0x00).Advance(1000);
        b.Dm1(0x00, 110, 3, 2);
        var result = J1939DmLifecycle.Analyze(b.ToFrames());
        var story = Assert.Single(DtcLifecycleBuilder.Build(result.Observations).Stories);
        Assert.Equal(DtcProtocol.J1939, story.Protocol);
        Assert.Equal("SPN 110 FMI 3", story.CodeText);
        Assert.Equal(1, story.ClearCount);
        Assert.Equal(1, story.ReappearCount);
        Assert.Contains(story.Steps, s => s.Kind == DtcStoryStepKind.Cleared);
        Assert.DoesNotContain(story.Steps, s => s.Kind == DtcStoryStepKind.Deactivated); // the acknowledged clear already explains it
    }

    [Fact]
    public void J1939Dm1Lifecycle_WithoutClear_ReactivationIsNotAReappearance()
    {
        var b = new TraceBuilder().At(1).Dm1(0x00, 110, 3).Advance(1000).Dm1NoFaults(0x00).Advance(1000).Dm1(0x00, 110, 3);
        var story = Assert.Single(DtcLifecycleBuilder.Build(J1939DmLifecycle.Analyze(b.ToFrames()).Observations).Stories);
        Assert.Equal(0, story.ReappearCount);
        Assert.Contains(story.Steps, s => s.Kind == DtcStoryStepKind.Active);
    }

    [Fact]
    public void UdsAndObdAndJ1939_WithTheSameNumericCode_NeverMix()
    {
        var uds = new DtcObservation(1, DtcProtocol.Uds, "ECU 0", DtcObservationKind.Reported, 0x1234, "0x001234", 0x09, "", [0]);
        var obd = new DtcObservation(2, DtcProtocol.Obd, "ECU 0", DtcObservationKind.Reported, 0x1234, "P1234", null, "", [1]);
        var j = new DtcObservation(3, DtcProtocol.J1939, "ECU 0", DtcObservationKind.Active, 0x1234, "SPN 145 FMI 20", null, "", [2]);
        Assert.Equal(3, DtcLifecycleBuilder.Build([uds, obd, j]).Stories.Count);
    }

    // ------------------------------------------------------------------------------------------ builder rules

    private static DtcObservation Obs(long t, DtcObservationKind kind, int code = 1, byte? status = null,
        string ecu = "ECU 0", DtcProtocol protocol = DtcProtocol.Uds, int frame = 0) =>
        new(t, protocol, ecu, kind, code, $"0x{code:X6}", status, "", [frame]);

    [Fact]
    public void Input_Order_DoesNotMatter()
    {
        var items = new[]
        {
            Obs(10, DtcObservationKind.Reported, status: 0x09),
            Obs(20, DtcObservationKind.ClearAcknowledged, code: 0xFFFFFF, frame: 1),
            Obs(30, DtcObservationKind.Reported, status: 0x09, frame: 2)
        };
        var forward = DtcLifecycleBuilder.Build(items);
        var backward = DtcLifecycleBuilder.Build(items.Reverse());
        Assert.Equal(forward.Stories.Select(s => s.Summary), backward.Stories.Select(s => s.Summary));
        Assert.Equal(1, forward.Stories[0].ReappearCount);
    }

    [Fact]
    public void NoObservations_NoStories()
    {
        Assert.Empty(DtcLifecycleBuilder.Build([]).Stories);
        Assert.Empty(DtcStoryReport.Empty.Stories);
    }

    [Fact]
    public void InactiveForAnUnknownDtc_CreatesNoStory() =>
        Assert.Empty(DtcLifecycleBuilder.Build([Obs(1, DtcObservationKind.Inactive, protocol: DtcProtocol.J1939)]).Stories);

    [Fact]
    public void ClearBeforeAnyReport_IsUnmatched()
    {
        var report = DtcLifecycleBuilder.Build([Obs(1, DtcObservationKind.ClearAcknowledged, code: 0xFFFFFF)]);
        Assert.Empty(report.Stories);
        Assert.Single(report.UnmatchedClears);
    }

    [Fact]
    public void StatusChangeDescription_NamesSetAndClearedBits()
    {
        var text = DtcLifecycleBuilder.DescribeStatusChange(0x01, 0x08);
        Assert.Contains("0x01 -> 0x08", text);
        Assert.Contains("set: confirmedDTC", text);
        Assert.Contains("cleared: testFailed", text);
        Assert.Contains("0x08 -> 0x08", DtcLifecycleBuilder.DescribeStatusChange(0x08, 0x08));
    }

    [Fact]
    public void Cancellation_IsHonoured()
    {
        var many = Enumerable.Range(0, 5000).Select(i => Obs(i, DtcObservationKind.Reported, code: i % 7, status: 0x09)).ToArray();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => DtcLifecycleBuilder.Build(many, cts.Token));
    }

    [Fact]
    public void LargeInput_StaysDeterministic()
    {
        var many = Enumerable.Range(0, 3000).Select(i =>
            Obs(i * 10L, i % 50 == 49 ? DtcObservationKind.ClearAcknowledged : DtcObservationKind.Reported,
                code: i % 50 == 49 ? 0xFFFFFF : i % 7, status: (byte)(i % 2 == 0 ? 0x09 : 0x08), frame: i % 100)).ToArray();
        var a = DtcLifecycleBuilder.Build(many);
        var b = DtcLifecycleBuilder.Build(many);
        Assert.Equal(a.Stories.Select(s => s.Summary), b.Stories.Select(s => s.Summary));
        Assert.Equal(7, a.Stories.Count);
    }

    // ------------------------------------------------------------------------------------------ detector

    private static IReadOnlyList<VehicleEvent> Detect(IReadOnlyList<CanFrame> frames) =>
        new DtcStoryDetector().Detect(
            new VehicleEventContext(frames, Events.EventScenarios.Conversations(frames)), CancellationToken.None).ToArray();

    [Fact]
    public void Detector_EmitsClearAndReappearEventsWithEvidence()
    {
        var b = new TraceBuilder().At(1);
        Read(b, Req0, Resp0, 0x09);
        Read(b, Req0, Resp0, 0x08);
        b.UdsExchange(Req0, Resp0, ClearAll, [0x54]).Advance(200);
        Read(b, Req0, Resp0, 0x09);
        var frames = b.ToFrames();
        var events = Detect(frames);
        Assert.Empty(VehicleEventValidator.Validate(events, frames.Count));
        Assert.Contains(events, e => e.KindId == "dtc.story.status-changed");
        Assert.Contains(events, e => e.KindId == "dtc.story.cleared" && e.Description.Contains("0x123456"));
        var reappeared = Assert.Single(events, e => e.KindId == "dtc.story.reappeared");
        Assert.Equal(VehicleEventSeverity.Warning, reappeared.Severity);
        Assert.Equal("ECU 0", reappeared.Source);
        Assert.All(events, e => Assert.Equal(VehicleEventCategory.Dtc, e.Category));
    }

    [Fact]
    public void Detector_FlagsAClearThatCannotBeConfirmed()
    {
        var b = new TraceBuilder().At(1);
        Read(b, Req0, Resp0, 0x09);
        b.UdsExchange(Req0, Resp0, ClearAll, null).Advance(200);
        var frames = b.ToFrames();
        var e = Assert.Single(Detect(frames), x => x.KindId == "dtc.story.clear-unconfirmed");
        Assert.Contains("result unknown", e.Description);
    }

    [Fact]
    public void Detector_DoesNotRepeatJ1939Events()
    {
        var b = new TraceBuilder().At(1).Dm1(0x00, 110, 3).Advance(1000).Dm1NoFaults(0x00);
        Assert.Empty(Detect(b.ToFrames()));
    }

    [Fact]
    public void Detector_QuietOnTrafficWithoutDtcs()
    {
        var b = new TraceBuilder().At(1).Periodic(0x100, [1, 2, 3], 20, 10);
        b.UdsExchange(Req0, Resp0, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41]);
        Assert.Empty(Detect(b.ToFrames()));
    }

    [Fact]
    public void Detector_IsRegisteredAndWorksInTheDefaultPipeline()
    {
        var stage = VehicleEventDetectorRegistry.Default.Stages.Single(s => s.Slot.Id == VehicleEventSlots.DtcStory);
        Assert.IsType<DtcStoryDetector>(stage.Detector);
        var b = new TraceBuilder().At(1);
        Read(b, Req0, Resp0, 0x09);
        b.UdsExchange(Req0, Resp0, ClearAll, [0x54]).Advance(200);
        Read(b, Req0, Resp0, 0x09);
        var frames = b.ToFrames();
        var run = VehicleEventPipeline.Default.RunDetailed(
            new VehicleEventContext(frames, Events.EventScenarios.Conversations(frames)));
        Assert.Empty(run.Failures);
        Assert.Contains(run.Events, e => e.KindId == "dtc.story.reappeared");
    }

    [Fact]
    public void Detector_CoversObdTraffic()
    {
        var b = new TraceBuilder().At(1);
        ObdExchange(b, [0x03], [0x43, 0x01, 0x01, 0x33]);
        ObdExchange(b, [0x04], [0x44]);
        ObdExchange(b, [0x03], [0x43, 0x01, 0x01, 0x33]);
        var frames = b.ToFrames();
        var events = Detect(frames);
        Assert.Contains(events, e => e.KindId == "dtc.story.cleared" && e.Description.Contains("P0133"));
        Assert.Contains(events, e => e.KindId == "dtc.story.reappeared");
        Assert.Empty(VehicleEventValidator.Validate(events, frames.Count));
    }

    [Fact]
    public void Detector_IsDeterministic()
    {
        var b = new TraceBuilder().At(1);
        Read(b, Req0, Resp0, 0x09);
        b.UdsExchange(Req0, Resp0, ClearAll, [0x54]).Advance(200);
        Read(b, Req0, Resp0, 0x09);
        var frames = b.ToFrames();
        Assert.Equal(Detect(frames), Detect(frames));
    }

    [Fact]
    public void FunctionalGroupClear_IsPossiblyCovering_NotACertainClear()
    {
        var report = DtcLifecycleBuilder.Build(
        [
            Obs(1, DtcObservationKind.Reported, code: 0x012345, status: 0x09),
            Obs(2, DtcObservationKind.ClearAcknowledged, code: 0xFFFF33)
        ]);
        var story = Assert.Single(report.Stories);
        Assert.Equal(0, story.ClearCount);
        Assert.True(story.ClearResultUnknown);
        Assert.Contains(story.Steps, st => st.Kind == DtcStoryStepKind.ClearUnconfirmed &&
                                           st.Text.Contains("possibly", StringComparison.Ordinal));
    }

    [Fact]
    public void SafetyGroupClear_IsPossiblyCovering()
    {
        var report = DtcLifecycleBuilder.Build(
        [
            Obs(1, DtcObservationKind.Reported, code: 0x012345, status: 0x09),
            Obs(2, DtcObservationKind.ClearAcknowledged, code: 0xFFFFD0)
        ]);
        Assert.Equal(0, Assert.Single(report.Stories).ClearCount);
        Assert.Empty(report.UnmatchedClears);
    }

    [Fact]
    public void HighByteGroupClear_CoversOnlyDtcsWithSameHighByte()
    {
        var report = DtcLifecycleBuilder.Build(
        [
            Obs(1, DtcObservationKind.Reported, code: 0x012345, status: 0x09),
            Obs(1, DtcObservationKind.Reported, code: 0x022345, status: 0x09),
            Obs(2, DtcObservationKind.ClearAcknowledged, code: 0x010000)
        ]);
        var same = report.Stories.Single(st => st.Code == 0x012345);
        var other = report.Stories.Single(st => st.Code == 0x022345);
        Assert.True(same.ClearResultUnknown);
        Assert.False(other.ClearResultUnknown);
        Assert.Equal(0, other.ClearCount);
    }
}

public sealed class DiagnosticInsightDtcStoryTests
{
    [Fact]
    public void Snapshot_ExposesTheUdsDtcStories()
    {
        var b = new TraceBuilder().At(1);
        b.UdsExchange(0x7E0, 0x7E8, [0x19, 0x02, 0xFF], [0x59, 0x02, 0xFF, 0x12, 0x34, 0x56, 0x09]).Advance(100);
        b.UdsExchange(0x7E0, 0x7E8, [0x14, 0xFF, 0xFF, 0xFF], [0x54]);
        var frames = b.ToFrames();
        var snapshot = DiagnosticInsightAnalyzer.Analyze(UdsTransactionAnalyzer.Analyze(frames), [], frames);
        var story = Assert.Single(snapshot.DtcStories.Stories);
        Assert.Equal(1, story.ClearCount);
    }

    [Fact]
    public void EmptySnapshot_HasNoStories() =>
        Assert.Empty(DiagnosticInsightSnapshot.Empty.DtcStories.Stories);

}
