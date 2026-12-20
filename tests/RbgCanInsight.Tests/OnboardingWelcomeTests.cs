using RbgCanInsight.Analysis;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class OnboardingWelcomeTests
{
    [Fact]
    public void FirstLaunch_ShowsWelcome() => Assert.True(WelcomePolicy.ShouldShowOnStartup(onboardingShown: false));

    [Fact]
    public void AfterItWasShown_NeverShowsAgain() => Assert.False(WelcomePolicy.ShouldShowOnStartup(onboardingShown: true));

    [Fact]
    public void WelcomeSourceOffersExactlyTheThreeChoices()
    {
        // The XAML lives in the WPF app (not referenced by this project): check the contract by text.
        var root = FindRepoRoot();
        var xaml = File.ReadAllText(Path.Combine(root, "src", "RbgCanInsight.App", "OnboardingWindow.xaml"));
        foreach (var id in new[] { "welcome.openDemo", "welcome.openFile", "welcome.skip" })
            Assert.Contains($"AutomationProperties.AutomationId=\"{id}\"", xaml);
        Assert.DoesNotContain("onboarding.next", xaml);
        var code = File.ReadAllText(Path.Combine(root, "src", "RbgCanInsight.App", "OnboardingWindow.xaml.cs"));
        Assert.Contains("enum WelcomeChoice { OpenDemo, OpenFile, Skip }", code);
        Assert.Contains("SaveOnboardingShown", code);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "RbgCanInsight.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
