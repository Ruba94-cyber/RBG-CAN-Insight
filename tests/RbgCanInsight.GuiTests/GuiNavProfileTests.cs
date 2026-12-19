using System.Text;
using FlaUI.Core.AutomationElements;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>Essential view profile ("Show advanced views") and the non-blocking notice banner.
/// Runs only on an interactive Windows desktop with the built WPF application.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiNavProfileTests
{
    // Settings of an install written before the Essential profile existed (no profile version).
    private const string ExistingInstallSettings =
        "{\"ThemeIndex\":0,\"OnboardingShown\":true,\"SelectedNavIndex\":0}";

    [Fact]
    public void ExistingInstallGetsEssentialOnceWithOneTimeNotice()
    {
        using var ui = new GuiSession(rawSettingsJson: ExistingInstallSettings);
        var banner = ui.Visible("notice.banner");
        Assert.Contains("essential", banner.Name, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(ui.Find("notice.action"));
        foreach (var hidden in new[] { "nav.dataStudio", "nav.uds", "nav.matrix", "nav.byteMatrix", "nav.statistics", "nav.mapping" })
            Assert.Null(ui.Find(hidden));
        foreach (var shown in new[] { "nav.dashboard", "nav.trace", "nav.signals", "nav.investigation", "nav.dbc" })
            Assert.NotNull(ui.Find(shown));
        // The AI export button must stay reachable in the Essential profile.
        Assert.False(ui.Visible("dashboard.exportForAi").IsOffscreen);

        // The notice's action turns advanced views on and the choice sticks for this run.
        ui.Click("notice.action");
        ui.Until(() => ui.Find("notice.banner") is null ? "closed" : null, "banner closes after its action");
        Assert.NotNull(ui.Visible("nav.dataStudio"));
        Assert.True(ui.Visible("nav.showAdvanced").AsCheckBox().IsChecked);

        // TODO(restart leg): once GuiSession can relaunch on the same settings, verify that after a restart
        // the notice does not appear again and the toggle keeps the value chosen here. Until then the
        // once-only rule is covered by NavigationProfileTests (ShouldAnnounceEssentialUpgrade /
        // ResolveShowAdvanced) and by the settings stamp written in AppSettingsStore.LoadNavProfile.
    }

    [Fact]
    public void NoticeBannerDoesNotShiftScrolledContent()
    {
        using var ui = new GuiSession(rawSettingsJson: ExistingInstallSettings);
        ui.Visible("notice.banner"); // the one-time notice is showing

        var tracePath = Path.Combine(ui.Root, "scroll.asc");
        var text = new StringBuilder("date Tue Jul 07 10:00:00.000 2026\nbase hex  timestamps absolute\ninternal events logged\n");
        for (var i = 0; i < 600; i++)
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"{i * 0.01:F6} 1 100 Rx d 8 {i & 0xFF:X2} 00 00 00 00 00 00 00\n");
        File.WriteAllText(tracePath, text.ToString());

        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(tracePath);
        ui.AwaitStatus("Trace loaded:");
        ui.ShowAllTraceFrames();
        var scroll = ui.Visible("trace.grid").Patterns.Scroll.Pattern;
        scroll.SetScrollPercent(-1 /* NoScroll: keep horizontal */, 50);
        var before = Snapshot(ui);

        ui.Click("notice.dismiss");
        ui.Until(() => ui.Find("notice.banner") is null ? "closed" : null, "banner dismissed");
        var after = Snapshot(ui);
        Assert.Equal(before, after);
    }

    [Fact]
    public void SessionRestoringHiddenViewShowsNoticeWithoutBlocking()
    {
        using var ui = new GuiSession(); // advanced views on, so a session can be saved from Data Studio
        ui.Navigate("nav.dataStudio");
        ui.Click("studio.openRecords");
        ui.ChooseFile(ui.TracePath);
        ui.AwaitStatus("Trace loaded:");
        ui.Visible("utilities.panel").Patterns.ExpandCollapse.Pattern.Expand();
        var session = Path.Combine(ui.Root, "hidden-view.rbgsession");
        ui.Click("utilities.saveSession");
        ui.ChooseFile(session);
        ui.AwaitStatus("Session saved:");

        // Switching to the Essential profile while Data Studio is open moves to CAN Explorer.
        ui.Visible("nav.showAdvanced").AsCheckBox().IsChecked = false;
        ui.Until(() => ui.Find("nav.dataStudio") is null ? "hidden" : null, "Data Studio hidden");
        Assert.Null(ui.Find("studio.workspace"));

        ui.Click("utilities.loadSession");
        ui.ChooseFile(session);
        ui.AwaitStatus("Session restored:");

        // The hidden view opened, the user was told, and nothing modal got in the way.
        var banner = ui.Visible("notice.banner");
        Assert.Contains("Data Studio", banner.Name, StringComparison.Ordinal);
        Assert.NotNull(ui.Visible("studio.workspace"));
        ui.Navigate("nav.trace"); // still fully interactive while the notice is visible
        Assert.NotNull(ui.Visible("trace.grid"));
        ui.Click("notice.dismiss");
        ui.Until(() => ui.Find("notice.banner") is null ? "closed" : null, "banner dismissed");
    }

    private static (double Scroll, double Left, double Top, double Width, double Height) Snapshot(GuiSession ui)
    {
        var grid = ui.Visible("trace.grid");
        var bounds = grid.BoundingRectangle;
        return (grid.Patterns.Scroll.Pattern.VerticalScrollPercent.Value, bounds.Left, bounds.Top, bounds.Width, bounds.Height);
    }
}
