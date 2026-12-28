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

    [Fact]
    public void InteractiveGuideSourceDefinesAllTwelveChaptersAndDemoWalkthrough()
    {
        var root = FindRepoRoot();
        var xaml = File.ReadAllText(Path.Combine(root, "src", "RbgCanInsight.App", "OnboardingWindow.xaml"));
        var code = File.ReadAllText(Path.Combine(root, "src", "RbgCanInsight.App", "OnboardingWindow.xaml.cs"));

        // Window metadata & required interactive tour automation IDs.
        Assert.Contains("Title=\"{l:T 'Welcome — RBG CAN Insight Interactive Guide'}\"", xaml);
        Assert.Contains("AutomationProperties.AutomationId=\"welcome.window\"", xaml);
        Assert.Contains("AutomationProperties.AutomationId=\"welcome.title\"", xaml);
        foreach (var id in new[] { "tour.progress", "tour.demoStatus", "tour.loadDemo", "tour.chapters", "tour.tryStep", "tour.back", "tour.next" })
            Assert.Contains($"AutomationProperties.AutomationId=\"{id}\"", xaml);

        // Accessibility: ListBox must carry an explicit AutomationProperties.Name.
        Assert.Contains("AutomationProperties.Name=\"{l:T 'Interactive guide chapters'}\"", xaml);

        // All 12 chapters must be defined.
        for (var i = 1; i <= 12; i++)
            Assert.Contains($"Number = {i},", code);
        Assert.DoesNotContain("Number = 13,", code);

        // Real demo walkthrough facts must match DemoTraceFactory.
        foreach (var marker in new[]
        {
            "demo.asc", "demo.dbc", "demo.cdd", "DemoEngineEcu",
            "0x100", "EngineSpeed", "Throttle", "EngineState",
            "0x200", "VehicleSpeed", "Gear",
            "0x300", "CoolantTemp", "FuelLevel", "DoorOpen",
            "DEMOVIN0000000001", "P0123", "0x31", "0x18DA10F1",
            "SPN 110", "FMI 3", "14.3", "0x37", "HardReset", "rbgcan"
        })
            Assert.Contains(marker, code);

        // Constructor must not auto-load the demo (keep Skip instant).
        var ctorStart = code.IndexOf("public OnboardingWindow(MainViewModel? viewModel)", StringComparison.Ordinal);
        Assert.True(ctorStart >= 0);
        var ctorBody = code.Substring(ctorStart, code.IndexOf("/// <summary>The picked action.", ctorStart, StringComparison.Ordinal) - ctorStart);
        Assert.DoesNotContain("OpenDemoAsync", ctorBody);
        Assert.DoesNotContain("EnsureDemoLoadedAsync", ctorBody);

        // MainWindow button updated to Interactive guide while preserving AutomationId.
        var mainXaml = File.ReadAllText(Path.Combine(root, "src", "RbgCanInsight.App", "MainWindow.xaml"));
        Assert.Contains("Content=\"{l:T 'Interactive guide'}\" AutomationProperties.AutomationId=\"onboarding.open\"", mainXaml);
        var mainCode = File.ReadAllText(Path.Combine(root, "src", "RbgCanInsight.App", "MainWindow.xaml.cs"));
        Assert.Contains("new OnboardingWindow(_viewModel)", mainCode);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "RbgCanInsight.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
