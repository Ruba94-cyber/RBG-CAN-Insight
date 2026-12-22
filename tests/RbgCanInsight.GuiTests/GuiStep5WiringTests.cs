using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>C2 wiring: partial-load banner, diagnostic query box with saved queries, individual ResponseOnEvent responses. Anchored on UIA-exposed text boxes, buttons, lists and grids. Runs on an
/// interactive Windows desktop (CI); it compiles but is not run on Linux.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiStep5WiringTests
{
    private static void OpenDemo(GuiSession ui)
    {
        ui.Click("dashboard.openDemo");
        ui.AwaitStatus("Trace loaded:");
        ui.Visible("trace.grid");
    }

    [Fact]
    public void QueryBoxFiltersConversationsAndReportsInvalidText()
    {
        using var ui = new GuiSession();
        OpenDemo(ui);
        ui.Navigate("nav.uds");
        ui.Visible("uds.conversationsGrid");
        ui.Fill("uds.query", "svc=");
        ui.Until(() => ui.Find("uds.queryFeedback") is { } f && f.Name.Length > 0 ? f : null, "feedback for an invalid query");
        ui.Fill("uds.query", "svc=22");
        ui.Until(() => ui.Find("uds.queryFeedback") is { } f && f.Name.Contains("match") ? f : null, "match count for a valid query");
        ui.Click("uds.querySave");
        ui.Until(() => ui.Find("uds.queryFeedback") is { } f && f.Name.Contains("Saved query") ? f : null, "saved-query confirmation");
        Assert.NotNull(ui.Visible("uds.savedQueries"));
    }

    [Fact]
    public void TimeWindowLoadShowsThePartialBanner()
    {
        using var ui = new GuiSession();
        var path = Path.Combine(ui.Root, "synthetic-window.asc");
        var lines = new List<string> { "date Mon Jan 1 00:00:00 am 2024", "base hex  timestamps absolute", "no internal events logged" };
        for (var i = 0; i < 20; i++) lines.Add(FormattableString.Invariant($"   {i + 0.5:F6} 1  123  Rx   d 2 01 {i:X2}"));
        File.WriteAllLines(path, lines);
        ui.Navigate("nav.trace");
        ui.Click("trace.openWindow");
        ui.ChooseFile(path);
        var dialog = ui.WindowWithTitle("Open time window");
        dialog.FindFirstDescendant(cf => cf.ByAutomationId("window.from")).AsTextBox().Text = "2";
        dialog.FindFirstDescendant(cf => cf.ByAutomationId("window.to")).AsTextBox().Text = "6";
        dialog.FindFirstDescendant(cf => cf.ByAutomationId("window.ok")).AsButton().Invoke();
        ui.AwaitStatus("partial load");
        var banner = ui.Visible("partial.banner");
        Assert.False(string.IsNullOrWhiteSpace(banner.Name));
    }

    [Fact]
    public void ResponseOnEventResponsesAreListedIndividually()
    {
        using var ui = new GuiSession();
        OpenDemo(ui);
        ui.Navigate("nav.events");
        ui.Click("insight.tab.flash");
        ui.Click("flash.sub.auth");
        ui.Until(() => ui.Find("roe.summary") is { IsOffscreen: false } e ? e : null, "ResponseOnEvent summary");
        var grid = ui.Until(() => ui.Find("roe.eventsGrid"), "ResponseOnEvent responses grid");
        Assert.Equal(ControlType.DataGrid, grid.ControlType);
    }
}
