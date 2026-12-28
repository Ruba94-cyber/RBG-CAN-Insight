using RbgCanInsight.Domain;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class WindowFitTests
{
    private static readonly ScreenRect Laptop = new(0, 0, 1366, 728);

    [Fact]
    public void AWindowTallerThanTheScreenIsShortenedAndKeptInside() =>
        Assert.Equal(new ScreenRect(100, 0, 980, 728), WindowFit.Fit(new ScreenRect(100, 30, 980, 760), Laptop));

    [Fact]
    public void AWindowPartlyOffScreenIsMovedBack() =>
        Assert.Equal(new ScreenRect(366, 0, 1000, 600), WindowFit.Fit(new ScreenRect(900, -40, 1000, 600), Laptop));

    [Fact]
    public void AWindowThatFitsIsLeftAlone() =>
        Assert.Equal(new ScreenRect(50, 40, 640, 480), WindowFit.Fit(new ScreenRect(50, 40, 640, 480), Laptop));

    [Fact]
    public void AWorkAreaNotAtTheOriginIsRespected() =>
        Assert.Equal(new ScreenRect(64, 40, 900, 500),
            WindowFit.Fit(new ScreenRect(0, 0, 900, 500), new ScreenRect(64, 40, 1200, 700)));

    [Fact]
    public void ARememberedDetailHeightIsLimitedToASmallPage() =>
        Assert.Equal(300, WindowFit.DetailLimit(520, 100, 120, 80));

    [Fact]
    public void TheDetailKeepsItsMinimumOnAVeryLowPage() =>
        Assert.Equal(80, WindowFit.DetailLimit(200, 100, 120, 80));

    [Fact]
    public void AMonitorAboveTheMainOneKeepsItsWindows() =>
        Assert.Equal(new ScreenRect(400, -600, 900, 500),
            WindowFit.Fit(new ScreenRect(400, -600, 900, 500), new ScreenRect(0, -1080, 1920, 1040)));
}
