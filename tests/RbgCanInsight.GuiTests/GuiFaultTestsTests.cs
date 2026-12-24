using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>Bench report against the recording, with the files named on the command line.</summary>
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
        Control("faultTests.saveResult").Press();
        var saved = Path.Combine(ui.Root, "RBG_Report_20261224_132010_CANInsight.csv");
        ui.ChooseFile(saved);
        ui.Until(() => File.Exists(saved) ? "saved" : null, "file with the check result");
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

    [Fact]
    public void AnEarlierReportShowsWhatGotWorse()
    {
        using var ui = new GuiSession(startupFiles: [Report, Fixture("fault_run.asc"), Fixture("fault_run.dbc")]);
        var window = ui.WindowWithTitle("Fault reaction check");
        AutomationElement Control(string id) =>
            ui.Until(() => window.FindFirstDescendant(cf => cf.ByAutomationId(id)), "fault test control " + id);
        ui.Until(() => Control("faultTests.summary").Name.Contains("5 confirmed") ? "ready" : null, "five confirmed tests");

        // The earlier software reacted after 100 ms and passed the test that is late today.
        var earlier = Path.Combine(ui.Root, "RBG_Report_20261101_080000.csv");
        File.WriteAllText(earlier, File.ReadAllText(Report).Replace(";300;500;20;PASS;", ";100;500;20;PASS;").Replace(";110;100;0;FAIL;", ";90;100;0;PASS;"));
        Control("faultTests.compare").Press();
        ui.ChooseFile(earlier);
        ui.Until(() => Control("faultTests.baselineSummary").Name.Contains("1 worse · 1 slower") ? "compared" : null, "comparison with the earlier report");
        var grid = Control("faultTests.grid");
        ui.Until(() => grid.FindFirstDescendant(cf => cf.ByName("SLOWER")), "slower test");
        Assert.NotNull(grid.FindFirstDescendant(cf => cf.ByName("+200")));

        // A second comparison that fails leaves no columns of the first one behind.
        Control("faultTests.compare").Press();
        ui.ChooseFile(Report);
        ui.Until(() => Control("faultTests.baselineSummary").Name.Contains("could not be read") ? "refused" : null, "refused report");
        ui.Until(() => grid.FindFirstDescendant(cf => cf.ByName("SLOWER")) is null ? "cleared" : null, "columns removed");
    }
}
