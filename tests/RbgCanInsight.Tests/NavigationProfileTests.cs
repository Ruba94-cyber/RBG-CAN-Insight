using RbgCanInsight.Analysis;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class NavigationProfileTests
{
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(9)]
    public void EssentialViewsAreNeverHidden(int index)
    {
        Assert.True(NavigationProfile.IsEssential(index));
        Assert.False(NavigationProfile.IsHidden(index, showAdvanced: false));
    }

    [Theory]
    [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)] [InlineData(8)] [InlineData(10)] [InlineData(11)]
    public void AdvancedViewsAreHiddenOnlyWhileTheToggleIsOff(int index)
    {
        Assert.False(NavigationProfile.IsEssential(index));
        Assert.True(NavigationProfile.IsHidden(index, showAdvanced: false));
        Assert.False(NavigationProfile.IsHidden(index, showAdvanced: true));
    }

    [Theory]
    [InlineData(true, 0, false)]   // old install: Essential once, whatever was stored
    [InlineData(false, 0, false)]
    [InlineData(true, 1, true)]    // afterwards the stored choice is respected
    [InlineData(false, 1, false)]
    public void ProfileIsAppliedOnceThenTheToggleIsRespected(bool stored, int version, bool expected) =>
        Assert.Equal(expected, NavigationProfile.ResolveShowAdvanced(stored, version));

    [Theory]
    [InlineData(0, true, true)]    // existing install, first run of this version
    [InlineData(0, false, false)]  // fresh install: nothing to announce
    [InlineData(1, true, false)]   // already upgraded
    public void OnlyExistingInstallsAreToldOnce(int version, bool onboardingShown, bool expected) =>
        Assert.Equal(expected, NavigationProfile.ShouldAnnounceEssentialUpgrade(version, onboardingShown));

    [Theory]
    [InlineData(10, false, 9)]
    [InlineData(8, false, 9)]
    [InlineData(10, true, 10)]
    [InlineData(1, false, 1)]
    [InlineData(-3, true, 9)]
    [InlineData(99, true, 9)]
    [InlineData(11, true, 11)]
    [InlineData(11, false, 9)]
    [InlineData(12, true, 9)]
    public void StartIndexFallsBackToCanExplorerWhenHidden(int stored, bool showAdvanced, int expected) =>
        Assert.Equal(expected, NavigationProfile.CoerceStartIndex(stored, showAdvanced));

    [Fact]
    public void EveryWorkspaceHasAName()
    {
        for (var i = 0; i <= 11; i++) Assert.NotEqual("View", NavigationProfile.ViewName(i));
    }
}
