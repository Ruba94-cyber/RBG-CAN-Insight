using System.Text;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>Reorderable and resizable panels inside the Trace, Signals and DBC Manager views. Moving a panel
/// must persist across a restart, "Reset layout" restores the defaults, and a move must not disturb the
/// scroll position of the frame grid. Runs only on an interactive Windows desktop with the built WPF application.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiPanelLayoutTests
{
    private static double Top(GuiSession ui, string view, string panel) =>
        ui.Visible($"layout.moveDown.{view}.{panel}").BoundingRectangle.Top;

    private static void AssertOrder(GuiSession ui, string view, params string[] panelsTopToBottom)
    {
        var tops = panelsTopToBottom.Select(p => Top(ui, view, p)).ToArray();
        for (var i = 1; i < tops.Length; i++)
            Assert.True(tops[i - 1] < tops[i], $"{panelsTopToBottom[i - 1]} should be above {panelsTopToBottom[i]} in {view}");
    }

    [Fact]
    public void MovingATracePanelDownPersistsAcrossARestart()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.trace");
        AssertOrder(ui, "trace", "tools", "overview", "frames");

        ui.Click("layout.moveDown.trace.tools");
        AssertOrder(ui, "trace", "overview", "tools", "frames");

        ui.Reopen();
        ui.Navigate("nav.trace");
        AssertOrder(ui, "trace", "overview", "tools", "frames");
    }

    [Fact]
    public void ResetLayoutRestoresTheDefaultOrderAndKeepsItAfterARestart()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.trace");
        ui.Click("layout.moveDown.trace.tools");
        ui.Click("layout.moveDown.trace.tools");
        AssertOrder(ui, "trace", "overview", "frames", "tools");

        ui.Click("layout.reset.trace");
        AssertOrder(ui, "trace", "tools", "overview", "frames");

        ui.Reopen();
        ui.Navigate("nav.trace");
        AssertOrder(ui, "trace", "tools", "overview", "frames");
    }

    [Fact]
    public void ReorderingKeepsTheFrameGridScrollPosition()
    {
        using var ui = new GuiSession();
        var tracePath = Path.Combine(ui.Root, "layout-scroll.asc");
        var text = new StringBuilder("date Tue Jul 07 10:00:00.000 2026\nbase hex  timestamps absolute\ninternal events logged\n");
        for (var i = 0; i < 600; i++)
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"{i * 0.01:F6} 1 100 Rx d 8 {i & 0xFF:X2} 00 00 00 00 00 00 00\n");
        File.WriteAllText(tracePath, text.ToString());

        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(tracePath);
        ui.AwaitStatus("Trace loaded:");
        ui.ShowAllTraceFrames();
        ui.Visible("trace.grid").Patterns.Scroll.Pattern.SetScrollPercent(-1, 50);
        var before = ui.Visible("trace.grid").Patterns.Scroll.Pattern.VerticalScrollPercent.Value;
        var size = ui.Visible("trace.grid").BoundingRectangle;

        ui.Click("layout.moveDown.trace.overview");
        ui.Click("layout.moveUp.trace.frames");
        var grid = ui.Visible("trace.grid");
        Assert.Equal(before, grid.Patterns.Scroll.Pattern.VerticalScrollPercent.Value);
        Assert.Equal(size.Width, grid.BoundingRectangle.Width);
        Assert.Equal(size.Height, grid.BoundingRectangle.Height);
    }

    [Fact]
    public void SignalsAndDbcManagerPanelsCanBeReorderedAndReset()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.signals");
        AssertOrder(ui, "signals", "toolbars", "plot", "list");
        ui.Click("layout.moveUp.signals.list");
        AssertOrder(ui, "signals", "toolbars", "list", "plot");
        ui.Click("layout.reset.signals");
        AssertOrder(ui, "signals", "toolbars", "plot", "list");

        ui.Navigate("nav.dbc");
        ui.Click("layout.moveUp.dbc.catalog");
        ui.Visible("dbc.load"); // existing controls stay reachable after a move
        ui.Click("layout.reset.dbc");
    }

    private static void DragSplitter(GuiSession ui, string id, int deltaY)
    {
        var splitter = ui.Visible(id);
        GuiSession.ScrollIntoView(splitter);
        var rect = splitter.BoundingRectangle;
        var start = new System.Drawing.Point((int)(rect.Left + rect.Width / 2), (int)(rect.Top + rect.Height / 2));
        FlaUI.Core.Input.Mouse.Drag(start, new System.Drawing.Point(start.X, start.Y + deltaY));
    }

    [Fact]
    public void TraceOverviewSplitterResizesTheStripAndTheFrameTable()
    {
        using var ui = new GuiSession();
        ui.ResizeTo(1400, 900);
        ui.Navigate("nav.trace");
        var framesHeaderBefore = ui.VisibleAfterScroll("layout.moveDown.trace.frames").BoundingRectangle.Top;
        var gridBefore = ui.Visible("trace.grid").BoundingRectangle.Height;

        DragSplitter(ui, "layout.splitter.trace.overview", 40);

        // The panel itself resizes: the frames panel starts lower and the grid is shorter (no blank gap).
        var framesHeaderAfter = ui.VisibleAfterScroll("layout.moveDown.trace.frames").BoundingRectangle.Top;
        Assert.True(framesHeaderAfter - framesHeaderBefore >= 20, "frames panel should move down with the strip");
        ui.Until(() => gridBefore - ui.Visible("trace.grid").BoundingRectangle.Height >= 20 ? "shrunk" : null,
            "frame table shrinks after the splitter drag");
    }

    [Fact]
    public void SignalsListSplitterResizesTheWatchListPanel()
    {
        using var ui = new GuiSession();
        ui.ResizeTo(1400, 900);
        ui.Navigate("nav.signals");
        var headerBefore = ui.VisibleAfterScroll("layout.moveDown.signals.list").BoundingRectangle.Top;

        DragSplitter(ui, "layout.splitter.signals.list", -40);

        var headerAfter = ui.VisibleAfterScroll("layout.moveDown.signals.list").BoundingRectangle.Top;
        Assert.True(headerBefore - headerAfter >= 20, "watch list panel should grow upwards");
    }
}
