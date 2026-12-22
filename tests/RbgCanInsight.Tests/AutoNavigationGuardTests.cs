using RbgCanInsight.Analysis;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class AutoNavigationGuardTests
{
    [Fact]
    public void AutomaticSwitchIsAllowedWhenNobodyNavigated()
    {
        var guard = new AutoNavigationGuard();
        var token = guard.Begin();
        Assert.True(guard.CanSwitch(token));
    }

    [Fact]
    public void AutomaticSwitchIsSuppressedAfterUserNavigation()
    {
        var guard = new AutoNavigationGuard();
        var token = guard.Begin();
        guard.NoteNavigation();
        Assert.False(guard.CanSwitch(token));
        Assert.True(guard.CanSwitch(guard.Begin()));
    }
}
