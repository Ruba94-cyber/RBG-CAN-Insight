using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>Event strip above the signals plot. The default synthetic trace holds two UDS exchanges, so the strip shows
/// request/response marks; a trace without diagnostics must show no strip. Coordinates are relative to the strip's own
/// bounds (its automation status lists group offsets), every wait is bounded and polls a condition.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiPlotEventStripTests
{
    private const string PlainTrace = """
        date Tue Jul 07 10:00:00.000 2026
        base hex  timestamps absolute
        internal events logged
        0.000000 1 100 Rx d 8 32 20 00 00 00 00 00 00
        0.100000 1 100 Rx d 8 37 28 00 00 00 00 00 00
        0.200000 1 100 Rx d 8 3C 30 00 00 00 00 00 00
        """;

    /// <summary>The plot spans the plotted signal's own samples, and the strip only marks events inside that window.
    /// The default trace sends EngCoolantTemp (0x100) up to 0.2 s while its UDS exchanges start at 0.4 s, so one more
    /// 0x100 sample after them makes the plotted window cover every diagnostic event.</summary>
    private static readonly string StripTrace = Fixtures.Trace.TrimEnd() + "\n0.600000 1 100 Rx d 8 41 28 00 00 00 00 00 00\n";

    [Fact]
    public void StripShowsDiagnosticEventsAndDoesNotMoveThePlot()
    {
        using var ui = new GuiSession();
        LoadAndPlot(ui, StripTrace);
        var strip = ui.Until(() => Status(ui) is { Events: >= 4 } ? ui.Visible("signals.eventStrip") : null,
            "event strip with the UDS events");
        Assert.False(strip.IsOffscreen);
        var plotBounds = ui.Visible("signals.chart").BoundingRectangle;

        // Fit again and re-read: the plot must keep its size and position.
        ui.Click("signals.fit");
        Assert.Equal(plotBounds, ui.Visible("signals.chart").BoundingRectangle);
        Assert.True(Status(ui).Groups >= 1);
    }

    [Fact]
    public void TraceWithoutDiagnosticsShowsNoStrip()
    {
        using var ui = new GuiSession();
        LoadAndPlot(ui, PlainTrace);
        var strip = ui.Find("signals.eventStrip");
        Assert.True(strip is null || strip.IsOffscreen, "no strip expected without events");
        var filter = ui.Find("signals.eventFilter");
        Assert.True(filter is null || filter.IsOffscreen);
    }

    [Fact]
    public void PlainClickKeepsTheSignalsViewAndCtrlClickOpensTheTrace()
    {
        using var ui = new GuiSession();
        LoadAndPlot(ui, StripTrace);
        var strip = ui.Until(() => Status(ui) is { Groups: >= 1 } ? ui.Visible("signals.eventStrip") : null,
            "strip groups");
        var offset = Status(ui).FirstX;

        // The status offsets are device-independent pixels; UIA bounds are physical pixels. The ratio of the two
        // widths is the DPI scale, so the click lands on the mark at any display scaling.
        var bounds = strip.BoundingRectangle;
        var scale = Status(ui).Width > 0 ? bounds.Width / Status(ui).Width : 1.0;
        var x = (int)(bounds.Left + offset * scale);
        var y = (int)(bounds.Top + bounds.Height / 2);
        Mouse.MoveTo(x, y);
        Mouse.Click(FlaUI.Core.Input.MouseButton.Left);
        Assert.False(ui.Visible("signals.chart").IsOffscreen);

        Keyboard.Press(VirtualKeyShort.CONTROL);
        try
        {
            Mouse.MoveTo(x, y);
            Mouse.Click(FlaUI.Core.Input.MouseButton.Left);
        }
        finally
        {
            Keyboard.Release(VirtualKeyShort.CONTROL);
        }
        ui.Until(() => ui.Find("trace.viewMode") is { IsOffscreen: false } mode ? mode : null,
            "Trace opens on Ctrl+click");
    }

    [Fact]
    public void FilterHidesAndRestoresAnEventType()
    {
        using var ui = new GuiSession();
        LoadAndPlot(ui, StripTrace);
        ui.Until(() => Status(ui) is { Groups: >= 1 } ? "groups" : null, "initial groups");
        var total = Status(ui).Events;

        ui.Click("signals.eventFilter");
        SetFilter(ui, "UdsRequest", false);
        SetFilter(ui, "UdsResponse", false);
        ui.Until(() => Status(ui) is { Groups: 0 } ? "hidden" : null, "all marks hidden");
        Assert.Equal(total, Status(ui).Events);

        SetFilter(ui, "UdsRequest", true);
        ui.Until(() => Status(ui) is { Groups: >= 1 } ? "back" : null, "marks restored");
    }

    [Fact]
    public void StripFollowsARestrictedWindow()
    {
        using var ui = new GuiSession();
        LoadAndPlot(ui, StripTrace);
        ui.Until(() => Status(ui) is { Groups: >= 1 } ? "groups" : null, "initial groups");
        var allGroups = Status(ui).Groups;

        // A short window can only show a subset of the marks; the total never changes.
        var total = Status(ui).Events;
        ui.Fill("signals.windowSeconds", "0.1");
        ui.Click("signals.tail"); // moving focus commits the LostFocus binding
        ui.Until(() => Status(ui).Groups <= allGroups ? "subset" : null, "restricted window shows a subset");
        Assert.Equal(total, Status(ui).Events);
        ui.Click("signals.fit");
        ui.Until(() => Status(ui).Groups == allGroups ? "fit restored" : null, "fit shows every group again");
    }

    // ------------------------------------------------------------------ helpers

    private readonly record struct StripStatus(int Events, int Groups, double FirstX, double Width);

    private static StripStatus Status(GuiSession ui)
    {
        var text = ui.Find("signals.eventStrip")?.Properties.ItemStatus.ValueOrDefault ?? "";
        int events = 0, groups = 0;
        double firstX = 0, width = 0;
        foreach (var part in text.Split(';'))
        {
            var pair = part.Split(':', 2);
            if (pair.Length != 2) continue;
            switch (pair[0])
            {
                case "events": int.TryParse(pair[1], out events); break;
                case "groups": int.TryParse(pair[1], out groups); break;
                case "w":
                    double.TryParse(pair[1], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out width);
                    break;
                case "x":
                    var first = pair[1].Split(',')[0];
                    double.TryParse(first, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out firstX);
                    break;
            }
        }
        return new StripStatus(events, groups, firstX, width);
    }

    /// <summary>The filter list lives in a popup (a separate top-level window of the app), so it is searched among the
    /// app's own top-level windows only, never the whole desktop tree.</summary>
    private static void SetFilter(GuiSession ui, string kind, bool enabled)
    {
        var processId = ui.Main.Properties.ProcessId.Value;
        var box = ui.Until(() => ui.Main.Automation.GetDesktop().FindAllChildren()
            .Where(w => w.Properties.ProcessId.ValueOrDefault == processId)
            .Select(w => w.FindFirstDescendant(cf => cf.ByAutomationId("signals.eventFilter." + kind)))
            .FirstOrDefault(e => e is not null), "filter checkbox " + kind);
        var toggle = box.Patterns.Toggle.Pattern;
        var wanted = enabled ? FlaUI.Core.Definitions.ToggleState.On : FlaUI.Core.Definitions.ToggleState.Off;
        if (toggle.ToggleState.Value != wanted)
            toggle.Toggle();
        ui.Until(() => toggle.ToggleState.Value == wanted ? "set" : null, "checkbox state " + kind);
    }

    private static void LoadAndPlot(GuiSession ui, string trace)
    {
        File.WriteAllText(ui.TracePath, trace);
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
