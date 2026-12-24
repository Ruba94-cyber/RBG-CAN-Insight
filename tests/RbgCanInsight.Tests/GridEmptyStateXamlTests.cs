using System.Xml.Linq;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>Static guard (R4-43): every DataGrid in the app XAML carries a GridEmptyState.Text hint so an empty grid
/// never looks broken. MainWindow grids that already have a dedicated empty-state panel (trace, signals, matrix,
/// correlation) are grandfathered in the allow-list, which may only shrink.</summary>
public sealed class GridEmptyStateXamlTests
{
    private static readonly HashSet<string> MissingAllowList = new()
    {
        "MainWindow.xaml:DataGrid:3",
        "MainWindow.xaml:DataGrid:10",
        "MainWindow.xaml:DataGrid:11",
        "MainWindow.xaml:DataGrid:40"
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
                Assert.StartsWith("No ", UiTextKey.Of(a.Value));
                Assert.False(UiTextKey.Of(a.Value)!.EndsWith('.'), a.Value);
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
