using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>C1 wiring: the event settings dialog edits cycle timing, E2E streams, gateway routes, drive cycles and
/// plausibility; DTC stories carry a drive-cycle column. Anchored on UIA-exposed text boxes, buttons and grids.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiStep4WiringTests
{
    private static void OpenDemo(GuiSession ui)
    {
        ui.Click("dashboard.openDemo");
        ui.AwaitStatus("Trace loaded:");
        ui.Visible("trace.grid");
    }

    private static Window OpenSettings(GuiSession ui)
    {
        OpenDemo(ui);
        ui.Navigate("nav.events");
        ui.Click("insight.settings");
        return ui.WindowWithTitle("Vehicle event settings");
    }

    private static AutomationElement Control(GuiSession ui, Window window, string id) =>
        ui.Until(() =>
        {
            var e = window.FindFirstDescendant(cf => cf.ByAutomationId(id));
            if (e is { IsOffscreen: true }) { GuiSession.ScrollIntoView(e); e = window.FindFirstDescendant(cf => cf.ByAutomationId(id)); }
            return e;
        }, "settings control " + id);

    [Fact]
    public void CycleTimingFieldValidatesAndApplies()
    {
        using var ui = new GuiSession();
        var window = OpenSettings(ui);
        var factor = Control(ui, window, "eventSettings.cycleTimeoutFactor").AsTextBox();
        factor.Text = "1";
        ui.Until(() => Control(ui, window, "eventSettings.errors").Name.Contains("Cycle timing: timeout factor") ? "error" : null, "timeout factor error");
        Assert.False(Control(ui, window, "eventSettings.apply").IsEnabled);
        factor.Text = "4";
        ui.Until(() => Control(ui, window, "eventSettings.errors").Name.Length == 0 ? "clean" : null, "errors cleared");
        Control(ui, window, "eventSettings.apply").Press();
        ui.Until(() => ui.IsWindowOpen("Vehicle event settings") ? null : "closed", "dialog closed");
    }

    [Fact]
    public void AddingAnE2eStreamAndARouteShowsRowsAndRowErrors()
    {
        using var ui = new GuiSession();
        var window = OpenSettings(ui);
        Control(ui, window, "eventSettings.addE2e").Press();
        // A new empty stream has no CAN identifier yet, which the dialog reports by row.
        ui.Until(() => Control(ui, window, "eventSettings.errors").Name.Contains("E2E stream 1:") ? "row error" : null, "E2E row error");
        Control(ui, window, "eventSettings.removeE2e").Press();
        Control(ui, window, "eventSettings.addRoute").Press();
        ui.Until(() => Control(ui, window, "eventSettings.errors").Name.Contains("Gateway route 1:") ? "row error" : null, "gateway row error");
        Assert.False(Control(ui, window, "eventSettings.apply").IsEnabled);
    }

    [Fact]
    public void SuggestRoutesReportsAResultOnTheDemoTrace()
    {
        using var ui = new GuiSession();
        var window = OpenSettings(ui);
        Control(ui, window, "eventSettings.suggestRoutes").Press();
        ui.Until(() => Control(ui, window, "eventSettings.suggestStatus").Name.Length > 0 ? "status" : null, "suggestion status");
    }

    [Fact]
    public void DriveCycleAndPlausibilityFieldsAreEditable()
    {
        using var ui = new GuiSession();
        var window = OpenSettings(ui);
        var silence = Control(ui, window, "eventSettings.driveBusSilence").AsTextBox();
        silence.Text = "0";
        ui.Until(() => Control(ui, window, "eventSettings.errors").Name.Contains("Drive cycle: bus silence") ? "error" : null, "drive-cycle error");
        silence.Text = "8";
        ui.Until(() => Control(ui, window, "eventSettings.errors").Name.Length == 0 ? "clean" : null, "errors cleared");
        var stuck = Control(ui, window, "eventSettings.plausStuckSeconds").AsTextBox();
        stuck.Text = "-1";
        ui.Until(() => Control(ui, window, "eventSettings.errors").Name.Contains("Plausibility: frozen signal time") ? "error" : null, "plausibility error");
    }

    [Fact]
    public void DtcStoriesHaveACycleColumn()
    {
        using var ui = new GuiSession();
        OpenDemo(ui);
        ui.Navigate("nav.events");
        ui.Click("insight.tab.dtc");
        var grid = ui.Visible("dtc.grid");
        ui.Until(() => grid.FindAllDescendants(cf => cf.ByControlType(ControlType.Header)).Any(h => h.Name == "Cycle") ||
            grid.FindAllDescendants().Any(e => e.Name == "Cycle") ? "header" : null, "the Cycle column header");
    }
}
