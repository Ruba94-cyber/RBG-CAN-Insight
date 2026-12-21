using System.Text.Json;
using RbgCanInsight.Cli;
using Xunit;

namespace RbgCanInsight.Tests.R2.C2;

public sealed class CliWorkflowTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rbgcli-wf").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }
    private string P(string name) => Path.Combine(_dir, name);
    private static Task<(int Code, string Out, string Err)> Run(params string[] args) => CliReportDocumentTests.Run(args);
    private async Task<string> Trace() => await C2Fixtures.WriteAscAsync(P("t.asc"), C2Fixtures.DiagnosticTrace());

    [Theory]
    [InlineData("conversations", "ReadDataByIdentifier", 10)]
    [InlineData("events", "uds.request", 5)]
    [InlineData("dtc-story", "0x042000", 1)]
    [InlineData("conformance", "CNF-001", 1)]
    [InlineData("identity", "SYNTH0000TEST1234", 2)]
    public async Task EachCommandWritesItsTable(string command, string expected, int minRows)
    {
        var trace = await Trace();
        var r = await Run(command, trace, P("o.csv"));
        Assert.True(r.Code == 0, r.Out + r.Err);
        Assert.Contains($"{command}: ", r.Out);
        var lines = await File.ReadAllLinesAsync(P("o.csv"));
        Assert.True(lines.Length - 1 >= minRows, $"{lines.Length - 1} rows");
        Assert.Contains(lines, l => l.Contains(expected));
    }

    [Fact]
    public async Task JsonTableToStdoutHasAStableSchemaAndKeepsStdoutPure()
    {
        var trace = await Trace();
        var r = await Run("identity", trace, "-", "--format", "json");
        Assert.Equal(0, r.Code);
        // Golden: schema name, headers and cell strings of this synthetic trace.
        Assert.Equal(
            "{\"schema\":\"rbgcan.table/1\",\"headers\":[\"ECU\",\"DID\",\"Name\",\"Value\",\"Reads\",\"Changed\"]," +
            "\"rows\":[[\"ECU 0x7E8\",\"0xF190\",\"VehicleIdentificationNumber\",\"SYNTH0000TEST1234\",\"1\",\"no\"]," +
            "[\"ECU 0x7E9\",\"0xF189\",\"VehicleManufacturerEcuSoftwareVersionNumber\",\"SW-1.2.3\",\"1\",\"no\"]]}\n", r.Out);
        Assert.Contains("identity: 2 rows", r.Err);
    }

    [Fact]
    public async Task JsonlWritesOneObjectPerRow()
    {
        var trace = await Trace();
        var r = await Run("identity", trace, P("o.jsonl"), "--format", "jsonl");
        Assert.Equal(0, r.Code);
        var lines = await File.ReadAllLinesAsync(P("o.jsonl"));
        Assert.Equal(2, lines.Length);
        using var doc = JsonDocument.Parse(lines[0]);
        Assert.Equal("0xF190", doc.RootElement.GetProperty("DID").GetString());
        // Summary becomes a result envelope.
        using var env = JsonDocument.Parse(r.Out);
        Assert.Equal("rbgcan.result/1", env.RootElement.GetProperty("schema").GetString());
        Assert.Equal("identity", env.RootElement.GetProperty("command").GetString());
        Assert.Equal(0, env.RootElement.GetProperty("exitCode").GetInt32());
        Assert.Equal(1, env.RootElement.GetProperty("messages").GetArrayLength());
    }

    [Fact]
    public async Task ExistingReportsHonourTheFormat()
    {
        var trace = await Trace();
        var r = await Run("report", "candidates", trace, P("c.json"), "--format", "json");
        Assert.Equal(0, r.Code);
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(P("c.json")));
        Assert.Equal("rbgcan.table/1", doc.RootElement.GetProperty("schema").GetString());
    }

    [Fact]
    public async Task QuietSuppressesSummaryButNotErrors()
    {
        var trace = await Trace();
        var r = await Run("identity", trace, P("o.csv"), "--quiet");
        Assert.Equal(0, r.Code);
        Assert.Equal("", r.Out);
        var bad = await Run("identity", P("missing.asc"), P("o.csv"), "--quiet");
        Assert.Equal(1, bad.Code);
        Assert.Contains("Error:", bad.Err);
    }

    [Fact]
    public async Task IdentityCanBeRedacted()
    {
        var trace = await Trace();
        await Run("identity", trace, P("o.csv"), "--redact");
        var text = await File.ReadAllTextAsync(P("o.csv"));
        Assert.DoesNotContain(C2Fixtures.Vin, text);
        Assert.Contains("1234", text);
    }

    [Fact]
    public async Task AssertPassesAndFailsWithExitCodes()
    {
        var trace = await Trace();
        var ok = await Run("events", trace, P("e.csv"), "--assert", "events.count(BusState) == 0 && frames.count > 10");
        Assert.True(ok.Code == 0, ok.Out + ok.Err);
        Assert.Contains("assert PASS", ok.Out);

        var fail = await Run("events", trace, P("e.csv"), "--assert", "events.count(Nrc) == 0");
        Assert.Equal(1, fail.Code);
        Assert.Contains("assert FAIL", fail.Out);
        Assert.Contains("actual", fail.Out);

        Assert.Equal(2, (await Run("events", trace, P("e.csv"), "--assert", "events.count(")).Code);
        Assert.Equal(2, (await Run("events", trace, P("e.csv"), "--assert", "bogus.metric == 1")).Code);

        var problems = await Run("conversations", trace, P("c.csv"), "--assert", "conversations.problems <= 1");
        Assert.Equal(1, problems.Code);
    }

    [Fact]
    public async Task ConformanceFailOnSetsTheExitCode()
    {
        var trace = await Trace();
        Assert.Equal(0, (await Run("conformance", trace, P("c.csv"))).Code);
        var r = await Run("conformance", trace, P("c.csv"), "--fail-on", "warning");
        Assert.Equal(1, r.Code);
        Assert.Contains("FAIL", r.Out);
        Assert.Equal(0, (await Run("conformance", trace, P("c.csv"), "--fail-on", "error")).Code);
    }

    [Fact]
    public async Task UsageErrorsReturnTwo()
    {
        var trace = await Trace();
        Assert.Equal(2, (await Run("events", trace, P("e.csv"), "--steps")).Code);
        Assert.Equal(2, (await Run("events", trace)).Code);
        Assert.Equal(2, (await Run("events", trace, P("e.csv"), "--format", "xml")).Code);
        Assert.Equal(2, (await Run("events", trace, P("e.csv"), "--threads", "0")).Code);
        Assert.Equal(2, (await Run("events", trace, P("e.csv"), "--format")).Code);
        Assert.Equal(1, (await Run("events", P("missing.asc"), P("e.csv"))).Code);
    }

    [Fact]
    public async Task DtcStepsOption()
    {
        var trace = await Trace();
        var r = await Run("dtc-story", trace, P("d.csv"), "--steps");
        Assert.Equal(0, r.Code);
        Assert.Contains("FirstSeen", await File.ReadAllTextAsync(P("d.csv")));
    }

    // ---- batch ----

    private string Script(string json, string name = "s.rbgbatch.json")
    {
        File.WriteAllText(P(name), json);
        return P(name);
    }

    [Fact]
    public async Task BatchSubstitutesVariablesAndSummarises()
    {
        var trace = await Trace();
        var script = Script("""
            { "name": "demo", "vars": { "trace": "__TRACE__", "out": "__DIR__" },
              "steps": [
                { "command": "identity", "args": ["${trace}", "${out}/id.csv"] },
                { "name": "events", "command": "events", "args": ["${trace}", "${out}/ev.csv", "--assert", "frames.count > 5"] }
              ] }
            """.Replace("__TRACE__", trace.Replace("\\", "\\\\")).Replace("__DIR__", _dir.Replace("\\", "\\\\")));
        var r = await Run("batch", script, "--summary", P("sum.json"));
        Assert.True(r.Code == 0, r.Out + r.Err);
        Assert.Contains("2 step(s): 2 ok, 0 failed, 0 skipped", r.Out);
        Assert.True(File.Exists(P("id.csv")));
        Assert.True(File.Exists(P("ev.csv")));
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(P("sum.json")));
        Assert.Equal("rbgcan.batch-result/1", doc.RootElement.GetProperty("schema").GetString());
        Assert.Equal(0, doc.RootElement.GetProperty("exitCode").GetInt32());
        Assert.Equal(2, doc.RootElement.GetProperty("steps").GetArrayLength());
        Assert.Contains("assert PASS", doc.RootElement.GetProperty("steps")[1].GetProperty("output")[1].GetString());
    }

    [Fact]
    public async Task BatchVariableOverridesAndBuiltIns()
    {
        var trace = await Trace();
        var script = Script("""
            [ { "command": "identity", "args": ["${trace}", "${scriptDir}/${name}-${step}.csv"] } ]
            """);
        var r = await Run("batch", script, "--var", "trace=" + trace, "--var", "name=out");
        Assert.True(r.Code == 0, r.Out + r.Err);
        Assert.True(File.Exists(P("out-1.csv")));
    }

    [Fact]
    public async Task BatchStopsOnErrorUnlessTold()
    {
        var trace = await Trace();
        var json = """
            { "steps": [
              { "command": "info", "args": ["__MISSING__"] },
              { "command": "info", "args": ["__TRACE__"] } ] }
            """.Replace("__MISSING__", P("missing.asc").Replace("\\", "\\\\")).Replace("__TRACE__", trace.Replace("\\", "\\\\"));
        var script = Script(json);
        var stop = await Run("batch", script, "--summary", P("a.json"));
        Assert.Equal(1, stop.Code);
        Assert.Contains("1 failed, 1 skipped", stop.Out);

        var go = await Run("batch", script, "--continue-on-error", "--summary", P("b.json"));
        Assert.Equal(1, go.Code);
        Assert.Contains("1 ok, 1 failed, 0 skipped", go.Out);

        var perStep = Script(json.Replace("\"command\": \"info\", \"args\": [\"" + P("missing.asc").Replace("\\", "\\\\") + "\"]",
            "\"command\": \"info\", \"continueOnError\": true, \"args\": [\"" + P("missing.asc").Replace("\\", "\\\\") + "\"]"), "p.rbgbatch.json");
        Assert.Contains("1 ok, 1 failed, 0 skipped", (await Run("batch", perStep)).Out);
    }

    [Fact]
    public async Task BatchStepExitCodesAreReported()
    {
        var trace = await Trace();
        var script = Script("""
            [ { "command": "events", "args": ["__T__", "__D__/e.csv", "--assert", "events.count(Nrc) == 0"] } ]
            """.Replace("__T__", trace.Replace("\\", "\\\\")).Replace("__D__", _dir.Replace("\\", "\\\\")));
        var r = await Run("batch", script, "--summary", P("s.json"));
        Assert.Equal(1, r.Code);
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(P("s.json")));
        Assert.Equal(1, doc.RootElement.GetProperty("steps")[0].GetProperty("exitCode").GetInt32());
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("[ { \"args\": [] } ]")]
    [InlineData("[ { \"command\": \"info\", \"args\": \"x\" } ]")]
    [InlineData("[ { \"command\": \"info\", \"args\": [\"${undefined}\"] } ]")]
    [InlineData("[ { \"command\": \"batch\", \"args\": [\"x\"] } ]")]
    [InlineData("{ \"vars\": [], \"steps\": [ { \"command\": \"info\" } ] }")]
    public async Task MalformedScriptsAreUsageErrors(string json)
    {
        var r = await Run("batch", Script(json));
        Assert.Equal(2, r.Code);
        Assert.Contains("s.rbgbatch.json", r.Err);
    }

    [Fact]
    public async Task BatchOptionsAreValidated()
    {
        var script = Script("[ { \"command\": \"info\", \"args\": [\"x\"] } ]");
        Assert.Equal(2, (await Run("batch", script, "--var", "novalue")).Code);
        Assert.Equal(2, (await Run("batch")).Code);
        Assert.Equal(1, (await Run("batch", P("nope.json"))).Code);
    }

    [Fact]
    public async Task ParallelStepsRunTogetherAndKeepOrder()
    {
        var trace = await Trace();
        var steps = string.Join(",", Enumerable.Range(1, 4).Select(i =>
            $"{{ \"command\": \"identity\", \"parallel\": true, \"args\": [\"{trace.Replace("\\", "\\\\")}\", \"{_dir.Replace("\\", "\\\\")}/p{i}.csv\"] }}"));
        var r = await Run("batch", Script("[" + steps + "]"), "--threads", "4", "--summary", P("sum.json"));
        Assert.True(r.Code == 0, r.Out + r.Err);
        for (var i = 1; i <= 4; i++) Assert.True(File.Exists(P($"p{i}.csv")));
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(P("sum.json")));
        Assert.Equal([1, 2, 3, 4], doc.RootElement.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("index").GetInt32()).ToArray());
    }

    [Fact]
    public async Task BatchSummaryJsonIsDeterministic()
    {
        var trace = await Trace();
        var script = Script("[ { \"command\": \"identity\", \"args\": [\"" + trace.Replace("\\", "\\\\") + "\", \"" + _dir.Replace("\\", "\\\\") + "/i.csv\"] } ]");
        await Run("batch", script, "--summary", P("a.json"));
        await Run("batch", script, "--summary", P("b.json"));
        Assert.Equal(await File.ReadAllTextAsync(P("a.json")), await File.ReadAllTextAsync(P("b.json")));
    }
}
