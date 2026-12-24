using FlaUI.Core.Definitions;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>Events &amp; Diagnostics workspace: events timeline, DTC stories, ECU identity, flash / security /
/// state, conformance report and the event settings dialog. Synthetic traces only. Runs on an interactive
/// Windows desktop (CI); not executed on Linux.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiEventsDiagnosticsTests
{
    // Tester Present answered with a negative response (0x31 conditionsNotCorrect for service 0x3E):
    // exactly one UDS conformance finding (CNF-001). Pinned by GuiScenarioContractTests in the unit tests.
    private const string ConformanceTrace =
        "date Tue Jul 07 10:00:00.000 2026\n" +
        "base hex  timestamps absolute\n" +
        "internal events logged\n" +
        "0.000000 1 7E0 Rx d 8 02 3E 00 00 00 00 00 00\n" +
        "0.008000 1 7E8 Rx d 8 03 7F 3E 31 00 00 00 00\n";

    private static void OpenDemo(GuiSession ui)
    {
        ui.Click("dashboard.openDemo");
        ui.AwaitStatus("Trace loaded:");
        // Open demo loads the trace, then the DBC, and only then switches to the Trace view. Wait for that final
        // switch so it cannot override a navigation the test makes next.
        ui.Visible("trace.grid");
    }

    private static void OpenConformanceTrace(GuiSession ui)
    {
        var path = Path.Combine(ui.Root, "conformance.asc");
        File.WriteAllText(path, ConformanceTrace);
        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(path);
        ui.AwaitStatus("Trace loaded:");
    }

    [Fact]
    public void EventsTabListsTheDemoEventsAndOpenFrameJumpsToTheTrace()
    {
        using var ui = new GuiSession();
        OpenDemo(ui);
        ui.Navigate("nav.events");
        // Panels such as the root Grid are not exposed through UIA; the workspace title is.
        ui.Visible("insight.title");
        ui.Click("insight.tab.events");
        ui.Until(() => ui.Visible("events.summary").Name.Contains("event(s) shown") ? "ready" : null, "events summary");
        Assert.NotNull(ui.Visible("events.category"));
        Assert.NotNull(ui.Visible("events.severity"));
        Assert.NotNull(ui.Visible("events.search"));

        var grid = ui.Visible("events.grid");
        var row = ui.Until(() => grid.FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem)).FirstOrDefault(),
            "first event row");
        row.Press();
        ui.Until(() => ui.Visible("events.openFrame").IsEnabled ? "enabled" : null, "open frame enabled");
        ui.Click("events.openFrame");
        Assert.False(ui.Visible("trace.grid").IsOffscreen);
    }

    [Fact]
    public void EventsFiltersNarrowTheSummary()
    {
        using var ui = new GuiSession();
        OpenDemo(ui);
        ui.Navigate("nav.events");
        ui.Until(() => ui.Visible("events.summary").Name.Contains("event(s) shown") ? "ready" : null, "events summary");
        ui.Visible("events.severity").AsComboBox().Select(2); // Errors only
        ui.Until(() => ui.Visible("events.summary").Name.Contains("event(s) shown") ? "filtered" : null, "filtered summary");
        ui.Fill("events.search", "zzz-no-such-event");
        ui.Until(() => ui.Visible("events.summary").Name.StartsWith("0 of ") ? "none" : null, "search with no match");
    }

    [Fact]
    public void DtcStoriesAndIdentityTabsOpen()
    {
        using var ui = new GuiSession();
        OpenDemo(ui);
        ui.Navigate("nav.events");
        ui.Click("insight.tab.dtc");
        Assert.NotNull(ui.Until(() => ui.Find("dtc.summary") is { IsOffscreen: false } e ? e : null, "DTC summary"));
        ui.Click("insight.tab.identity");
        Assert.NotNull(ui.Until(() => ui.Find("identity.summary") is { IsOffscreen: false } e ? e : null, "identity summary"));
        Assert.NotNull(ui.Visible("identity.mask"));
    }

    [Fact]
    public void FlashTabHasTransfersSecurityAndStateAndNeverShowsSecrets()
    {
        using var ui = new GuiSession();
        OpenDemo(ui);
        ui.Navigate("nav.events");
        ui.Click("insight.tab.flash");
        Assert.NotNull(ui.Until(() => ui.Find("flash.summary") is { IsOffscreen: false } e ? e : null, "flash summary"));
        ui.Click("flash.sub.security");
        var note = ui.Until(() => ui.Find("security.noSecrets") is { IsOffscreen: false } e ? e : null, "security note");
        Assert.Contains("never shown", note.Name);
        ui.Click("flash.sub.state");
        Assert.NotNull(ui.Until(() => ui.Find("state.summary") is { IsOffscreen: false } e ? e : null, "state summary"));
        ui.Click("flash.sub.auth");
        var auth = ui.Until(() => ui.Find("auth.summary") is { IsOffscreen: false } e ? e : null, "authentication summary");
        Assert.Contains("Authentication", auth.Name);
        Assert.NotNull(ui.Until(() => ui.Find("roe.summary") is { IsOffscreen: false } e ? e : null, "ResponseOnEvent summary"));
    }

    [Fact]
    public void ConformanceReportShowsTheFindingAndExportsCsv()
    {
        using var ui = new GuiSession();
        OpenConformanceTrace(ui);
        ui.Navigate("nav.events");
        ui.Click("insight.tab.conformance");
        ui.Until(() => ui.Visible("conformance.summary").Name.StartsWith("1 of 1 conformance finding(s) shown") ? "ready" : null,
            "conformance summary");

        var grid = ui.Visible("conformance.grid");
        var row = ui.Until(() => grid.FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem)).FirstOrDefault(),
            "finding row");
        row.Press();
        ui.Until(() => ui.Visible("conformance.detailText").Name.Contains("First frames") ? "detail" : null, "finding detail");

        var csv = Path.Combine(ui.Root, "conformance-export.csv");
        ui.Click("conformance.exportCsv");
        ui.ChooseFile(csv);
        ui.AwaitExport(csv);
        var text = File.ReadAllText(csv);
        Assert.StartsWith("rule,source,severity", text); // ReadAllText drops the UTF-8 BOM
        Assert.Contains("CNF-001", text);
    }

    [Fact]
    public void ConformanceSeverityFilterCanHideTheFinding()
    {
        using var ui = new GuiSession();
        OpenConformanceTrace(ui);
        ui.Navigate("nav.events");
        ui.Click("insight.tab.conformance");
        ui.Until(() => ui.Visible("conformance.summary").Name.StartsWith("1 of 1") ? "ready" : null, "summary");
        ui.Visible("conformance.severity").AsComboBox().Select(3); // Info only
        ui.Until(() => ui.Visible("conformance.summary").Name.StartsWith("0 of 1") ? "hidden" : null, "filtered summary");
    }

    [Fact]
    public void EventSettingsDialogValidatesAndApplies()
    {
        using var ui = new GuiSession();
        OpenDemo(ui);
        ui.Navigate("nav.events");
        ui.Click("insight.settings");
        var window = ui.WindowWithTitle("Vehicle event settings");
        FlaUI.Core.AutomationElements.AutomationElement Control(string id) =>
            ui.Until(() => window.FindFirstDescendant(cf => cf.ByAutomationId(id)), "settings control " + id);

        var burst = Control("eventSettings.burstMinErrors").AsTextBox();
        burst.Text = "not-a-number";
        ui.Until(() => Control("eventSettings.errors").Name.Length > 0 ? "errors" : null, "validation error text");
        Assert.False(Control("eventSettings.apply").IsEnabled);
        burst.Text = "4";
        ui.Until(() => Control("eventSettings.errors").Name.Length == 0 ? "clean" : null, "errors cleared");
        Control("eventSettings.apply").Press();
        ui.Until(() => ui.IsWindowOpen("Vehicle event settings") ? null : "closed", "dialog closed");
    }

    [Fact]
    public void EventsNavEntryIsHiddenInTheEssentialProfile()
    {
        using var ui = new GuiSession(showAdvancedViews: false);
        Assert.Null(ui.Find("nav.events"));
        ui.Visible("nav.showAdvanced").AsCheckBox().IsChecked = true;
        Assert.NotNull(ui.Until(() => ui.Find("nav.events"), "Events & Diagnostics nav entry"));
    }

    [Fact]
    public void ConformanceNextStepOpensTheReport()
    {
        using var ui = new GuiSession(showNextSteps: true);
        OpenConformanceTrace(ui);
        ui.Until(() => ui.Find("nextSteps.step.open-conformance") is { IsOffscreen: false } e ? e : null, "conformance step");
        ui.Click("nextSteps.step.open-conformance");
        Assert.NotNull(ui.Until(() => ui.Find("conformance.grid") is { IsOffscreen: false } e ? e : null, "conformance grid"));
        // The list changed when the file was loaded: the choice must still be shown, not a blank box.
        Assert.Equal("No catalog loaded", ui.Until(() => ui.Visible("conformance.catalog").AsComboBox().SelectedItem?.Text, "catalog choice"));
    }
}
