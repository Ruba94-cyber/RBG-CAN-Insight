using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>The Dashboard list of loaded files with per-file Remove and Remove all, and the right-click source
/// menus. Runs only on an interactive Windows desktop.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiSourceListTests
{
    [Fact]
    public void DashboardListsEveryFileAndRemovesOneWithUndo()
    {
        using var ui = new GuiSession();
        LoadFiles(ui, 3);
        ui.Navigate("nav.dashboard");
        Assert.Equal(3, SourceRows(ui).Length);

        var remove = ui.Main.FindAllDescendants(cf => cf.ByAutomationId("dashboard.removeSource"))
            .Where(button => button.IsEnabled && !button.IsOffscreen).ToArray();
        Assert.Equal(3, remove.Length);
        remove[1].Press();
        ui.AwaitStatus("Removed 1 file");
        ui.Until(() => SourceRows(ui).Length == 2 ? "two left" : null, "list shrinks to two files");
        Assert.Contains("Removed 1 file", ui.Visible("notice.text").Name, StringComparison.Ordinal);

        ui.Click("notice.action");
        ui.AwaitStatus("Restored 1 removed file");
        ui.Until(() => SourceRows(ui).Length == 3 ? "three" : null, "Undo restores the list");
    }

    [Fact]
    public void RemoveAllEmptiesTheListAndKeepsTheLayoutStable()
    {
        using var ui = new GuiSession();
        LoadFiles(ui, 2);
        ui.Navigate("nav.dashboard");
        ui.VisibleAfterScroll("dashboard.sources");
        // Measured relative to the card, never in absolute screen coordinates: the page may be scrolled.
        double Offset() => ui.Visible("dashboard.removeAll").BoundingRectangle.Top - ui.Visible("dashboard.sources").BoundingRectangle.Top;
        var before = Offset();
        ui.Click("dashboard.removeAll");
        ui.AwaitStatus("Removed 2 files");
        ui.Until(() => SourceRows(ui).Length == 0 ? "empty" : null, "list emptied");
        // Two UIA rectangles are rounded independently to device pixels, so allow a 1-2 px rounding difference;
        // a real layout shift (the card collapsing or the list moving) would be tens of pixels.
        Assert.InRange(Offset(), before - 2, before + 2);
        Assert.False(ui.Visible("dashboard.removeAll").IsEnabled);

        ui.Click("notice.action");
        ui.AwaitStatus("Restored 2 removed files");
        ui.Until(() => SourceRows(ui).Length == 2 ? "two" : null, "Undo restores both files");
    }

    [Fact]
    public void RightClickOnADashboardFileShowsOnlyThatFile()
    {
        using var ui = new GuiSession();
        LoadFiles(ui, 2);
        ui.Navigate("nav.dashboard");
        var row = SourceRow(ui, 1);
        GuiSession.ScrollIntoView(row);
        row.RightClick();
        ui.Visible("source.menuShowOnly").Patterns.Invoke.Pattern.Invoke();
        ui.AwaitStatus("Trace rows focused on");
        ui.Navigate("nav.trace");
        ui.Visible("trace.sourceFocusStatus");
    }

    [Fact]
    public void RightClickOnADashboardFileCanRemoveIt()
    {
        using var ui = new GuiSession();
        LoadFiles(ui, 2);
        ui.Navigate("nav.dashboard");
        var row = SourceRow(ui, 0);
        GuiSession.ScrollIntoView(row);
        row.RightClick();
        ui.Visible("source.menuRemove").Patterns.Invoke.Pattern.Invoke();
        ui.AwaitStatus("Removed 1 file");
        ui.Until(() => SourceRows(ui).Length == 1 ? "one left" : null, "list shrinks");
    }

    [Fact]
    public void TraceRowMenuRemovesTheFileOfThatRow()
    {
        using var ui = new GuiSession();
        LoadFiles(ui, 2);
        ui.Navigate("nav.trace");
        ui.ShowAllTraceFrames();
        var row = ui.Until(() => ui.Visible("trace.grid").FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem))
            .FirstOrDefault(item => !item.IsOffscreen), "a visible trace row");
        row.RightClick();
        ui.Visible("source.menuRemove").Patterns.Invoke.Pattern.Invoke();
        ui.AwaitStatus("Removed 1 file");
    }

    /// <summary>The rows are ListBoxItems (real UIA peers) of the "dashboard.sources" list; they are not filtered by
    /// on-screen position because the list scrolls inside its card.</summary>
    private static AutomationElement[] SourceRows(GuiSession ui) =>
        ui.Visible("dashboard.sources").FindAllDescendants(cf => cf.ByAutomationId("dashboard.sourceRow"));

    private static AutomationElement SourceRow(GuiSession ui, int index) =>
        ui.Until(() => SourceRows(ui) is { } rows && rows.Length > index ? rows[index] : null,
            "dashboard source row " + index);

    private static void LoadFiles(GuiSession ui, int count)
    {
        ui.Navigate("nav.dbc");
        ui.Click("dbc.load");
        ui.ChooseFile(ui.DbcPath);
        ui.AwaitStatus("1 DBC");
        var paths = new List<string>();
        for (var i = 0; i < count; i++)
        {
            var path = Path.Combine(ui.Root, $"sourcelist-{i}.asc");
            File.Copy(ui.TracePath, path);
            paths.Add(path);
        }

        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFiles(paths.ToArray());
        ui.WindowWithTitle("Merge mode").FindFirstDescendant(cf => cf.ByAutomationId("merge.ok"))!
            .Patterns.Invoke.Pattern.Invoke();
        ui.AwaitStatus("Trace loaded:");
    }
}
