using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.R3.B6;

public sealed class J1939DmUiRowTests
{
    [Fact]
    public void DtcStoryRowShowsTheDmLabelOfJ1939Stories()
    {
        var b = new TraceBuilder().At(1);
        var data = new byte[] { 0x00, 0xFF, 110, 0, 3, 4, 0xFF, 0xFF };
        b.Frame(TraceBuilder.J1939Id(0xFECA, 0x00), data, extended: true).Advance(1000);
        b.Frame(TraceBuilder.J1939Id(0xFECA, 0x00), data, extended: true).Advance(1000);
        var lifecycle = J1939DmLifecycle.Analyze(b.ToFrames());
        var story = Assert.Single(DtcLifecycleBuilder.Build(lifecycle.Observations).Stories);
        var row = new DtcStoryRow(story);
        Assert.Equal("DM1", row.DmLabel);
        Assert.Equal("J1939", row.Protocol);
    }

    [Fact]
    public void NonJ1939StoriesHaveNoDmLabel()
    {
        var story = new DtcStory(DtcProtocol.Uds, "ECU", 1, "P0001", 0, 1, [], 0, 0, false, null) { Memory = "stored" };
        Assert.Equal("", new DtcStoryRow(story).DmLabel);
    }

    [Fact]
    public void EventsSearchFindsFreezeFrameEventsByKindId()
    {
        VehicleEvent E(string kind, string text) => new(1_000, kind, VehicleEventCategory.Dtc, VehicleEventSeverity.Info, text, [0]);
        var list = new VehicleEventList();
        list.SetEvents([E("dtc.j1939.freeze-frame", "DM4 freeze frame stored"), E("dtc.j1939.activated", "DM1 active")]);
        list.SetFilter(0, 0, "freeze-frame");
        var only = Assert.Single(list.Visible);
        Assert.Equal("dtc.j1939.freeze-frame", only.KindText);
    }
}
