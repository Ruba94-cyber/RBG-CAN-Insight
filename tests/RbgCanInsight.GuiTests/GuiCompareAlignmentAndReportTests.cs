using System.IO.Compression;
using FlaUI.Core.AutomationElements;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>Trace-compare clock offset (status and persistence in the project), diagnostic report files in the analysis
/// zip, and the saved-query list refreshing when a project is opened. Anchored on UIA-exposed ids; compiles on Linux and
/// runs on an interactive Windows desktop.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiCompareAlignmentAndReportTests
{
    private static void OpenDemo(GuiSession ui)
    {
        ui.Click("dashboard.openDemo");
        ui.AwaitStatus("Trace loaded:");
        ui.Visible("trace.grid");
    }

    private static void LoadFixtureTrace(GuiSession ui)
    {
        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(ui.TracePath);
        ui.AwaitStatus("Trace loaded:");
    }

    private static string SaveProject(GuiSession ui, string name)
    {
        ui.Navigate("nav.dashboard");
        // Next to the fixtures, so the trace is stored as a verifiable reference.
        var project = Path.Combine(Path.GetDirectoryName(ui.TracePath)!, name);
        ui.Click("project.save");
        ui.ChooseFile(project);
        ui.AnswerMessageBox("Project saved", 2);
        ui.Until(() => File.Exists(project) ? "saved" : null, "project file " + name);
        return project;
    }

    private static void CompareWithFixture(GuiSession ui, string offsetText)
    {
        ui.Navigate("nav.statistics");
        ui.Visible("statistics.compareTab").AsTabItem().Select();
        ui.Fill("compare.alignOffset", offsetText);
        ui.Click("statistics.compareTrace");
        ui.ChooseFile(ui.TracePath);
    }

    private static string AlignStatus(GuiSession ui, string expected) =>
        ui.Until(() => ui.Find("compare.alignStatus") is { } status && status.Name.Contains(expected, StringComparison.Ordinal)
            ? status.Name : null, "alignment status containing " + expected, 35);

    [Fact]
    public void CompareClockOffsetUpdatesTheStatusAndPersistsInTheProject()
    {
        using var ui = new GuiSession();
        LoadFixtureTrace(ui);
        var project = SaveProject(ui, "aligned.rbgproj");

        CompareWithFixture(ui, "5");
        var status = AlignStatus(ui, "5.0 ms");
        Assert.Contains("saved in project", status);

        project = SaveProject(ui, "aligned.rbgproj");
        Assert.Contains("alignmentOffsetNanoseconds", File.ReadAllText(project), StringComparison.OrdinalIgnoreCase);

        ui.Navigate("nav.dashboard");
        ui.Click("project.open");
        ui.ChooseFile(project);
        ui.AwaitStatus("Project opened:");

        // A blank box falls back to the offset remembered on the project.
        CompareWithFixture(ui, "");
        var remembered = AlignStatus(ui, "5.0 ms");
        Assert.Contains("saved in project", remembered);
    }

    [Fact]
    public void AnalysisReportZipContainsNonEmptyDiagnosticPdfAndHtml()
    {
        using var ui = new GuiSession();
        OpenDemo(ui);
        ui.Visible("utilities.panel").Patterns.ExpandCollapse.Pattern.Expand();
        var zipPath = Path.Combine(ui.Root, "diagnostic-report-package.zip");
        ui.Click("utilities.exportReport");
        ui.ChooseFile(zipPath);
        ui.AwaitStatus("Analysis report exported:");
        ui.AwaitExport(zipPath);

        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var name in new[] { "diagnostic-report.pdf", "diagnostic-report.html" })
        {
            var entry = zip.GetEntry(name);
            Assert.NotNull(entry);
            Assert.True(entry!.Length > 0, name + " is empty");
        }
    }

    [Fact]
    public void SavedQueryListRefreshesWhenAProjectIsOpened()
    {
        using var ui = new GuiSession();
        LoadFixtureTrace(ui);
        ui.Navigate("nav.uds");
        ui.Visible("uds.conversationsGrid");
        ui.Fill("uds.query", "svc=22");
        ui.Click("uds.querySave");
        ui.Until(() => ui.Find("uds.queryFeedback") is { } f && f.Name.Contains("Saved query") ? f : null, "saved-query confirmation");
        var project = SaveProject(ui, "queries.rbgproj");

        ui.Navigate("nav.uds");
        var combo = ui.Visible("uds.savedQueries").AsComboBox();
        combo.Select(0);
        ui.Click("uds.queryRemove");
        ui.Until(() => ui.Visible("uds.savedQueries").AsComboBox().Items.Length == 0 ? "empty" : null, "empty saved-query list");

        ui.Navigate("nav.dashboard");
        ui.Click("project.open");
        ui.ChooseFile(project);
        ui.AwaitStatus("Project opened:");
        ui.Navigate("nav.uds");
        ui.Until(() => ui.Visible("uds.savedQueries").AsComboBox().Items.Length == 1 ? "listed" : null,
            "saved query listed after the project was opened");
    }
}
