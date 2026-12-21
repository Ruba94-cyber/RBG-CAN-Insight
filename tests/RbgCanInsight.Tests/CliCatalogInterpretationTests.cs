using RbgCanInsight.Cli;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>R2-23: the scripting commands show catalog-sourced names with source tags when a CDD/ODX is given.</summary>
public sealed class CliCatalogInterpretationTests
{
    private static string Demo(string name) => Path.Combine(AppContext.BaseDirectory, "Demo", name);

    private static async Task<(int Code, string Out, string Text)> Run(string command, params string[] extra)
    {
        var output = Path.Combine(Path.GetTempPath(), $"rbg-cli-{Guid.NewGuid():N}.csv");
        try
        {
            var o = new StringWriter();
            var args = new List<string> { command, Demo("demo.asc"), output };
            args.AddRange(extra);
            var code = await CliCommands.RunAsync(args.ToArray(), o, new StringWriter());
            return (code, o.ToString(), File.Exists(output) ? File.ReadAllText(output) : "");
        }
        finally { try { File.Delete(output); } catch (IOException) { } }
    }

    [Fact]
    public async Task Conversations_GainACatalogColumnOnlyWithACatalog()
    {
        var plain = await Run("conversations");
        Assert.DoesNotContain("Catalog reading", plain.Text);
        var withCatalog = await Run("conversations", "--catalog", Demo("demo.cdd"));
        Assert.Contains("Catalog reading", withCatalog.Text);
        Assert.Contains("VehicleIdentificationNumber [source: CDD]", withCatalog.Text);
        Assert.Contains("routine 0xFF00 CheckProgrammingPreconditions [source: CDD]", withCatalog.Text);
    }

    [Fact]
    public async Task DtcStory_AddsTheCatalogDescription()
    {
        var result = await Run("dtc-story", "--catalog", Demo("demo.cdd"));
        Assert.Contains("Catalog description", result.Text);
        Assert.Contains("Throttle position sensor circuit high [source: CDD]", result.Text);
        Assert.DoesNotContain("Catalog description", (await Run("dtc-story")).Text);
    }

    [Fact]
    public async Task Events_AndIdentity_UseCatalogNames()
    {
        var events = await Run("events", "--catalog", Demo("demo.cdd"));
        Assert.Contains("Catalog reading", events.Text);
        Assert.Contains("[source: CDD]", events.Text);
        var identity = await Run("identity", "--catalog", Demo("demo.cdd"));
        Assert.Contains("VehicleIdentificationNumber [source: CDD]", identity.Text);
    }

    [Fact]
    public async Task ReportFaults_TakesCatalogsForDtcText()
    {
        var output = Path.Combine(Path.GetTempPath(), $"rbg-cli-{Guid.NewGuid():N}.csv");
        try
        {
            var o = new StringWriter();
            var code = await CliCommands.RunAsync(["report", "faults", Demo("demo.asc"), output, "--catalog", Demo("demo.cdd")], o, new StringWriter());
            Assert.Equal(0, code);
            Assert.Contains("Throttle position sensor circuit high", File.ReadAllText(output));
        }
        finally { try { File.Delete(output); } catch (IOException) { } }
    }
}
