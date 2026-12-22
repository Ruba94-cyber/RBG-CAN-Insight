using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>The "?" button on the signals plot opens a symbol legend without resizing the plot and without
/// interfering with double-click fit or the legend right-click. Waits are bounded; coordinates are
/// relative to the plot's own bounds.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiPlotLegendTests
{
    [Fact]
    public void LegendHelpOpensAndClosesWithoutChangingThePlot()
    {
        using var ui = new GuiSession();
        LoadAndPlot(ui);
        var before = ui.Visible("signals.chart").BoundingRectangle;
        var view = ViewStatus(ui);

        ui.Click("signals.legendHelp");
        ui.Until(() => Status(ui, "signals.legendHelp") == "legend:open" ? "open" : null, "legend opens");
        var after = ui.Visible("signals.chart").BoundingRectangle;
        Assert.Equal(before, after);
        Assert.Equal(view, ViewStatus(ui));

        // Any click outside (here: a spot inside the plot, away from the button) closes it.
        var x = (int)(before.Left + before.Width * 0.4);
        var y = (int)(before.Top + before.Height * 0.5);
        Mouse.MoveTo(x, y);
        Mouse.Click(FlaUI.Core.Input.MouseButton.Left);
        ui.Until(() => Status(ui, "signals.legendHelp") == "legend:closed" ? "closed" : null, "legend closes");
        Assert.Equal(before, ui.Visible("signals.chart").BoundingRectangle);
    }

    [Fact]
    public void DoubleClickStillFitsWithTheLegendButtonPresent()
    {
        using var ui = new GuiSession();
        LoadAndPlot(ui);
        var bounds = ui.Visible("signals.chart").BoundingRectangle;
        var x = (int)(bounds.Left + bounds.Width * 0.5);
        var y = (int)(bounds.Top + bounds.Height * 0.5);
        ui.Until(() =>
        {
            Mouse.MoveTo(x, y);
            Mouse.Scroll(1);
            var status = ViewStatus(ui);
            return status.StartsWith("view:", StringComparison.Ordinal) && status != "view:fit" ? status : null;
        }, "mouse wheel zooms the plot");
        ui.Until(() =>
        {
            Mouse.MoveTo(x, y);
            Mouse.DoubleClick(FlaUI.Core.Input.MouseButton.Left);
            return ViewStatus(ui) == "view:fit" ? "fit" : null;
        }, "double-click returns the plot to fit");
        Assert.Equal("legend:closed", Status(ui, "signals.legendHelp"));
    }

    [Fact]
    public void LegendHelpIsReachableByKeyboardAndNamed()
    {
        using var ui = new GuiSession();
        LoadAndPlot(ui);
        var button = ui.Visible("signals.legendHelp");
        Assert.True(button.Properties.IsKeyboardFocusable.ValueOrDefault);
        Assert.False(string.IsNullOrWhiteSpace(button.Name));
    }

    private static string Status(GuiSession ui, string id) =>
        ui.Visible(id).Properties.ItemStatus.ValueOrDefault ?? "";

    private static string ViewStatus(GuiSession ui) => Status(ui, "signals.chart");

    private static void LoadAndPlot(GuiSession ui)
    {
        ui.Navigate("nav.dbc");
        ui.Click("dbc.load");
        ui.ChooseFile(ui.DbcPath);
        ui.AwaitStatus("1 DBC");
        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(ui.TracePath);
        ui.AwaitStatus("Trace loaded:");
        ui.Navigate("nav.signals");
        ui.Fill("signals.search", "EngCoolantTemp");
        ui.Until(() => ui.Visible("signals.grid")
            .FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem)).Length == 1
            ? "one signal" : null, "filter EngCoolantTemp");
        ui.Click("signals.plotVisible");
        ui.Until(() => ui.Visible("signals.summary").Name.Contains("1 plotted here", StringComparison.OrdinalIgnoreCase)
            ? "one curve" : null, "first curve plotted");
    }
}
