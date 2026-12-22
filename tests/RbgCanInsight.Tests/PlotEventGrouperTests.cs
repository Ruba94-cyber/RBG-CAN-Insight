using RbgCanInsight.Correlation;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class PlotEventGrouperTests
{
    private static PlotEvent E(long t, PlotEventKind kind = PlotEventKind.UdsRequest, string label = "x", int frame = 0) =>
        new(t, kind, label, frame);

    [Fact]
    public void Empty_GivesEmpty() => Assert.Empty(PlotEventGrouper.Group([], 0, 1000, 800));

    [Theory]
    [InlineData(0, 1000, 0)]
    [InlineData(1000, 0, 800)]
    [InlineData(500, 500, 800)]
    [InlineData(0, 1000, -5)]
    [InlineData(0, 1000, double.NaN)]
    public void DegenerateWindow_GivesEmpty(long min, long max, double width) =>
        Assert.Empty(PlotEventGrouper.Group([E(10)], min, max, width));

    [Fact]
    public void Null_Throws() =>
        Assert.Throws<ArgumentNullException>(() => PlotEventGrouper.Group(null!, 0, 1, 1));

    [Fact]
    public void XForMinTimeIsZero_AndMaxTimeIsWidth()
    {
        var groups = PlotEventGrouper.Group([E(0), E(1000)], 0, 1000, 800);
        Assert.Equal(2, groups.Count);
        Assert.Equal(0, groups[0].X);
        Assert.Equal(800, groups[1].X);
    }

    [Fact]
    public void XIsLinearInTime()
    {
        var g = Assert.Single(PlotEventGrouper.Group([E(250)], 0, 1000, 400));
        Assert.Equal(100, g.X, 6);
    }

    [Fact]
    public void XIsRelativeToWindowStart()
    {
        var g = Assert.Single(PlotEventGrouper.Group([E(1500)], 1000, 2000, 100));
        Assert.Equal(50, g.X, 6);
    }

    [Fact]
    public void TwoEventsThreePixelsApart_Merge()
    {
        // 1000 ns over 1000 px: 1 ns per pixel.
        var groups = PlotEventGrouper.Group([E(100), E(103)], 0, 1000, 1000);
        var g = Assert.Single(groups);
        Assert.Equal(2, g.Count);
        Assert.Equal(100, g.X);
    }

    [Fact]
    public void TwoEventsFiftyPixelsApart_DoNotMerge()
    {
        var groups = PlotEventGrouper.Group([E(100), E(150)], 0, 1000, 1000);
        Assert.Equal(2, groups.Count);
        Assert.All(groups, g => Assert.Equal(1, g.Count));
    }

    [Fact]
    public void ExactlyMinGap_StartsANewGroup()
    {
        Assert.Equal(2, PlotEventGrouper.Group([E(100), E(110)], 0, 1000, 1000, 10).Count);
        Assert.Single(PlotEventGrouper.Group([E(100), E(109)], 0, 1000, 1000, 10));
    }

    [Fact]
    public void TenThousandEvents_Over800Pixels_AtMost80Groups()
    {
        var events = Enumerable.Range(0, 10_000).Select(i => E(i * 1_000L)).ToArray();
        var groups = PlotEventGrouper.Group(events, 0, 10_000_000, 800);
        Assert.InRange(groups.Count, 1, 80);
        Assert.Equal(10_000, groups.Sum(g => g.Count));
    }

    [Fact]
    public void Grouping_IsFastForHugeInput()
    {
        var events = Enumerable.Range(0, 200_000).Select(i => E(i * 10L)).ToArray();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var groups = PlotEventGrouper.Group(events, 0, 2_000_000, 1200);
        stopwatch.Stop();
        Assert.True(groups.Count <= 121);
        Assert.True(stopwatch.ElapsedMilliseconds < 2000, $"{stopwatch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void EventsOutsideTheWindow_AreIgnored()
    {
        var groups = PlotEventGrouper.Group([E(5), E(500), E(5000)], 100, 1000, 900);
        var g = Assert.Single(groups);
        Assert.Equal(500, g.First.TimestampNanoseconds);
    }

    [Fact]
    public void WindowBounds_AreInclusive()
    {
        var groups = PlotEventGrouper.Group([E(100), E(1000)], 100, 1000, 900);
        Assert.Equal(2, groups.Count);
    }

    [Fact]
    public void DominantKind_IsTheHighestPriorityMember()
    {
        var groups = PlotEventGrouper.Group(
            [E(100, PlotEventKind.UdsRequest), E(101, PlotEventKind.Nrc), E(102, PlotEventKind.UdsResponse)],
            0, 1000, 1000);
        var g = Assert.Single(groups);
        Assert.Equal(PlotEventKind.Nrc, g.DominantKind);
        Assert.Equal(3, g.Count);
    }

    [Fact]
    public void FirstAndLast_AreEarliestAndLatest()
    {
        var g = Assert.Single(PlotEventGrouper.Group([E(100, frame: 1), E(102, frame: 2), E(104, frame: 3)], 0, 1000, 1000));
        Assert.Equal(1, g.First.FrameIndex);
        Assert.Equal(3, g.Last.FrameIndex);
        Assert.Equal([1, 2, 3], g.Members.Select(m => m.FrameIndex).ToArray());
    }

    [Fact]
    public void KindFilter_HidesDisabledKinds()
    {
        var groups = PlotEventGrouper.Group(
            [E(100, PlotEventKind.Gap), E(500, PlotEventKind.ErrorFrame)], 0, 1000, 1000,
            isVisible: k => k != PlotEventKind.Gap);
        var g = Assert.Single(groups);
        Assert.Equal(PlotEventKind.ErrorFrame, g.DominantKind);
    }

    [Fact]
    public void KindFilter_AllHidden_GivesEmpty() =>
        Assert.Empty(PlotEventGrouper.Group([E(100)], 0, 1000, 1000, isVisible: _ => false));

    [Fact]
    public void NegativeMinGap_FallsBackToDefault() =>
        Assert.Single(PlotEventGrouper.Group([E(100), E(103)], 0, 1000, 1000, -4));

    [Fact]
    public void ExtremeTimestamps_DoNotOverflow()
    {
        var groups = PlotEventGrouper.Group([E(long.MinValue / 2), E(long.MaxValue / 2)],
            long.MinValue / 2, long.MaxValue / 2, 500);
        Assert.Equal(2, groups.Count);
        Assert.Equal(500, groups[1].X, 3);
    }

    [Fact]
    public void FirstAtOrAfter_FindsBoundaries()
    {
        var events = new[] { E(10), E(20), E(20), E(30) };
        Assert.Equal(0, PlotEventGrouper.FirstAtOrAfter(events, 0));
        Assert.Equal(1, PlotEventGrouper.FirstAtOrAfter(events, 20));
        Assert.Equal(3, PlotEventGrouper.FirstAtOrAfter(events, 21));
        Assert.Equal(4, PlotEventGrouper.FirstAtOrAfter(events, 31));
        Assert.Equal(0, PlotEventGrouper.FirstAtOrAfter([], 5));
    }

    [Fact]
    public void ZoomRange_ContainsTheWholeGroupWithMargin()
    {
        var g = Assert.Single(PlotEventGrouper.Group([E(1_000_000), E(3_000_000)], 0, 10_000_000, 10));
        var (start, end) = PlotEventGrouper.ZoomRangeFor(g, 0.5);
        Assert.Equal(0, start);
        Assert.Equal(4_000_000, end);
    }

    [Fact]
    public void ZoomRange_ForSingleInstant_IsNeverEmpty()
    {
        var g = Assert.Single(PlotEventGrouper.Group([E(5_000_000_000)], 0, 10_000_000_000, 100));
        var (start, end) = PlotEventGrouper.ZoomRangeFor(g);
        Assert.True(end - start >= 1_000_000);
        Assert.True(start < 5_000_000_000 && end > 5_000_000_000);
    }

    [Fact]
    public void HitTest_PicksTheNearestWithinTolerance()
    {
        var groups = PlotEventGrouper.Group([E(100), E(300), E(600)], 0, 1000, 1000);
        Assert.Equal(300, PlotEventGrouper.HitTest(groups, 296, 6)!.First.TimestampNanoseconds);
        Assert.Null(PlotEventGrouper.HitTest(groups, 450, 6));
        Assert.Null(PlotEventGrouper.HitTest([], 0, 6));
    }

    [Fact]
    public void HitTest_TieGoesToTheCloserGroup()
    {
        var groups = PlotEventGrouper.Group([E(100), E(120)], 0, 1000, 1000);
        Assert.Equal(120, PlotEventGrouper.HitTest(groups, 117, 12)!.First.TimestampNanoseconds);
    }

    [Fact]
    public void Tooltip_ListsLabelsAndCountsTheRest()
    {
        var events = Enumerable.Range(0, 9).Select(i => E(100 + i, label: $"L{i}")).ToArray();
        var g = Assert.Single(PlotEventGrouper.Group(events, 0, 1000, 1000));
        var text = PlotEventGrouper.TooltipText(g, 3);
        Assert.Equal(string.Join(Environment.NewLine, "L0", "L1", "L2", "and 6 more"), text);
    }

    [Fact]
    public void Tooltip_SingleEvent_IsItsLabel()
    {
        var g = Assert.Single(PlotEventGrouper.Group([E(100, label: "hello")], 0, 1000, 1000));
        Assert.Equal("hello", PlotEventGrouper.TooltipText(g));
    }
}
