using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>Removing source files from the workspace: dependent plots are re-resolved by signal and source file
/// (not by logger index), what was lost is counted in a non-blocking notice, and Undo restores the removed files
/// from memory until a newer trace is opened. Runs only on an interactive Windows desktop.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiSourceRemovalTests
{
    [Fact]
    public void RemovingTheLastFileClearsTheWorkspaceAndUndoRestoresIt()
    {
        using var ui = new GuiSession();
        LoadFiles(ui, 1);
        RemoveEntry(ui, 0);
        var notice = ui.Visible("notice.text").Name;
        Assert.Contains("Removed 1 file", notice, StringComparison.Ordinal);
        ui.Until(() => ui.Find("trace.workspaceFiles") is { IsEnabled: false } ? "empty" : null, "workspace emptied");

        ui.Click("notice.action");
        ui.AwaitStatus("Restored 1 removed file");
        ui.Until(() => ui.Find("trace.workspaceFiles") is { IsEnabled: true } ? "restored" : null, "workspace restored");
    }

    [Fact]
    public void RemovingOneOfThreeFilesKeepsThePlotsOfTheOthers()
    {
        using var ui = new GuiSession();
        LoadFiles(ui, 3);
        PlotAll(ui, 3);
        RemoveEntry(ui, 1);
        ui.AwaitStatus("Removed 1 file");
        Assert.Contains("1 plotted signal", ui.Visible("notice.text").Name, StringComparison.Ordinal);
        ui.Navigate("nav.signals");
        ui.Until(() => ui.Visible("signals.summary").Name.Contains("2 plotted here", StringComparison.OrdinalIgnoreCase)
            ? "two curves kept" : null, "plots of the remaining files kept");
    }

    [Fact]
    public void RemovingOneOfTwoFilesCountsTheLostPlot()
    {
        using var ui = new GuiSession();
        LoadFiles(ui, 2);
        PlotAll(ui, 2);
        RemoveEntry(ui, 0);
        ui.AwaitStatus("Removed 1 file");
        Assert.Contains("1 plotted signal", ui.Visible("notice.text").Name, StringComparison.Ordinal);
        ui.Navigate("nav.signals");
        ui.Until(() => ui.Visible("signals.summary").Name.Contains("1 plotted here", StringComparison.OrdinalIgnoreCase)
            ? "one curve kept" : null, "the surviving file's plot kept after one file is left");
    }

    [Fact]
    public void UndoRestoresTheRemovedFileAndItsPlot()
    {
        using var ui = new GuiSession();
        LoadFiles(ui, 3);
        PlotAll(ui, 3);
        RemoveEntry(ui, 2);
        ui.AwaitStatus("Removed 1 file");
        ui.Click("notice.action");
        ui.AwaitStatus("Restored 1 removed file");
        ui.Navigate("nav.signals");
        ui.Until(() => ui.Visible("signals.summary").Name.Contains("3 plotted here", StringComparison.OrdinalIgnoreCase)
            ? "three curves" : null, "all three plots restored by Undo");
    }

    [Fact]
    public void UndoIsUnavailableAfterANewImport()
    {
        using var ui = new GuiSession();
        LoadFiles(ui, 2);
        RemoveEntry(ui, 0);
        ui.AwaitStatus("Removed 1 file");
        Assert.NotNull(ui.Find("notice.action"));

        var other = Path.Combine(ui.Root, "newer-import.asc");
        File.Copy(ui.TracePath, other);
        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(other);
        ui.AwaitStatus("Trace loaded:");
        ui.Until(() => ui.Find("notice.action") is null ? "no undo" : null, "Undo offer withdrawn after a newer import");
        Assert.DoesNotContain("Restored", ui.Status, StringComparison.Ordinal);
    }

    private static void LoadFiles(GuiSession ui, int count)
    {
        ui.Navigate("nav.dbc");
        ui.Click("dbc.load");
        ui.ChooseFile(ui.DbcPath);
        ui.AwaitStatus("1 DBC");
        var paths = new List<string>();
        for (var i = 0; i < count; i++)
        {
            var path = Path.Combine(ui.Root, $"removal-{i}.asc");
            File.Copy(ui.TracePath, path);
            paths.Add(path);
        }

        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        if (count == 1)
            ui.ChooseFile(paths[0]);
        else
        {
            ui.ChooseFiles(paths.ToArray());
            var mode = ui.WindowWithTitle("Merge mode");
            mode.FindFirstDescendant(cf => cf.ByAutomationId("merge.ok"))!.Patterns.Invoke.Pattern.Invoke();
        }
        ui.AwaitStatus("Trace loaded:");
    }

    private static void PlotAll(GuiSession ui, int expected)
    {
        ui.Navigate("nav.signals");
        ui.Fill("signals.search", "EngCoolantTemp");
        ui.Until(() => ui.Visible("signals.grid")
            .FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem)).Length == expected
            ? "one row per file" : null, "one EngCoolantTemp row per file");
        ui.Click("signals.plotVisible");
        ui.Until(() => ui.Visible("signals.summary").Name.Contains($"{expected} plotted here", StringComparison.OrdinalIgnoreCase)
            ? "plotted" : null, "all files' signals plotted");
    }

    /// <summary>Presses Remove on the n-th source entry (the aggregate "All traces" entry has no Remove).</summary>
    private static void RemoveEntry(GuiSession ui, int index)
    {
        ui.Navigate("nav.trace");
        var expander = ui.Visible("trace.workspaceFiles").Patterns.ExpandCollapse.Pattern;
        if (expander.ExpandCollapseState.Value != ExpandCollapseState.Expanded) expander.Expand();
        var buttons = ui.Until(() =>
        {
            var found = ui.Main.FindAllDescendants(cf => cf.ByAutomationId("trace.workspaceRemove"))
                .Where(button => button.IsEnabled && !button.IsOffscreen).ToArray();
            return found.Length > index ? found : null;
        }, "Remove buttons of the workspace entries");
        buttons[index].Press();
    }
}
