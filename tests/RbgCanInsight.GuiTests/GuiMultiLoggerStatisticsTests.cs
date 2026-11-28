using System.IO.Compression;
using FlaUI.Core.Definitions;
using Xunit;

namespace RbgCanInsight.GuiTests;

[Trait("Category", "WindowsFlaUI")]
public sealed class GuiMultiLoggerStatisticsTests
{
    [Fact]
    public void PerLoggerStatisticsAreExplicitAndExportUsesTheSelectedScope()
    {
        using var ui = new GuiSession();
        var second = Path.Combine(ui.Root, "second-log.asc");
        var secondTrace = File.ReadAllText(ui.TracePath)
            .Replace("0.000000 1 100 Rx d 8 32 20", "0.000000 1 100 Rx d 8 DE AD", StringComparison.Ordinal)
            .Replace("0.100000 1 100 Rx d 8 37", "0.200000 1 100 Rx d 8 37", StringComparison.Ordinal)
            .Replace("0.200000 1 100 Rx d 8 3C", "0.400000 1 100 Rx d 8 3C", StringComparison.Ordinal);
        File.WriteAllText(second, secondTrace);

        ui.Navigate("nav.dataStudio");
        ui.Click("studio.openRecords");
        ui.ChooseFiles(ui.TracePath, second);
        ui.WindowWithTitle("Merge mode")
            .FindFirstDescendant(cf => cf.ByAutomationId("merge.ok"))!
            .Patterns.Invoke.Pattern.Invoke();
        ui.AwaitStatus("Trace loaded:");

        ui.Navigate("nav.statistics");
        var scope = ui.Visible("statistics.scope").AsComboBox();
        scope.Select(1);
        var grid = ui.Visible("statistics.grid");
        var loggerRows = ui.Until(() =>
        {
            var rows = grid.FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem));
            return rows.Length >= 2 ? rows : null;
        }, "per-logger statistics rows");
        var loggerRowNames = loggerRows.SelectMany(row => row.FindAllDescendants())
            .Select(element => element.Name).Where(name => !string.IsNullOrWhiteSpace(name)).ToArray();
        Assert.Contains(loggerRowNames, name => name.Contains("Logger 1", StringComparison.Ordinal));
        Assert.Contains(loggerRowNames, name => name.Contains("Logger 2", StringComparison.Ordinal));

        loggerRows.First(row => row.FindAllDescendants()
                .Any(element => element.Name.Contains("Logger 2", StringComparison.Ordinal)))
            .Press();
        ui.Click("statistics.openFirst");
        ui.AwaitStatus("Opened Logger 2");
        var trace = ui.Visible("trace.grid");
        var selectedLoggerTwoFrame = ui.Until(() => trace
            .FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem))
            .FirstOrDefault(row => row.Patterns.SelectionItem.Pattern.IsSelected),
            "selected frame from Logger 2");
        var selectedFrameCells = selectedLoggerTwoFrame.FindAllDescendants()
            .Select(element => element.Name).Where(name => !string.IsNullOrWhiteSpace(name));
        Assert.Contains(selectedFrameCells, name => name.Contains("DE AD", StringComparison.Ordinal));
        ui.Navigate("nav.statistics");

        ui.Visible("utilities.panel").Patterns.ExpandCollapse.Pattern.Expand();
        var output = Path.Combine(ui.Root, "per-logger-statistics.zip");
        ui.Click("utilities.exportReport");
        ui.ChooseFile(output);
        ui.AwaitStatus("Analysis report exported:");
        ui.AwaitExport(output);
        using var zip = ZipFile.OpenRead(output);
        using var reader = new StreamReader(zip.GetEntry("statistics.csv")!.Open());
        var csv = reader.ReadToEnd();
        Assert.Contains("LoggerOrScope", csv);
        Assert.Contains("Per logger", csv);
        Assert.Contains("Logger 1 · fixture.asc", csv);
        Assert.Contains("Logger 2 · second-log.asc", csv);
    }
}
