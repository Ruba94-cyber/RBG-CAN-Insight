using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>On every table page the picked row and the scroll position survive sorting, filtering and a visit to
/// another page.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiTableStateTests
{
    // No search for UDS, Signals and Byte Matrix: their view models decide what stays selected when the list changes.
    private static readonly (string Page, string? Tab, string Grid, string? Search)[] Tables =
    [
        ("nav.trace", null, "trace.grid", "trace.search"),
        ("nav.uds", null, "uds.conversationsGrid", null),
        ("nav.events", null, "events.grid", "events.search"),
        ("nav.events", "insight.tab.dtc", "dtc.grid", null),
        ("nav.dbc", null, "dbc.signalsGrid", "dbc.search"),
        ("nav.signals", null, "signals.grid", null),
        ("nav.matrix", null, "matrix.grid", "matrix.search"),
        ("nav.byteMatrix", null, "byteMatrix.grid", null),
        ("nav.statistics", null, "statistics.grid", "statistics.search"),
        ("nav.mapping", null, "mapping.grid", "mapping.search"),
    ];

    private static AutomationElement[] Rows(AutomationElement grid) =>
        grid.FindAllChildren(c => c.ByControlType(ControlType.DataItem));

    private static string Key(AutomationElement row) => string.Join("|", row
        .FindAllDescendants(c => c.ByControlType(ControlType.Text)).Select(e => e.Properties.Name.ValueOrDefault));

    private static string Selected(AutomationElement grid)
    {
        var row = Rows(grid).FirstOrDefault(r => r.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true);
        return row is null ? "(none)" : Key(row);
    }

    private static double Scroll(AutomationElement grid) =>
        grid.Patterns.Scroll.PatternOrDefault is { } scroll && scroll.VerticallyScrollable.ValueOrDefault
            ? Math.Round(scroll.VerticalScrollPercent.ValueOrDefault) : 0;

    [Fact]
    public void SelectionAndScrollSurviveSortFilterAndPageChange()
    {
        using var ui = new GuiSession();
        ui.ResizeTo(2200, 1300);
        ui.Click("dashboard.openDemo");
        ui.AwaitStatus("Trace loaded:");
        var failures = new List<string>();
        foreach (var table in Tables)
        {
            var name = table.Grid;
            void Open()
            {
                ui.Navigate(table.Page);
                if (table.Tab is not null) ui.Click(table.Tab);
                Thread.Sleep(400);
            }
            try
            {
                Open();
                var grid = ui.Visible(table.Grid);
                var rows = ui.Until(() => Rows(grid) is { Length: > 0 } found ? found : null, "rows of " + name);
                var pick = rows[Math.Min(1, rows.Length - 1)];
                pick.Patterns.SelectionItem.Pattern.Select();
                Thread.Sleep(500);
                var key = Selected(grid);
                var position = Scroll(grid);

                ui.Navigate("nav.dashboard");
                Open();
                grid = ui.Visible(table.Grid);
                if (Selected(grid) != key) failures.Add($"{name} page change: selection {key} -> {Selected(grid)}");
                if (Math.Abs(Scroll(grid) - position) > 2) failures.Add($"{name} page change: scroll {position} -> {Scroll(grid)}");

                var header = grid.FindAllDescendants(c => c.ByControlType(ControlType.HeaderItem))
                    .Where(h => !h.IsOffscreen && h.Patterns.Invoke.IsSupported).Skip(1).FirstOrDefault();
                if (header is not null)
                {
                    header.Patterns.Invoke.Pattern.Invoke();
                    Thread.Sleep(600);
                    if (Selected(grid) != key) failures.Add($"{name} sort: selection {key} -> {Selected(grid)}");
                }

                if (table.Search is not null)
                {
                    var first = key.Split('|').FirstOrDefault(part => part.Length > 2) ?? key;
                    ui.Fill(table.Search, "zzzz");
                    Thread.Sleep(700);
                    ui.Fill(table.Search, "");
                    Thread.Sleep(900);
                    grid = ui.Visible(table.Grid);
                    if (Selected(grid) != key) failures.Add($"{name} filter cleared: selection {key} -> {Selected(grid)}");
                }
            }
            catch (Exception ex) { failures.Add($"{name}: {ex.Message}"); }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
