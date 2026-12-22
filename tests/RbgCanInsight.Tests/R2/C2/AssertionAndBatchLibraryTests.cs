using RbgCanInsight.Analysis.Batch;
using Xunit;

namespace RbgCanInsight.Tests.R2.C2;

public sealed class AssertionAndBatchLibraryTests
{
    private sealed class Metrics(Dictionary<string, double> values) : IMetricSource
    {
        public double? Get(string metric, string? argument) =>
            values.TryGetValue(argument is null ? metric : $"{metric}({argument})", out var v) ? v : null;
    }

    private static readonly Metrics M = new(new()
    {
        ["frames.count"] = 100, ["events.count"] = 5, ["events.count(BusState)"] = 0, ["x.y"] = 2.5
    });

    [Theory]
    [InlineData("frames.count == 100", true)]
    [InlineData("frames.count != 100", false)]
    [InlineData("frames.count > 99", true)]
    [InlineData("frames.count >= 101", false)]
    [InlineData("events.count < 6 && events.count(BusState) == 0", true)]
    [InlineData("events.count < 6 and events.count(BusState) == 1", false)]
    [InlineData("x.y <= 2.5", true)]
    [InlineData("events.count(\"BusState\") == 0", true)]
    [InlineData("  frames.count==100  ", true)]
    public void Evaluates(string text, bool expected) =>
        Assert.Equal(expected, AssertionExpression.Parse(text).Evaluate(M).Passed);

    [Theory]
    [InlineData("")]
    [InlineData("frames.count")]
    [InlineData("frames.count ==")]
    [InlineData("== 3")]
    [InlineData("frames.count = 3")]
    [InlineData("frames.count == abc")]
    [InlineData("frames.count == 1 || frames.count == 2")]
    [InlineData("frames.count(x == 1")]
    public void RejectsMalformedText(string text) => Assert.Throws<FormatException>(() => AssertionExpression.Parse(text));

    [Fact]
    public void UnknownMetricIsAFormatError() =>
        Assert.Throws<FormatException>(() => AssertionExpression.Parse("nope == 1").Evaluate(M));

    [Fact]
    public void FailureMessageNamesTheClauseAndValue()
    {
        var o = AssertionExpression.Parse("frames.count < 5").Evaluate(M);
        Assert.False(o.Passed);
        Assert.Contains("frames.count < 5", o.Message);
        Assert.Contains("actual 100", o.Message);
    }

    [Fact]
    public void VariablesSubstituteAndEscape()
    {
        var vars = new Dictionary<string, string> { ["a"] = "1", ["b.c"] = "x" };
        Assert.Equal("1-x", BatchVariables.Substitute("${a}-${b.c}", vars));
        Assert.Equal("${a}", BatchVariables.Substitute("$${a}", vars));
        Assert.Equal("no vars $5", BatchVariables.Substitute("no vars $5", vars));
        Assert.Throws<BatchScriptException>(() => BatchVariables.Substitute("${missing}", vars));
        Assert.Throws<BatchScriptException>(() => BatchVariables.Substitute("${a", vars).ToString());
    }

    [Fact]
    public void ParserAcceptsArrayAndObjectForms()
    {
        var a = BatchScriptParser.Parse("[ { \"command\": \"info\", \"args\": [\"t.asc\", 5] } ]");
        Assert.Single(a.Steps);
        Assert.Equal(["t.asc", "5"], a.Steps[0].Args);
        Assert.True(a.StopOnError);
        var b = BatchScriptParser.Parse("{ \"name\": \"n\", \"stopOnError\": false, \"vars\": { \"k\": 3 }, \"steps\": [ { \"command\": \"info\" } ] }");
        Assert.Equal("n", b.Name);
        Assert.False(b.StopOnError);
        Assert.Equal("3", b.Variables["k"]);
    }

    [Fact]
    public async Task RunnerSkipsAfterFailureAndRunsGroupsConcurrently()
    {
        var script = BatchScriptParser.Parse("""
            [ { "command": "a" }, { "command": "b", "parallel": true }, { "command": "c", "parallel": true }, { "command": "d" } ]
            """);
        var steps = BatchRunner.Resolve(script, new Dictionary<string, string>(), "");
        var running = 0;
        var maxRunning = 0;
        async Task<(int, IReadOnlyList<string>, IReadOnlyList<string>)> Exec(IReadOnlyList<string> argv, CancellationToken ct)
        {
            var now = Interlocked.Increment(ref running);
            int seen;
            do { seen = maxRunning; } while (now > seen && Interlocked.CompareExchange(ref maxRunning, now, seen) != seen);
            await Task.Delay(100, ct);
            Interlocked.Decrement(ref running);
            return (argv[0] == "c" ? 1 : 0, [argv[0]], []);
        }
        var result = await BatchRunner.RunAsync(script, steps, Exec, 2, true);
        Assert.Equal(2, maxRunning);
        Assert.Equal([0, 0, 1, 0], result.Steps.Select(s => s.ExitCode));
        Assert.True(result.Steps[3].Skipped);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(2, result.Passed);

        var all = await BatchRunner.RunAsync(script, steps, Exec, 1, false);
        Assert.False(all.Steps[3].Skipped);
    }

    [Fact]
    public async Task RunnerHonoursCancellation()
    {
        var script = BatchScriptParser.Parse("[ { \"command\": \"a\" } ]");
        var steps = BatchRunner.Resolve(script, new Dictionary<string, string>(), "");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            BatchRunner.RunAsync(script, steps, (_, _) => Task.FromResult<(int, IReadOnlyList<string>, IReadOnlyList<string>)>((0, [], [])), 1, true, cts.Token));
    }
}
