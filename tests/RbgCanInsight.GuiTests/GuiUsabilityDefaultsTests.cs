using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>Defaults for new sessions: Trace opens in "Latest per ID" and the plot opens fit-all.
/// Saved configurations keep their own stored values.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiUsabilityDefaultsTests
{
    [Fact]
    public void TraceOpensInLatestPerIdByDefault()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.trace");
        var mode = ui.Visible("trace.viewMode").AsComboBox();
        Assert.Equal("Latest per ID", mode.SelectedItem.Name);
    }

    [Fact]
    public void ShowAllTraceFramesSwitchesTheTraceViewToAllFrames()
    {
        using var ui = new GuiSession();
        ui.ShowAllTraceFrames();
        Assert.Equal("All frames", ui.Visible("trace.viewMode").AsComboBox().SelectedItem.Name);
    }

    [Fact]
    public void AggregateStatusNamesTheLatestPerIdTraceView()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.dataStudio");
        ui.Click("studio.openRecords");
        ui.ChooseFile(ui.TracePath);
        ui.AwaitStatus("Trace loaded:");
        ui.Click("studio.results");
        ui.Visible("studio.aggregatePanel").Patterns.ExpandCollapse.Pattern.Expand();
        ui.Click("studio.aggregateRun");
        ui.Until(() => ui.Find("studio.aggregateStatus")?.Name.Contains(
                "(Trace view: Latest per ID)", StringComparison.Ordinal) == true ? "named" : null,
            "aggregate status names the Trace view mode", 60);
    }

    [Fact]
    public void PlotOpensFitAllByDefault()
    {
        using var ui = new GuiSession();
        LoadSignals(ui);
        ui.Navigate("nav.signals");
        Assert.Equal("0", ui.Text("signals.windowSeconds"));
    }

    [Fact]
    public void ConfigurationWith30SecondsRestoresThirty()
    {
        using var ui = new GuiSession();
        LoadSignals(ui);
        ui.Navigate("nav.signals");
        ui.Click("signals.plotVisible");
        ui.Until(() => ui.Visible("signals.summary").Name.Contains("plotted here", StringComparison.OrdinalIgnoreCase)
            ? "curves plotted" : null, "plotted signals");
        ui.Fill("signals.windowSeconds", "30");
        ui.Click("signals.tail"); // commits the LostFocus binding
        Assert.Equal("30", ui.Text("signals.windowSeconds"));

        var configPath = Path.Combine(ui.Root, "window30.rbgconfig");
        ui.Navigate("nav.dashboard");
        OpenUtilities(ui, "utilities.saveAnalysisConfiguration");
        ui.Click("utilities.saveAnalysisConfiguration");
        ui.ChooseFile(configPath);
        ui.AwaitStatus("Saved");
        Assert.True(File.Exists(configPath));

        ui.Navigate("nav.signals");
        ui.Fill("signals.windowSeconds", "0");
        ui.Click("signals.tail");
        Assert.Equal("0", ui.Text("signals.windowSeconds"));

        ui.Navigate("nav.dashboard");
        OpenUtilities(ui, "utilities.loadAnalysisConfiguration");
        ui.Click("utilities.loadAnalysisConfiguration");
        ui.ChooseFile(configPath);
        var preview = ui.WindowWithTitle("Preview analysis configuration");
        preview.FindFirstDescendant(cf => cf.ByAutomationId("analysisConfiguration.preview.apply"))!.Press();
        ui.AwaitStatus("Applied");
        ui.Navigate("nav.signals");
        Assert.Equal("30", ui.Text("signals.windowSeconds"));
    }

    [Fact]
    public void FitButtonReturnsToTheWholeTrace()
    {
        using var ui = new GuiSession();
        LoadSignals(ui);
        PlotOne(ui, "EngCoolantTemp");
        SetWindow(ui, "0.1");
        ui.Click("signals.fit");
        Assert.Equal("0", ui.Text("signals.windowSeconds"));
        Assert.Equal("view:fit", ViewStatus(ui));
    }

    [Fact]
    public void AddingSignalsKeepsARestrictedWindow()
    {
        using var ui = new GuiSession();
        LoadSignals(ui);
        PlotOne(ui, "EngCoolantTemp");
        SetWindow(ui, "0.1");
        ui.Fill("signals.search", "EngineLoad");
        ui.Until(() => ui.Visible("signals.grid")
            .FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem)).Length == 1
            ? "one signal" : null, "filter second signal");
        ui.Click("signals.plotVisible");
        ui.Until(() => ui.Visible("signals.summary").Name.Contains("2 plotted here", StringComparison.OrdinalIgnoreCase)
            ? "two curves" : null, "second curve added");
        Assert.Equal("0.1", ui.Text("signals.windowSeconds"));
    }

    [Fact]
    public void PlotVisibleKeepsWheelZoom()
    {
        using var ui = new GuiSession();
        LoadSignals(ui);
        PlotOne(ui, "EngCoolantTemp");
        var zoomed = WheelZoom(ui);
        ui.Fill("signals.search", "EngineLoad");
        ui.Until(() => ui.Visible("signals.grid")
            .FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem)).Length == 1
            ? "one signal" : null, "filter second signal");
        ui.Click("signals.plotVisible");
        ui.Until(() => ui.Visible("signals.summary").Name.Contains("2 plotted here", StringComparison.OrdinalIgnoreCase)
            ? "two curves" : null, "second curve added");
        Assert.Equal(zoomed, ViewStatus(ui));
    }

    [Fact]
    public void AddingASeriesWithPlotSelectedKeepsWheelZoom()
    {
        using var ui = new GuiSession();
        LoadSignals(ui);
        PlotOne(ui, "EngCoolantTemp");
        var zoomed = WheelZoom(ui);
        ui.Fill("signals.search", "EngineLoad");
        ui.Until(() => ui.Visible("signals.grid")
            .FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem)).Length == 1
            ? "one signal" : null, "filter second signal");
        ui.Visible("signals.grid").FindFirstDescendant(cf => cf.ByControlType(ControlType.DataItem))!.Press();
        ui.Click("signals.plotSelected");
        ui.Until(() => ui.Visible("signals.summary").Name.Contains("2 plotted here", StringComparison.OrdinalIgnoreCase)
            ? "two curves" : null, "second curve added");
        Assert.Equal(zoomed, ViewStatus(ui));
    }

    [Fact]
    public void DoubleClickOnThePlotFitsTheWholeTrace()
    {
        using var ui = new GuiSession();
        LoadSignals(ui);
        PlotOne(ui, "EngCoolantTemp");
        SetWindow(ui, "0.1");
        WheelZoom(ui);
        var bounds = ui.Visible("signals.chart").BoundingRectangle;
        // Upper-left area of the plot, away from the on-screen keyboard and legend.
        var x = (int)(bounds.Left + bounds.Width * 0.15);
        var y = (int)(bounds.Top + bounds.Height * 0.15);
        ui.Until(() =>
        {
            Mouse.MoveTo(x, y);
            Mouse.DoubleClick(FlaUI.Core.Input.MouseButton.Left);
            return ViewStatus(ui) == "view:fit" ? "fit" : null;
        }, "double-click returns the plot to fit");
        Assert.Equal("0", ui.Text("signals.windowSeconds"));
    }

    private static string ViewStatus(GuiSession ui) =>
        ui.Visible("signals.chart").Properties.ItemStatus.ValueOrDefault ?? "";

    private static void SetWindow(GuiSession ui, string seconds)
    {
        ui.Fill("signals.windowSeconds", seconds);
        ui.Click("signals.tail"); // moving focus commits the LostFocus binding
        Assert.Equal(seconds, ui.Text("signals.windowSeconds"));
    }

    private static string WheelZoom(GuiSession ui)
    {
        var bounds = ui.Visible("signals.chart").BoundingRectangle;
        var x = (int)(bounds.Left + bounds.Width * 0.5);
        var y = (int)(bounds.Top + bounds.Height * 0.5);
        return ui.Until(() =>
        {
            Mouse.MoveTo(x, y);
            Mouse.Scroll(1);
            var status = ViewStatus(ui);
            return status.StartsWith("view:", StringComparison.Ordinal) && status != "view:fit" ? status : null;
        }, "mouse wheel zooms the plot");
    }

    private static void PlotOne(GuiSession ui, string signal)
    {
        ui.Navigate("nav.signals");
        ui.Fill("signals.search", signal);
        ui.Until(() => ui.Visible("signals.grid")
            .FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem)).Length == 1
            ? "one signal" : null, "filter " + signal);
        ui.Click("signals.plotVisible");
        ui.Until(() => ui.Visible("signals.summary").Name.Contains("1 plotted here", StringComparison.OrdinalIgnoreCase)
            ? "one curve" : null, "first curve plotted");
    }

    private static void LoadSignals(GuiSession ui)
    {
        ui.Navigate("nav.dbc");
        ui.Click("dbc.load");
        ui.ChooseFile(ui.DbcPath);
        ui.AwaitStatus("1 DBC");
        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(ui.TracePath);
        ui.AwaitStatus("Trace loaded:");
    }

    private static void OpenUtilities(GuiSession ui, string buttonId)
    {
        ui.Visible("utilities.panel").Patterns.ExpandCollapse.Pattern.Expand();
        var button = ui.Until(() => ui.Find(buttonId), "visible utility button " + buttonId);
        if (button.IsOffscreen)
            button.Patterns.ScrollItem.Pattern.ScrollIntoView();
        Assert.False(button.IsOffscreen);
    }
}
