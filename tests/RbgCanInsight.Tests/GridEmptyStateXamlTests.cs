using System.Xml.Linq;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>Static guard (R4-43): every DataGrid in the app XAML carries a GridEmptyState.Text hint so an empty grid
/// never looks broken. MainWindow grids that already have a dedicated empty-state panel (trace, signals, matrix,
/// correlation) and the secondary windows are grandfathered in the allow-list, which may only shrink.</summary>
public sealed class GridEmptyStateXamlTests
{
    private static readonly HashSet<string> MissingAllowList = new()
    {
        "CatalogCheckWindow.xaml:DataGrid:1",
        "DecodedSignalGrid.xaml:DataGrid:1",
        "DbcInspectorWindow.xaml:DataGrid:1",
        "DbcInspectorWindow.xaml:DataGrid:2",
        "DbcInspectorWindow.xaml:DataGrid:3",
        "DbcInspectorWindow.xaml:DataGrid:4",
        "DbcInspectorWindow.xaml:DataGrid:5",
        "DbcInspectorWindow.xaml:DataGrid:6",
        "DbcInspectorWindow.xaml:DataGrid:7",
        "DbcInspectorWindow.xaml:DataGrid:8",
        "DbcInspectorWindow.xaml:DataGrid:9",
        "DbcMergeWindow.xaml:DataGrid:1",
        "E2eCheckWindow.xaml:DataGrid:1",
        "FrameDifferenceWindow.xaml:DataGrid:1",
        "MainWindow.xaml:DataGrid:3",
        "MainWindow.xaml:DataGrid:10",
        "MainWindow.xaml:DataGrid:11",
        "MainWindow.xaml:DataGrid:40",
        "PresetLibraryWindow.xaml:DataGrid:1",
        "ReportTableWindow.xaml:DataGrid:1",
        "SignalChartsWindow.xaml:DataGrid:1",
        "SignalOverlayWindow.xaml:DataGrid:1",
        "SpecTraceWindow.xaml:DataGrid:1",
        "TraceHealthWindow.xaml:DataGrid:1",
        "VehicleEventSettingsWindow.xaml:DataGrid:1",
        "VehicleEventSettingsWindow.xaml:DataGrid:2",
        "VehicleEventSettingsWindow.xaml:DataGrid:3",
        "DataStudioView.xaml:DataGrid:1",
        "DataStudioView.xaml:DataGrid:2",
        "DataStudioView.xaml:DataGrid:3",
        "DataStudioView.xaml:DataGrid:4",
        "DataStudioView.xaml:DataGrid:5",
        "DataStudioView.xaml:DataGrid:6",
        "DataStudioView.xaml:DataGrid:7",
        "DataStudioView.xaml:DataGrid:8",
        "DataStudioView.xaml:DataGrid:9",
        "DiagnosticInsightView.xaml:DataGrid:1",
        "DiagnosticInsightView.xaml:DataGrid:2",
        "DiagnosticInsightView.xaml:DataGrid:3",
        "DiagnosticInsightView.xaml:DataGrid:4",
        "DiagnosticInsightView.xaml:DataGrid:5",
        "DiagnosticInsightView.xaml:DataGrid:6",
        "DiagnosticInsightView.xaml:DataGrid:7",
        "DiagnosticInsightView.xaml:DataGrid:8",
        "DiagnosticInsightView.xaml:DataGrid:9",
        "DiagnosticInsightView.xaml:DataGrid:10",
        "DiagnosticInsightView.xaml:DataGrid:11",
        "DiagnosticInsightView.xaml:DataGrid:12"
    };

    [Fact]
    public void EveryDataGridHasEmptyStateTextOrIsAllowListed()
    {
        var missing = new List<string>();
        var seen = new HashSet<string>();
        foreach (var path in AppXaml())
        {
            var index = 0;
            foreach (var grid in XDocument.Load(path).Descendants().Where(e => e.Name.LocalName == "DataGrid"))
            {
                index++;
                var key = $"{Path.GetFileName(path)}:DataGrid:{index}";
                seen.Add(key);
                var text = grid.Attributes().FirstOrDefault(a => a.Name.LocalName == "GridEmptyState.Text")?.Value;
                if (string.IsNullOrWhiteSpace(text) && !MissingAllowList.Contains(key)) missing.Add(key);
                if (!string.IsNullOrWhiteSpace(text) && MissingAllowList.Contains(key))
                    missing.Add(key + " (now has text: remove it from the allow-list)");
            }
        }
        Assert.True(missing.Count == 0, "DataGrids without GridEmptyState.Text: " + string.Join(", ", missing));
        Assert.All(MissingAllowList, k => Assert.Contains(k, seen));
    }

    [Fact]
    public void EmptyStateTextIsEnglishAndStartsWithNo()
    {
        foreach (var path in AppXaml())
            foreach (var a in XDocument.Load(path).Descendants().Attributes().Where(a => a.Name.LocalName == "GridEmptyState.Text"))
            {
                Assert.StartsWith("No ", a.Value);
                Assert.False(a.Value.EndsWith('.'), a.Value);
            }
    }

    private static IEnumerable<string> AppXaml()
    {
        var appDir = Path.Combine(FindRepositoryRoot(), "src", "RbgCanInsight.App");
        return Directory.EnumerateFiles(appDir, "*.xaml", SearchOption.AllDirectories)
            .Where(p => !p.Contains("Themes")
                && !p.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                && !p.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar));
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "RbgCanInsight.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}
