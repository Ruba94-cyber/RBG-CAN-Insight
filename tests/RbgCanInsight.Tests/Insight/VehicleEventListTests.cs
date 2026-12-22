using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Insight;
using Xunit;

namespace RbgCanInsight.Tests.Insight;

public sealed class VehicleEventListTests
{
    private static VehicleEvent Ev(long ms, VehicleEventCategory category, VehicleEventSeverity severity, string text,
        string source = "ECU A", int frame = 0, string detector = "") =>
        new(ms * 1_000_000, "kind.test", category, severity, text, [frame], source) { DetectorId = detector };

    private static readonly VehicleEvent[] Events =
    [
        Ev(1, VehicleEventCategory.UdsRequest, VehicleEventSeverity.Info, "Read VIN", frame: 0, detector: VehicleEventSlots.CoreConversations),
        Ev(2, VehicleEventCategory.Nrc, VehicleEventSeverity.Warning, "Negative response 0x31", frame: 3, detector: VehicleEventSlots.CoreConversations),
        Ev(3, VehicleEventCategory.BusState, VehicleEventSeverity.Error, "Bus-off", source: "CAN 1", frame: 9, detector: VehicleEventSlots.BusError),
        Ev(4, VehicleEventCategory.Conformance, VehicleEventSeverity.Warning, "NRC not allowed", frame: 3, detector: VehicleEventSlots.UdsConformance)
    ];

    private static VehicleEventList Loaded()
    {
        var list = new VehicleEventList();
        list.SetEvents(Events);
        return list;
    }

    [Fact]
    public void CategoryChoicesCoverEveryCategory()
    {
        Assert.Equal(Enum.GetValues<VehicleEventCategory>().Length + 1, VehicleEventList.CategoryChoices.Count);
        Assert.Equal("All categories", VehicleEventList.CategoryChoices[0]);
        Assert.Equal(VehicleEventList.CategoryChoices.Count, VehicleEventList.CategoryChoices.Distinct().Count());
    }

    [Fact]
    public void NoFilterShowsEverythingInOrder()
    {
        var list = Loaded();
        Assert.Equal([0, 1, 2, 3], list.Visible.Select(r => r.Index));
        Assert.Contains("4 of 4 event(s) shown", list.SummaryText);
    }

    [Fact]
    public void CategoryFilterKeepsOneCategory()
    {
        var list = Loaded();
        list.SetFilter(VehicleEventList.CategoryChoices.ToList().IndexOf("Bus state"), 0, null);
        Assert.Equal("Bus-off", Assert.Single(list.Visible).Description);
    }

    [Theory]
    [InlineData(1, 3)]
    [InlineData(2, 1)]
    public void SeverityFilterKeepsAtLeastTheChosenLevel(int choice, int expected)
    {
        var list = Loaded();
        list.SetFilter(0, choice, null);
        Assert.Equal(expected, list.Visible.Count);
    }

    [Fact]
    public void SearchMatchesDescriptionSourceAndDetectorTitle()
    {
        var list = Loaded();
        list.SetFilter(0, 0, "can 1");
        Assert.Single(list.Visible);
        list.SetFilter(0, 0, "conformance nrc");
        Assert.Equal("NRC not allowed", Assert.Single(list.Visible).Description);
        list.SetFilter(0, 0, "bus errors");
        Assert.Equal(2, list.SummaryText.Length > 0 ? list.Visible.Count + 1 : 0); // detector title of slot V1 contains "Bus errors"
    }

    [Fact]
    public void FreezeFrameFilterKeepsOnlyThatKindAndCombinesWithTheOthers()
    {
        var list = new VehicleEventList();
        list.SetEvents([.. Events, new VehicleEvent(5_000_000, VehicleEventList.FreezeFrameKindId, VehicleEventCategory.Dtc,
            VehicleEventSeverity.Info, "Freeze frame stored", [0], "ECU A")]);
        list.SetFilter(0, 0, null, freezeFramesOnly: true);
        Assert.Equal("Freeze frame stored", Assert.Single(list.Visible).Description);
        list.SetFilter(0, 1, null, freezeFramesOnly: true);
        Assert.Empty(list.Visible);
        list.SetFilter(0, 0, null);
        Assert.Equal(5, list.Visible.Count);
    }

    [Fact]
    public void OutOfRangeChoicesAreClamped()
    {
        var list = Loaded();
        list.SetFilter(999, -4, null);
        Assert.Equal(VehicleEventList.CategoryChoices.Count - 1, list.CategoryIndex);
        Assert.Equal(0, list.SeverityIndex);
    }

    [Fact]
    public void RowsExposeTheColumnsOfTheGrid()
    {
        var row = Loaded().All[2];
        Assert.Equal("0.003000", row.TimeText);
        Assert.Equal("Bus state", row.CategoryText);
        Assert.Equal("Error", row.SeverityText);
        Assert.Equal("CAN 1", row.Source);
        Assert.Equal("10", row.FrameText);
        Assert.Equal(9, row.FirstFrameIndex);
        Assert.Equal(VehicleEventSlots.Find(VehicleEventSlots.BusError)!.Title, row.DetectorText);
        Assert.Equal("Core", new VehicleEventRow(0, Ev(0, VehicleEventCategory.Marker, VehicleEventSeverity.Info, "x")).DetectorText);
    }

    [Fact]
    public void AStripMarkIsFoundByTimeFrameAndLabel()
    {
        Assert.Equal(2, VehicleEventList.IndexOfMark(Events, 3_000_000, 9, "Bus-off"));
        Assert.Equal(-1, VehicleEventList.IndexOfMark(Events, 3_000_000, 9, "other"));
        var list = Loaded();
        list.SetFilter(0, 2, null);
        Assert.Null(list.VisibleRowAt(0));
        Assert.NotNull(list.RowAt(0));
        Assert.Equal(2, list.VisibleRowAt(2)!.Index);
    }

    [Fact]
    public void EmptyListSaysSo() => Assert.Equal("No vehicle events were detected.", new VehicleEventList().SummaryText);
}
