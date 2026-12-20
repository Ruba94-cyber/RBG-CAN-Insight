using FlaUI.Core.Definitions;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>Ghost rows in "Latest per ID": the replaced frame of an ID stays as a greyed row directly
/// below its latest row. With the synthetic fixture trace (end at 0.51 s) the latest rows are 0x100, 0x200,
/// 0x7E0 and 0x7E8; 0x100 (changed at 0.2 s) and 0x7E8 (changed at 0.51 s) each get one ghost. 0x7E0 repeats an
/// identical payload and 0x200 has a single frame, so neither gets one.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiGhostRowsTests
{
    private static int GridRowCount(GuiSession ui) =>
        ui.Visible("trace.grid").FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem)).Length;

    private static void LoadFixture(GuiSession ui)
    {
        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(ui.TracePath);
        ui.AwaitStatus("Trace loaded:");
    }

    [Fact]
    public void GhostRowsAppearBelowTheReplacedLatestRows()
    {
        using var ui = new GuiSession(ghostSeconds: 2);
        LoadFixture(ui);
        ui.Until(() => GridRowCount(ui) == 6 ? "4 real + 2 ghost rows" : null, "ghost rows displayed");
    }

    [Fact]
    public void GhostOptionOffRemovesGhostRows()
    {
        using var ui = new GuiSession(ghostSeconds: 2);
        LoadFixture(ui);
        ui.Until(() => GridRowCount(ui) == 6 ? "ghosts" : null, "ghost rows displayed");
        ui.Visible("trace.ghostSeconds").AsComboBox().Select(0); // Off
        ui.Until(() => GridRowCount(ui) == 4 ? "no ghosts" : null, "ghost rows removed");
    }

    [Fact]
    public void GhostOptionIsOnlyEnabledInLatestPerId()
    {
        using var ui = new GuiSession(ghostSeconds: 2);
        LoadFixture(ui);
        Assert.True(ui.Visible("trace.ghostSeconds").IsEnabled);
        ui.ShowAllTraceFrames();
        Assert.False(ui.Visible("trace.ghostSeconds").IsEnabled);
    }

    [Fact]
    public void AllFramesViewHasNoGhostRowsAndKeepsTheFullFrameCount()
    {
        using var ui = new GuiSession(ghostSeconds: 2);
        LoadFixture(ui);
        ui.ShowAllTraceFrames();
        ui.Until(() => GridRowCount(ui) == 8 ? "8 frames" : null, "all frames listed without ghosts");
    }

    [Fact]
    public void ClickingAGhostRowDoesNotSelectIt()
    {
        using var ui = new GuiSession(ghostSeconds: 2);
        LoadFixture(ui);
        ui.Until(() => GridRowCount(ui) == 6 ? "ghosts" : null, "ghost rows displayed");
        var rows = ui.Visible("trace.grid").FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem));
        rows[1].Click(); // directly below the latest 0x100 row: the ghost
        var ghost = ui.Visible("trace.grid").FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem))[1];
        Assert.False(ghost.Patterns.SelectionItem.IsSupported &&
            ghost.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault);
    }

    [Fact]
    public async Task ExportVisibleLeavesGhostFramesOut()
    {
        using var ui = new GuiSession(ghostSeconds: 2);
        LoadFixture(ui);
        ui.Until(() => GridRowCount(ui) == 6 ? "ghosts" : null, "ghost rows displayed");
        var destination = Path.Combine(ui.Root, "latest-export.asc");
        ui.Click("trace.exportVisible");
        ui.ChooseFile(destination);
        ui.AwaitExport(destination);
        var text = await File.ReadAllTextAsync(destination);
        Assert.Contains("3C 30", text, StringComparison.OrdinalIgnoreCase);   // latest 0x100 payload
        Assert.DoesNotContain("37 28", text, StringComparison.OrdinalIgnoreCase); // its ghost (replaced frame)
        Assert.DoesNotContain("05 32", text, StringComparison.OrdinalIgnoreCase); // ghost of 0x7E8
    }
}
