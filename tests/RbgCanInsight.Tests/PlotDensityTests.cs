using RbgCanInsight.Analysis.Analytics;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class PlotDensityTests
{
    [Theory]
    [InlineData(1, 500, true)]
    [InlineData(1, 1, true)]
    [InlineData(0, 500, false)]
    [InlineData(-3, 500, false)]
    [InlineData(10, 0, false)]
    [InlineData(10, -50, false)]
    [InlineData(100, 500, false)]     // 5 px per point
    [InlineData(40, 500, true)]       // 12.5 px per point
    [InlineData(1_000_000, 500, false)]
    [InlineData(int.MaxValue, 1920, false)]
    [InlineData(62, 500, true)]       // 8.06 px
    [InlineData(63, 500, false)]      // 7.94 px
    [InlineData(5, 40, true)]         // exactly 8 px: boundary passes
    [InlineData(6, 40, false)]
    public void ShouldDrawPoints_FollowsPixelsPerPoint(int count, double width, bool expected) =>
        Assert.Equal(expected, PlotDensity.ShouldDrawPoints(count, width));

    [Fact]
    public void ShouldDrawPoints_NonFiniteWidth_IsFalse()
    {
        Assert.False(PlotDensity.ShouldDrawPoints(1, double.NaN));
        Assert.False(PlotDensity.ShouldDrawPoints(1, double.PositiveInfinity));
        Assert.False(PlotDensity.ShouldDrawPoints(1, double.NegativeInfinity));
    }

    [Fact]
    public void ShouldDrawPoints_IsMonotonic_MorePointsNeverTurnDotsOn()
    {
        var previous = true;
        for (var count = 1; count <= 400; count++)
        {
            var now = PlotDensity.ShouldDrawPoints(count, 640);
            Assert.False(now && !previous);
            previous = now;
        }
    }

    [Fact]
    public void ShouldDrawPoints_WiderPlotNeverTurnsDotsOff()
    {
        var previous = false;
        for (var width = 1; width <= 2000; width += 7)
        {
            var now = PlotDensity.ShouldDrawPoints(50, width);
            Assert.False(previous && !now);
            previous = now;
        }
    }

    [Fact]
    public void MinPixelsBetweenPoints_IsEight() => Assert.Equal(8, PlotDensity.MinPixelsBetweenPoints);
}
