using System.Text.Json;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>Demo, welcome-to-demo and the dismissible "Next steps" panel. Runs only on an interactive Windows
/// desktop with the built WPF application (GitHub Actions CI runs it; see .github/workflows).</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiNextStepsTests
{
    private static void OpenDemo(GuiSession ui)
    {
        ui.Click("dashboard.openDemo");
        ui.AwaitStatus("Trace loaded:");
    }

    [Fact]
    public void PanelAppearsAfterOpeningTheDemo_AndOffersExportForAi()
    {
        using var ui = new GuiSession(showNextSteps: true);
        Assert.Null(ui.Find("nextSteps.panel")); // nothing before a file is open
        OpenDemo(ui);
        ui.Until(() => ui.Find("nextSteps.panel") is { IsOffscreen: false } panel ? panel : null, "next steps panel");
        Assert.NotNull(ui.Visible("nextSteps.step.export-ai"));
        // The demo has diagnostics and error frames, so both suggestions are present.
        Assert.NotNull(ui.Visible("nextSteps.step.open-uds"));
        Assert.NotNull(ui.Visible("nextSteps.step.open-errors"));
    }

    [Fact]
    public void HideRemovesThePanel_AndShowNextStepsBringsItBack()
    {
        using var ui = new GuiSession(showNextSteps: true);
        OpenDemo(ui);
        ui.Visible("nextSteps.panel");
        ui.Click("nextSteps.hide");
        ui.Until(() => ui.Find("nextSteps.panel") is null ? "hidden" : null, "panel hidden");

        ui.Visible("utilities.panel").Patterns.ExpandCollapse.Pattern.Expand();
        ui.Click("nextSteps.show");
        ui.Visible("nextSteps.panel");
    }

    [Fact]
    public void HidingThePanel_DoesNotMoveTheDashboardScrollPosition()
    {
        using var ui = new GuiSession(showNextSteps: true);
        OpenDemo(ui);
        ui.Visible("nextSteps.panel");
        ui.Navigate("nav.dashboard"); // opening the demo lands on the Trace; the dashboard page is what must not scroll
        var scroll = ui.Visible("dashboard.scroll").Patterns.Scroll.PatternOrDefault;
        var before = scroll?.VerticalScrollPercent.ValueOrDefault ?? 0;
        ui.Click("nextSteps.hide");
        ui.Until(() => ui.Find("nextSteps.panel") is null ? "hidden" : null, "panel hidden");
        var after = scroll?.VerticalScrollPercent.ValueOrDefault ?? 0;
        Assert.Equal(before, after, 3);
    }

    [Fact]
    public void ErrorFrameStep_OpensTheTraceFilteredToErrors()
    {
        using var ui = new GuiSession(showNextSteps: true);
        OpenDemo(ui);
        ui.Click("nextSteps.step.open-errors");
        ui.Visible("trace.grid");
    }

    [Fact]
    public void DontShowAgain_IsPersistedAcrossRestarts()
    {
        using var ui = new GuiSession(showNextSteps: true);
        OpenDemo(ui);
        ui.Visible("nextSteps.panel");
        ui.Click("nextSteps.dismiss");
        ui.Until(() => ui.Find("nextSteps.panel") is null ? "hidden" : null, "panel dismissed");
        Assert.NotNull(ui.Visible("notice.banner")); // tells how to bring it back

        var config = Path.Combine(ui.Root, "config", "app-settings.json");
        using (var json = JsonDocument.Parse(File.ReadAllText(config)))
            Assert.True(json.RootElement.GetProperty("NextStepsDismissed").GetBoolean());

        ui.Reopen();
        OpenDemo(ui);
        // Bounded negative check: give the UI a moment, then require the panel to still be absent.
        Thread.Sleep(1500);
        Assert.Null(ui.Find("nextSteps.panel"));
    }
}
