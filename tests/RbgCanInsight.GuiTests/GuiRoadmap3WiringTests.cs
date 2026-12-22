using FlaUI.Core.AutomationElements;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>Roadmap 3 UI wiring: title-bar dirty marker, J1939 UDS PGN setting, conformance XLSX export. Anchored on
/// UIA-exposed controls with robust waits; runs on an interactive Windows desktop (CI), compiles on Linux.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiRoadmap3WiringTests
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
    public void TitleBarShowsTheDirtyMarkerAfterAnEdit()
    {
        using var ui = new GuiSession();
        OpenDemo(ui);
        ui.Navigate("nav.events");
        ui.Click("insight.settings");
        var window = ui.WindowWithTitle("Vehicle event settings");
        Control(ui, window, "eventSettings.apply").Press();
        ui.Until(() => ui.IsWindowOpen("Vehicle event settings") ? null : "closed", "dialog closed");
        ui.Until(() => ui.Main.Title.EndsWith(" *", StringComparison.Ordinal) ? ui.Main.Title : null,
            "title ends with the dirty marker after applying settings");
    }

    [Fact]
    public void J1939UdsPgnSettingValidatesAndDetectionReports()
    {
        using var ui = new GuiSession();
        var window = OpenSettings(ui);
        var box = Control(ui, window, "eventSettings.j1939UdsPgns").AsTextBox();
        box.Text = "not-a-pgn";
        ui.Until(() => Control(ui, window, "eventSettings.errors").Name.Contains("is not a PGN") ? "error" : null, "PGN error text");
        Assert.False(Control(ui, window, "eventSettings.apply").IsEnabled);
        box.Text = "0xEF00";
        ui.Until(() => Control(ui, window, "eventSettings.errors").Name.Length == 0 ? "clean" : null, "errors cleared");
        Control(ui, window, "eventSettings.j1939UdsDetect").Press();
        ui.Until(() => Control(ui, window, "eventSettings.j1939UdsStatus").Name.Length > 0 ? "status" : null, "detection status");
        Control(ui, window, "eventSettings.apply").Press();
        ui.Until(() => ui.IsWindowOpen("Vehicle event settings") ? null : "closed", "dialog closed");
        // Clear it again so the stored (global) setting does not leak into other runs.
        ui.Click("insight.settings");
        var again = ui.WindowWithTitle("Vehicle event settings");
        Control(ui, again, "eventSettings.j1939UdsPgns").AsTextBox().Text = "";
        Control(ui, again, "eventSettings.apply").Press();
        ui.Until(() => ui.IsWindowOpen("Vehicle event settings") ? null : "closed", "dialog closed");
    }

    [Fact]
    public void ConformanceXlsxExportWritesAWorkbook()
    {
        using var ui = new GuiSession();
        OpenDemo(ui);
        ui.Navigate("nav.events");
        ui.Click("insight.tab.conformance");
        Assert.NotNull(ui.Visible("conformance.exportXlsx"));
        var xlsx = Path.Combine(ui.Root, "conformance-export.xlsx");
        ui.Click("conformance.exportXlsx");
        ui.ChooseFile(xlsx);
        ui.AwaitExport(xlsx);
        using var archive = System.IO.Compression.ZipFile.OpenRead(xlsx);
        Assert.Contains(archive.Entries, entry => entry.FullName == "xl/workbook.xml");
    }
}
