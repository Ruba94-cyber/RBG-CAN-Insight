using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>Bench report against the recording, started the way the CANalyzer suite starts the application.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiFaultTestsTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fault_tests", name);
    private static readonly string Report = Fixture("RBG_Report_20261224_132010.csv");

    [Fact]
    public void FilesOfTheCommandLineOpenTheCheckAndTheReactionFrame()
    {
        using var ui = new GuiSession(startupFiles: [Report, Fixture("fault_run.asc"), Fixture("fault_run.dbc")]);
        var window = ui.WindowWithTitle("Fault reaction check");
        AutomationElement Control(string id) =>
            ui.Until(() => window.FindFirstDescendant(cf => cf.ByAutomationId(id)), "fault test control " + id);

        ui.Until(() => Control("faultTests.summary").Name.Contains("5 confirmed") ? "ready" : null, "five confirmed tests");
        var row = ui.Until(() => Control("faultTests.grid").FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem))
            .FirstOrDefault(item => item.FindAllDescendants(cf => cf.ByName("REQ-DM1")).Length > 0), "row of the DM1 test");
        Assert.NotEmpty(row.FindAllDescendants(cf => cf.ByName("Confirmed")));
        Control("faultTests.saveForDitm").Press();
        var saved = Path.Combine(ui.Root, "RBG_Report_20261224_132010_CANInsight.csv");
        ui.ChooseFile(saved);
        ui.Until(() => File.Exists(saved) ? "saved" : null, "file for DITM");
        Assert.Contains("RBG:RBG_Report_20261224_132010#1;CONFIRMED", File.ReadAllText(saved));
        row.Press();
        ui.Until(() => Control("faultTests.openReaction").IsEnabled ? "enabled" : null, "reaction frame");
        Control("faultTests.openReaction").Press();
        Assert.False(ui.Visible("trace.grid").IsOffscreen);
    }

    [Fact]
    public void ReportWithoutRecordingSaysWhatIsMissing()
    {
        using var ui = new GuiSession();
        ui.Click("dashboard.faultTests");
        var window = ui.WindowWithTitle("Fault reaction check");
        ui.Until(() => window.FindFirstDescendant(cf => cf.ByAutomationId("faultTests.open")), "open report").Press();
        ui.ChooseFile(Report);
        ui.Until(() => window.FindFirstDescendant(cf => cf.ByAutomationId("faultTests.summary"))?.Name
            .Contains("Open the recording of this run") == true ? "ready" : null, "hint for the missing recording");
    }
}
