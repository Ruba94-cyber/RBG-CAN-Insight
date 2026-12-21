using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using RbgCanInsight.Cli;
using Xunit;

namespace RbgCanInsight.Tests.R4.C;

/// <summary>The CLI reports the same product version as Directory.Build.props.</summary>
public sealed class CliVersionTests
{
    private static string ExpectedVersion(string sourceFile)
    {
        for (var dir = new DirectoryInfo(Path.GetDirectoryName(sourceFile)!); dir is not null; dir = dir.Parent)
        {
            var props = Path.Combine(dir.FullName, "Directory.Build.props");
            if (!File.Exists(props)) continue;
            var match = Regex.Match(File.ReadAllText(props), @"<Version>([^<]+)</Version>");
            Assert.True(match.Success, "Directory.Build.props has no <Version>.");
            return match.Groups[1].Value.Trim();
        }
        throw new InvalidOperationException("Directory.Build.props not found above " + sourceFile);
    }

    [Theory]
    [InlineData("--version")]
    [InlineData("-V")]
    [InlineData("version")]
    public async Task VersionFlagPrintsTheProductVersionAndExitsZero(string flag)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var code = await CliCommands.RunAsync([flag], o, e);
        Assert.Equal(0, code);
        Assert.Equal("rbgcan " + ExpectedVersion(SourceFile()) + "\n", o.ToString().Replace("\r\n", "\n"));
        Assert.Equal("", e.ToString());
    }

    [Fact]
    public async Task UnknownFlagIsAUsageErrorAndVersionTextHasNoBuildMetadata()
    {
        var o = new StringWriter();
        var e = new StringWriter();
        Assert.Equal(2, await CliCommands.RunAsync(["--bogus-flag"], o, e));
        Assert.Contains("Usage error", e.ToString());
        Assert.StartsWith("rbgcan ", CliCommands.VersionText(), StringComparison.Ordinal);
        Assert.DoesNotContain('+', CliCommands.VersionText());
    }

    private static string SourceFile([CallerFilePath] string file = "") => file;
}
