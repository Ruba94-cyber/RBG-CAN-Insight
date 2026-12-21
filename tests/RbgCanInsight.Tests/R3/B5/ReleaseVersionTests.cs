using Xunit;
using System.Text.RegularExpressions;

namespace RbgCanInsight.Tests.R3.B5;

public class ReleaseVersionTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Directory.Build.props"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Directory.Build.props not found");
    }

    [Fact]
    public void BuildPropsVersionMatchesReleaseNotesFileAndAssembly()
    {
        var props = File.ReadAllText(Path.Combine(RepoRoot(), "Directory.Build.props"));
        var version = Regex.Match(props, "<Version>(\\d+\\.\\d+\\.\\d+)</Version>").Groups[1].Value;
        Assert.Equal("5.4.0", version);
        Assert.Contains($"<AssemblyVersion>{version}.0</AssemblyVersion>", props);
        Assert.Contains($"<FileVersion>{version}.0</FileVersion>", props);
        Assert.True(File.Exists(Path.Combine(RepoRoot(), $"RELEASE_NOTES_v{version}.md")));
        var asm = typeof(RbgCanInsight.Analysis.Projects.WindowTitleFormatter).Assembly.GetName().Version!;
        Assert.Equal(version, asm.ToString(3));
    }
}
