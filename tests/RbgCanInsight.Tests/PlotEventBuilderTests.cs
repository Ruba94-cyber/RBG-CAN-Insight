using RbgCanInsight.Analysis;
using RbgCanInsight.Correlation;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class PlotEventBuilderTests
{
    private static CanFrame Std(uint id, byte[] data, long ms) => new(0, id, data, ms * 1_000_000, CanFrameFlags.None);
    private static CanFrame Ext(uint id, byte[] data, long ms) => new(0, id, data, ms * 1_000_000, CanFrameFlags.Extended);
    private static CanFrame Err(long ms, int channel = 0) =>
        new(channel, 0, ReadOnlySpan<byte>.Empty, ms * 1_000_000, CanFrameFlags.Error);

    private static IReadOnlyList<PlotEvent> Events(IReadOnlyList<CanFrame> frames,
        IReadOnlyList<PlotMarkerInfo>? markers = null, long gap = PlotEventBuilder.DefaultGapThresholdNanoseconds)
    {
        var conversations = DiagnosticConversationBuilder.Build(frames, UdsTransactionAnalyzer.Analyze(frames));
        return PlotEventBuilder.Build(frames, conversations, markers, gap);
    }

    // SPN 110, FMI 3; MIL on.
    private static readonly byte[] Dm1OneDtc = [0x40, 0xFF, 0x6E, 0x00, 0x03, 0x01, 0xFF, 0xFF];
    private static readonly byte[] Dm1NoDtc = [0x00, 0xFF, 0x00, 0x00, 0x00, 0x00, 0xFF, 0xFF];

    // ---------------------------------------------------------------- empty / degenerate

    [Fact]
    public void EmptyInputs_GiveNoEvents() => Assert.Empty(PlotEventBuilder.Build([], []));

    [Fact]
    public void Null_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => PlotEventBuilder.Build(null!, []));
        Assert.Throws<ArgumentNullException>(() => PlotEventBuilder.Build([], null!));
    }

    [Fact]
    public void OrdinaryTrafficWithoutDiagnostics_HasNoEvents()
    {
        var frames = Enumerable.Range(0, 50).Select(i => Std(0x100, [1, 2, 3, 4, 5, 6, 7, 8], i * 10L)).ToArray();
        Assert.Empty(Events(frames));
    }

    [Fact]
    public void Cancellation_IsObserved()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            PlotEventBuilder.Build([Err(0)], [], null, 1, cts.Token));
    }

    // ---------------------------------------------------------------- error frames

    [Fact]
    public void ErrorFrame_ProducesOneEventWithFrameIndex()
    {
        var frames = new[] { Std(0x100, [1], 0), Err(5, channel: 1), Std(0x100, [1], 10) };
        var e = Assert.Single(Events(frames));
        Assert.Equal(PlotEventKind.ErrorFrame, e.Kind);
        Assert.Equal(1, e.FrameIndex);
        Assert.Equal(5_000_000, e.TimestampNanoseconds);
        Assert.Equal("Error frame on CAN 2", e.Label);
    }

    [Fact]
    public void ManyErrorFrames_AreAllKept()
    {
        var frames = Enumerable.Range(0, 300).Select(i => Err(i)).ToArray();
        var events = Events(frames);
        Assert.Equal(300, events.Count);
        Assert.All(events, e => Assert.Equal(PlotEventKind.ErrorFrame, e.Kind));
    }

    // ---------------------------------------------------------------- UDS

    [Fact]
    public void UdsPositive_RequestThenResponse()
    {
        var frames = new[]
        {
            Std(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x05, 0x62, 0xF1, 0x90, 0x41, 0x42, 0, 0], 5)
        };
        var events = Events(frames);
        Assert.Equal([PlotEventKind.UdsRequest, PlotEventKind.UdsResponse], events.Select(e => e.Kind).ToArray());
        Assert.Equal(0, events[0].FrameIndex);
        Assert.Equal(1, events[1].FrameIndex);
        Assert.Equal(0, events[0].TimestampNanoseconds);
        Assert.Equal(5_000_000, events[1].TimestampNanoseconds);
        Assert.StartsWith("Request: ", events[0].Label);
        Assert.StartsWith("Response: ", events[1].Label);
    }

    [Fact]
    public void UdsNegative_ProducesNrcEventWithCodeAndName()
    {
        var frames = new[]
        {
            Std(0x7E0, [0x04, 0x31, 0x01, 0xFF, 0x00, 0, 0, 0], 0),
            Std(0x7E8, [0x03, 0x7F, 0x31, 0x31, 0, 0, 0, 0], 5)
        };
        var events = Events(frames);
        Assert.Equal([PlotEventKind.UdsRequest, PlotEventKind.Nrc], events.Select(e => e.Kind).ToArray());
        Assert.Contains("NRC 0x31", events[1].Label);
        Assert.Contains("requestOutOfRange", events[1].Label);
        Assert.Equal(1, events[1].FrameIndex);
    }

    [Fact]
    public void UdsUnanswered_HasRequestOnly()
    {
        var events = Events([Std(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0)]);
        var e = Assert.Single(events);
        Assert.Equal(PlotEventKind.UdsRequest, e.Kind);
    }

    [Fact]
    public void UdsResponsePending_ThenPositive_ProducesOneResponse()
    {
        var frames = new[]
        {
            Std(0x7E0, [0x04, 0x31, 0x01, 0xFF, 0x00, 0, 0, 0], 0),
            Std(0x7E8, [0x03, 0x7F, 0x31, 0x78, 0, 0, 0, 0], 10),
            Std(0x7E8, [0x03, 0x7F, 0x31, 0x78, 0, 0, 0, 0], 1000),
            Std(0x7E8, [0x05, 0x71, 0x01, 0xFF, 0x00, 0x00, 0, 0], 2000)
        };
        var events = Events(frames).Where(e => e.Kind != PlotEventKind.Gap).ToArray();
        Assert.Equal([PlotEventKind.UdsRequest, PlotEventKind.UdsResponse], events.Select(e => e.Kind).ToArray());
        Assert.Equal(3, events[1].FrameIndex);
        Assert.Equal(2_000_000_000, events[1].TimestampNanoseconds);
    }

    [Fact]
    public void UdsMultiFrameResponse_PlacesResponseOnLastFrame()
    {
        var frames = new[]
        {
            Std(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x10, 0x14, 0x62, 0xF1, 0x90, 0x44, 0x45, 0x4D], 5),
            Std(0x7E0, [0x30, 0x00, 0x00, 0, 0, 0, 0, 0], 6),
            Std(0x7E8, [0x21, 0x4F, 0x56, 0x49, 0x4E, 0x30, 0x30, 0x30], 8),
            Std(0x7E8, [0x22, 0x30, 0x30, 0x30, 0x30, 0x30, 0x31, 0xAA], 10)
        };
        var events = Events(frames);
        Assert.Equal(2, events.Count);
        Assert.Equal(0, events[0].FrameIndex);
        Assert.Equal(PlotEventKind.UdsResponse, events[1].Kind);
        Assert.Equal(4, events[1].FrameIndex);
        Assert.Equal(10_000_000, events[1].TimestampNanoseconds);
    }

    [Fact]
    public void UdsMalformedTransport_DoesNotEmitAResponse()
    {
        var frames = new[]
        {
            Std(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x10, 0x14, 0x62, 0xF1, 0x90, 0x44, 0x45, 0x4D], 5),
            Std(0x7E8, [0x23, 0x4F, 0x56, 0x49, 0x4E, 0x30, 0x30, 0x30], 8)
        };
        var events = Events(frames);
        Assert.DoesNotContain(events, e => e.Kind == PlotEventKind.UdsResponse);
        Assert.DoesNotContain(events, e => e.Kind == PlotEventKind.Nrc);
    }

    [Fact]
    public void UdsOrphanNegative_ProducesNrcWithoutRequest()
    {
        var events = Events([Std(0x7E8, [0x03, 0x7F, 0x22, 0x31, 0, 0, 0, 0], 3)]);
        var e = Assert.Single(events);
        Assert.Equal(PlotEventKind.Nrc, e.Kind);
        Assert.Equal(0, e.FrameIndex);
        Assert.Contains("NRC 0x31", e.Label);
        Assert.Contains("requestOutOfRange", e.Label);
        Assert.Contains("no request seen", e.Label);
        Assert.DoesNotContain(")", e.Label.Replace("(no request seen)", ""));
    }

    [Fact]
    public void UdsOrphanPositive_ProducesLabelledResponseOnly()
    {
        var e = Assert.Single(Events([Std(0x7E8, [0x05, 0x62, 0xF1, 0x90, 0x41, 0x42, 0, 0], 0)]));
        Assert.Equal(PlotEventKind.UdsResponse, e.Kind);
        Assert.Contains("no request seen", e.Label);
    }

    [Fact]
    public void UdsReadDtcWithCodes_ProducesDtcInsteadOfPlainResponse()
    {
        var frames = new[]
        {
            Std(0x7E0, [0x03, 0x19, 0x02, 0xFF, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x07, 0x59, 0x02, 0xFF, 0x12, 0x34, 0x56, 0x09], 5)
        };
        var events = Events(frames);
        Assert.Equal([PlotEventKind.UdsRequest, PlotEventKind.Dtc], events.Select(e => e.Kind).ToArray());
        Assert.Contains("1 DTC(s)", events[1].Label);
    }

    [Fact]
    public void UdsReadDtcMultiFrame_CountsAllDtcs()
    {
        var frames = new[]
        {
            Std(0x7E0, [0x03, 0x19, 0x02, 0xFF, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x10, 0x0B, 0x59, 0x02, 0xFF, 0x12, 0x34, 0x56], 5),
            Std(0x7E0, [0x30, 0x00, 0x00, 0, 0, 0, 0, 0], 6),
            Std(0x7E8, [0x21, 0x09, 0x12, 0x34, 0x57, 0x08, 0xAA, 0xAA], 8)
        };
        var events = Events(frames);
        var dtc = Assert.Single(events, e => e.Kind == PlotEventKind.Dtc);
        Assert.Contains("2 DTC(s)", dtc.Label);
        Assert.Equal(3, dtc.FrameIndex);
    }

    [Fact]
    public void UdsReadDtcWithNoCodes_IsPlainResponse()
    {
        var frames = new[]
        {
            Std(0x7E0, [0x03, 0x19, 0x02, 0xFF, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x03, 0x59, 0x02, 0xFF, 0, 0, 0, 0], 5)
        };
        var events = Events(frames);
        Assert.DoesNotContain(events, e => e.Kind == PlotEventKind.Dtc);
        Assert.Contains(events, e => e.Kind == PlotEventKind.UdsResponse);
    }

    // ---------------------------------------------------------------- OBD

    [Fact]
    public void ObdPositive_RequestAndResponse()
    {
        var frames = new[]
        {
            Std(0x7DF, [0x02, 0x01, 0x0C, 0, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x04, 0x41, 0x0C, 0x1A, 0xF8, 0, 0, 0], 5)
        };
        var events = Events(frames);
        Assert.Equal([PlotEventKind.UdsRequest, PlotEventKind.UdsResponse], events.Select(e => e.Kind).ToArray());
        Assert.Equal(1, events[1].FrameIndex);
        Assert.Equal(5_000_000, events[1].TimestampNanoseconds);
    }

    [Fact]
    public void ObdNegative_ProducesNrc()
    {
        var frames = new[]
        {
            Std(0x7E0, [0x02, 0x01, 0xFF, 0, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x03, 0x7F, 0x01, 0x12, 0, 0, 0, 0], 5)
        };
        var events = Events(frames);
        Assert.Equal([PlotEventKind.UdsRequest, PlotEventKind.Nrc], events.Select(e => e.Kind).ToArray());
        Assert.Contains("NRC 0x12", events[1].Label);
    }

    [Fact]
    public void ObdStoredDtcs_ProducesDtc()
    {
        var frames = new[]
        {
            Std(0x7DF, [0x01, 0x03, 0, 0, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x04, 0x43, 0x01, 0x01, 0x33, 0, 0, 0], 5)
        };
        var events = Events(frames);
        Assert.Contains(events, e => e.Kind == PlotEventKind.Dtc);
    }

    // ---------------------------------------------------------------- J1939

    [Fact]
    public void J1939Dm1WithDtc_ProducesDtcEvent()
    {
        var e = Assert.Single(Events([Ext(0x18FECA00, Dm1OneDtc, 20)]));
        Assert.Equal(PlotEventKind.Dtc, e.Kind);
        Assert.Equal(0, e.FrameIndex);
        Assert.Contains("DM1", e.Label);
        Assert.Contains("1 DTC(s)", e.Label);
        Assert.Contains("SA 0x00", e.Label);
    }

    [Fact]
    public void J1939Dm1WithoutDtc_ProducesNoEvent() =>
        Assert.Empty(Events([Ext(0x18FECA00, Dm1NoDtc, 20)]));

    [Fact]
    public void J1939RepeatedIdenticalDm1_IsOneEvent()
    {
        var frames = Enumerable.Range(0, 5).Select(i => Ext(0x18FECA00, Dm1OneDtc, i * 100L)).ToArray();
        Assert.Single(Events(frames), e => e.Kind == PlotEventKind.Dtc);
    }

    // ---------------------------------------------------------------- gaps

    [Fact]
    public void Gap_IsReportedOnlyAboveThreshold()
    {
        var frames = new[] { Std(0x100, [1], 0), Std(0x100, [1], 500), Std(0x100, [1], 2600), Std(0x100, [1], 2700) };
        var e = Assert.Single(Events(frames));
        Assert.Equal(PlotEventKind.Gap, e.Kind);
        Assert.Equal(500_000_000, e.TimestampNanoseconds);
        Assert.Equal(2, e.FrameIndex);
        Assert.Equal("No frames for 2.1 s", e.Label);
    }

    [Fact]
    public void Gap_ExactlyAtThreshold_IsNotAGap()
    {
        var frames = new[] { Std(0x100, [1], 0), Std(0x100, [1], 1000) };
        Assert.Empty(Events(frames));
    }

    [Fact]
    public void Gap_Disabled_WithZeroThreshold()
    {
        var frames = new[] { Std(0x100, [1], 0), Std(0x100, [1], 60_000) };
        Assert.Empty(Events(frames, gap: 0));
    }

    [Fact]
    public void Gap_LongSilence_IsShownInMinutes()
    {
        var frames = new[] { Std(0x100, [1], 0), Std(0x100, [1], 90_000) };
        Assert.Equal("No frames for 1.5 min", Assert.Single(Events(frames)).Label);
    }

    [Fact]
    public void Gap_SlowCadenceTrace_DoesNotReportAGapPerFrame()
    {
        // One frame every 2 s for a minute: every inter-frame time is above 1 s but it is the normal rhythm.
        var frames = Enumerable.Range(0, 30).Select(i => Std(0x100, [1], i * 2000L)).ToArray();
        Assert.Empty(Events(frames));
    }

    [Fact]
    public void Gap_SlowCadenceTrace_StillReportsARealPause()
    {
        var frames = Enumerable.Range(0, 30).Select(i => Std(0x100, [1], i * 2000L))
            .Append(Std(0x100, [1], 29 * 2000L + 60_000)).ToArray();
        var e = Assert.Single(Events(frames));
        Assert.Equal(PlotEventKind.Gap, e.Kind);
    }

    [Fact]
    public void Gap_FastTrace_KeepsTheOneSecondFloor()
    {
        var frames = Enumerable.Range(0, 100).Select(i => Std(0x100, [1], i * 10L))
            .Append(Std(0x100, [1], 990 + 1500)).ToArray();
        Assert.Equal(PlotEventKind.Gap, Assert.Single(Events(frames)).Kind);
    }

    [Fact]
    public void EffectiveGapThreshold_UsesThreeTimesTheMedianAboveTheFloor()
    {
        var slow = Enumerable.Range(0, 10).Select(i => Std(0x100, [1], i * 4000L)).ToArray();
        Assert.Equal(12_000_000_000L, PlotEventBuilder.EffectiveGapThreshold(slow, 1_000_000_000L));
        var fast = Enumerable.Range(0, 10).Select(i => Std(0x100, [1], i * 10L)).ToArray();
        Assert.Equal(1_000_000_000L, PlotEventBuilder.EffectiveGapThreshold(fast, 1_000_000_000L));
    }

    [Fact]
    public void Gap_OutOfOrderTimestamps_AreIgnored()
    {
        var frames = new[] { Std(0x100, [1], 5000), Std(0x100, [1], 0) };
        Assert.Empty(Events(frames));
    }

    // ---------------------------------------------------------------- markers

    [Fact]
    public void Markers_BecomeMarkerEvents()
    {
        var events = Events([Std(0x100, [1], 0)], [new PlotMarkerInfo(7_000_000, "check this", 0)]);
        var e = Assert.Single(events);
        Assert.Equal(PlotEventKind.Marker, e.Kind);
        Assert.Equal("check this", e.Label);
        Assert.Equal(7_000_000, e.TimestampNanoseconds);
    }

    [Fact]
    public void Marker_WithoutText_GetsDefaultLabel()
    {
        var e = Assert.Single(Events([], [new PlotMarkerInfo(1, "  ", 3)]));
        Assert.Equal("Bookmark", e.Label);
        Assert.Equal(3, e.FrameIndex);
    }

    // ---------------------------------------------------------------- ordering

    [Fact]
    public void Events_AreSortedByTime()
    {
        var frames = new List<CanFrame>
        {
            Std(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 100),
            Std(0x7E8, [0x05, 0x62, 0xF1, 0x90, 0x41, 0x42, 0, 0], 105),
            Err(50),
            Err(200),
            Ext(0x18FECA00, Dm1OneDtc, 150)
        };
        frames.Sort((a, b) => a.TimestampNanoseconds.CompareTo(b.TimestampNanoseconds));
        var events = Events(frames, [new PlotMarkerInfo(1_000_000, "early", 0)]);
        Assert.Equal(events.OrderBy(e => e.TimestampNanoseconds).Select(e => e.TimestampNanoseconds),
            events.Select(e => e.TimestampNanoseconds));
        Assert.Equal(PlotEventKind.Marker, events[0].Kind);
    }

    [Fact]
    public void SameTimestamp_OrdersByKindThenFrame()
    {
        var events = PlotEventBuilder.Build([], [], [
            new PlotMarkerInfo(10, "b", 5), new PlotMarkerInfo(10, "a", 2)]);
        Assert.Equal([2, 5], events.Select(e => e.FrameIndex).ToArray());
    }

    [Fact]
    public void LargeMixedTrace_StaysSortedAndBounded()
    {
        var frames = new List<CanFrame>();
        for (var i = 0; i < 20_000; i++)
            frames.Add(i % 100 == 0 ? Err(i) : Std(0x100, [1, 2], i));
        var events = Events(frames);
        Assert.Equal(200, events.Count);
        for (var i = 1; i < events.Count; i++)
            Assert.True(events[i - 1].TimestampNanoseconds <= events[i].TimestampNanoseconds);
    }

    // ---------------------------------------------------------------- style

    [Fact]
    public void EveryKind_HasDistinctGlyphAndColour()
    {
        var kinds = Enum.GetValues<PlotEventKind>();
        Assert.Equal(kinds.Length, kinds.Select(PlotEventStyle.Glyph).Distinct().Count());
        Assert.DoesNotContain("?", kinds.Select(PlotEventStyle.Glyph));
        Assert.All(kinds, k => Assert.Matches("^[0-9A-F]{6}$", PlotEventStyle.ColorHex(k)));
    }

    [Fact]
    public void LegendAndEventStyle_StayInSync()
    {
        foreach (var kind in Enum.GetValues<PlotEventKind>())
        {
            var entry = Assert.Single(PlotLegendEntries.All, e => e.Title == PlotEventStyle.Name(kind));
            Assert.Equal(PlotEventStyle.Glyph(kind), entry.Symbol);
        }
    }

    [Fact]
    public void Priority_RanksNrcAboveRequests()
    {
        Assert.True(PlotEventStyle.Priority(PlotEventKind.Nrc) > PlotEventStyle.Priority(PlotEventKind.UdsRequest));
        Assert.True(PlotEventStyle.Priority(PlotEventKind.ErrorFrame) > PlotEventStyle.Priority(PlotEventKind.Gap));
    }
}
