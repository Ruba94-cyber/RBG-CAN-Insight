using RbgCanInsight.Analysis;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class PlotWindowMathTests
{
    [Theory]
    [InlineData(0d, true)]
    [InlineData(-3d, true)]
    [InlineData(double.NaN, true)]
    [InlineData(double.PositiveInfinity, true)]
    [InlineData(double.NegativeInfinity, true)]
    [InlineData(0.05, false)]
    [InlineData(30d, false)]
    [InlineData(86_400d, false)]
    public void IsFitMatchesNormalizedZero(double seconds, bool expected)
    {
        Assert.Equal(expected, PlotWindowMath.IsFit(seconds));
        Assert.Equal(expected, PlotWindowMath.Normalize(seconds) == 0d);
    }

    [Theory]
    [InlineData(0d, 0d)]
    [InlineData(double.NaN, 0d)]
    [InlineData(double.PositiveInfinity, 0d)]
    [InlineData(double.NegativeInfinity, 0d)]
    [InlineData(-1d, 0d)]
    [InlineData(0.001, 0.05)]
    [InlineData(30d, 30d)]
    [InlineData(100_000d, 86_400d)]
    public void NormalizeKeepsFitAndClampsFiniteValues(double input, double expected)
    {
        Assert.Equal(expected, PlotWindowMath.Normalize(input));
    }

    [Fact]
    public void ConfigurationWithFitWindowIsAccepted()
    {
        var plot = new NativePlotSettings(0d, 0, true, false);
        NativeAnalysisConfigurationResolver.Resolve(new NativeAnalysisConfiguration(1, "Fit", plot, []), []);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-1d)]
    [InlineData(0.01)]
    [InlineData(90_000d)]
    public void ConfigurationWithInvalidWindowIsRejected(double seconds)
    {
        var plot = new NativePlotSettings(seconds, 0, true, false);
        Assert.Throws<InvalidDataException>(() =>
            NativeAnalysisConfigurationResolver.Resolve(new NativeAnalysisConfiguration(1, "Bad", plot, []), []));
    }

    [Fact]
    public void ZoomFromFitHalvesTheTraceSpanAndZeroSpanStaysFit()
    {
        Assert.Equal(5d, PlotWindowMath.ZoomIn(0d, 10_000_000_000L));
        Assert.Equal(0d, PlotWindowMath.ZoomIn(0d, 0L));
        Assert.Equal(15d, PlotWindowMath.ZoomIn(30d, 10_000_000_000L));
        Assert.Equal(0.05, PlotWindowMath.ZoomIn(0.05, 0L));
        Assert.Equal(0d, PlotWindowMath.ZoomOut(0d));
        Assert.Equal(60d, PlotWindowMath.ZoomOut(30d));
        Assert.Equal(86_400d, PlotWindowMath.ZoomOut(80_000d));
    }

    [Fact]
    public void StepNeverFallsBelowOneMillisecond()
    {
        Assert.Equal(1_000_000L, PlotWindowMath.StepNanoseconds(0d, 0L));
        Assert.Equal(8_000_000_000L, PlotWindowMath.StepNanoseconds(0d, 10_000_000_000L));
        Assert.Equal(24_000_000_000L, PlotWindowMath.StepNanoseconds(30d, 10_000_000_000L));
    }
}
