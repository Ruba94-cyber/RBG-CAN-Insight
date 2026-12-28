using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>Nothing may cover or move the content: overlays stay off the tables and texts are translated.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiLayoutStabilityTests
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

    [Fact]
    public void FoldedNextStepsSitsOnTheStatusBar_AndCoversNoContent()
    {
        using var ui = new GuiSession(showNextSteps: true);
        ui.Click("dashboard.openDemo");
        ui.AwaitStatus("Trace loaded:");
        ui.Navigate("nav.uds"); // choosing a page folds the card
        var panel = ui.Visible("nextSteps.panel").BoundingRectangle;
        var status = ui.Visible("app.status").BoundingRectangle;
        var grid = ui.Main.FindAllDescendants(c => c.ByControlType(ControlType.DataGrid))
            .Where(g => !g.IsOffscreen).Select(g => g.BoundingRectangle).ToArray();
        Assert.NotEmpty(grid);
        Assert.All(grid, g => Assert.True(g.Bottom <= panel.Top, $"card {panel} covers a table {g}"));
        Assert.True(status.Right <= panel.Left, $"card {panel} covers the status text {status}");
    }

    [Theory]
    [InlineData("nav.matrix", "matrix.grid")]
    [InlineData("nav.byteMatrix", "byteMatrix.grid")]
    public void SelectingTheLastRowKeepsItInViewWhenTheDetailPanelOpens(string page, string gridId)
    {
        using var ui = new GuiSession();
        ui.ResizeTo(1100, 700);
        ui.Click("dashboard.openDemo");
        ui.AwaitStatus("Trace loaded:");
        ui.Navigate(page);
        var grid = ui.Visible(gridId);
        AutomationElement[] Rows() => grid.FindAllChildren(c => c.ByControlType(ControlType.DataItem));
        var last = ui.Until(() => Rows().LastOrDefault(r => !r.IsOffscreen), "a visible row");
        last.Patterns.SelectionItem.Pattern.Select();
        Thread.Sleep(800);
        var box = grid.BoundingRectangle;
        var row = last.BoundingRectangle;
        Assert.False(last.IsOffscreen);
        Assert.True(row.Bottom <= box.Bottom + 2 && row.Top >= box.Top, $"selected row {row} left the table {box}");
    }

    [Fact]
    public void PickingADbcMessageDoesNotMoveTheTables()
    {
        using var ui = new GuiSession();
        ui.Click("dashboard.openDemo");
        ui.AwaitStatus("Trace loaded:");
        ui.Navigate("nav.dbc");
        Thread.Sleep(1500);
        var grid = ui.Visible("dbc.messagesGrid");
        var before = ui.Visible("dbc.signalsGrid").BoundingRectangle;
        var top = grid.BoundingRectangle;
        var row = ui.Until(() => grid.FindAllChildren(c => c.ByControlType(ControlType.DataItem)).Skip(1).FirstOrDefault(), "a message row");
        row.Patterns.SelectionItem.Pattern.Select();
        Thread.Sleep(800);
        Assert.Equal(top, grid.BoundingRectangle);
        Assert.Equal(before, ui.Visible("dbc.signalsGrid").BoundingRectangle);
    }

    [Fact]
    public void WorkingOutsideTheUnfoldedNextStepsFoldsIt()
    {
        using var ui = new GuiSession(showNextSteps: true);
        ui.Click("dashboard.openDemo");
        ui.AwaitStatus("Trace loaded:");
        ui.Navigate("nav.uds");
        ui.Navigate("nav.trace");
        bool Unfolded() => ui.Find("nextSteps.dismiss") is { } button && !button.IsOffscreen;
        ui.Until(() => Unfolded() ? null : "folded", "card folded by the page choice");
        ui.Click("nextSteps.toggle");
        ui.Until(() => Unfolded() ? "open" : null, "card unfolds");
        ui.Visible("trace.grid").Focus();
        ui.PressKey(0x28); // Down arrow in the table
        ui.Until(() => Unfolded() ? null : "folded", "card folds");
    }

    [Fact]
    public void ControlNamesFollowTheItalianInterface()
    {
        using var ui = new GuiSession(languageIndex: 1);
        ui.Navigate("nav.dbc");
        Assert.Equal("Cerca nel catalogo DBC", ui.Visible("dbc.search").Name);
    }

    [Theory]
    [InlineData("nav.matrix", "matrix.grid")]
    [InlineData("nav.byteMatrix", "byteMatrix.grid")]
    public void PickingARowDoesNotShrinkTheMatrix(string page, string gridId)
    {
        using var ui = new GuiSession();
        ui.Click("dashboard.openDemo");
        ui.AwaitStatus("Trace loaded:");
        ui.Navigate(page);
        Thread.Sleep(800);
        var grid = ui.Visible(gridId);
        var before = grid.BoundingRectangle;
        var row = ui.Until(() => grid.FindAllChildren(c => c.ByControlType(ControlType.DataItem)).FirstOrDefault(), "a row");
        row.Patterns.SelectionItem.Pattern.Select();
        Thread.Sleep(800);
        Assert.Equal(before, grid.BoundingRectangle);
    }

    [Theory]
    [InlineData("nav.signals")]
    [InlineData("nav.statistics")]
    public void ATallPageDoesNotScroll(string page)
    {
        using var ui = new GuiSession();
        ui.ResizeTo(2400, 1560);
        ui.Click("dashboard.openDemo");
        ui.AwaitStatus("Trace loaded:");
        ui.Navigate(page);
        Thread.Sleep(800);
        var pageScroll = ui.Main.FindAllDescendants(c => c.ByControlType(ControlType.Pane))
            .Where(p => !p.IsOffscreen && p.Patterns.Scroll.IsSupported && p.Patterns.Scroll.Pattern.VerticallyScrollable.ValueOrDefault)
            .ToArray();
        Assert.Empty(pageScroll);
    }

    [Fact]
    public void EscClosesASecondaryWindow_ButNotTheMainWindow()
    {
        using var ui = new GuiSession();
        ui.Click("dashboard.openDemo");
        ui.AwaitStatus("Trace loaded:");
        ui.Navigate("nav.dbc");
        ui.Click("dbc.openInspector");
        var inspector = ui.WindowWithTitle("DBC signal inspector");
        inspector.Focus();
        ui.PressKey(0x1B);
        ui.Until(() => ui.IsWindowOpen("DBC signal inspector") ? null : "closed", "Esc closes the inspector");
        ui.Until(() => GetForegroundWindow() == ui.Main.Properties.NativeWindowHandle.Value ? "back" : null,
            "the caller is in front again");
        ui.Main.Focus();
        ui.PressKey(0x1B);
        Thread.Sleep(500);
        Assert.NotNull(ui.Visible("nav.dbc"));
    }

    [Fact]
    public void ComputedTextsFollowTheItalianInterface()
    {
        using var ui = new GuiSession(languageIndex: 1);
        bool Shows(string part) => ui.Main.FindAllDescendants(c => c.ByControlType(ControlType.Text).Or(c.ByControlType(ControlType.Edit)))
            .Any(e => (e.Properties.Name.ValueOrDefault ?? "").Contains(part, StringComparison.Ordinal) ||
                      (e.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault ?? "").Contains(part, StringComparison.Ordinal));
        ui.Navigate("nav.signals");
        ui.Until(() => Shows("Nessun segnale registrato caricato.") ? "ok" : null, "empty signal timeline in Italian");
        ui.Click("nav.dashboard");
        ui.Click("dashboard.openDemo");
        ui.AwaitAnyStatus("DBC");
        ui.Navigate("nav.mapping");
        ui.Until(() => Shows("DID visti nella traccia aperta") ? "ok" : null, "catalogue status in Italian");
        ui.Navigate("nav.events");
        ui.Click("insight.tab.dtc");
        ui.Until(() => Shows("UDS 0x012300 su ECU 0") ? "ok" : null, "DTC story header in Italian",
            timeoutDetail: () => ui.Visible("dtc.detailText").Name);
    }
}
