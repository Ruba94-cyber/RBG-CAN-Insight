using RbgCanInsight.Analysis.FaultTests;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class FaultVerificationFileTests
{
    private static FaultReactionResult Run(int test, int loop, string bench, TraceVerdict trace, double? ms = null, string remark = "") =>
        new(new FaultTestRun(loop, test, "REQ", "Msg", "", 1, 3, 50, 100, 0, bench, "", "", 0, 10, 0, 90, null), trace, ms, null, null, null, remark);

    private static string[][] Build(params FaultReactionResult[] runs)
    {
        var folder = Path.Combine(Path.GetTempPath(), "bench");
        var report = new FaultTestReport("RBG_Report_20261224_132010", true, [.. runs.Select(r => r.Run)], 0);
        return FaultVerificationFile.Build(report, runs, [Path.Combine(folder, "run;1.blf")], folder, "6.2.0")
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(';')).ToArray();
    }

    [Fact]
    public void EveryTestIsOneLineWithTheIdentifierOfTheSuite()
    {
        var lines = Build(Run(1, 1, "PASS", TraceVerdict.Pass, 41.25), Run(1, 2, "PASS", TraceVerdict.Pass, 62.5), Run(2, 1, "FAIL", TraceVerdict.Fail));

        Assert.Equal(FaultVerificationFile.Header, string.Join(";", lines[0]));
        Assert.All(lines, line => Assert.Equal(12, line.Length));
        Assert.Equal(["1", "RBG:RBG_Report_20261224_132010#1", "CONFIRMED", "62.5", "", "2", "2", "0", "0"], lines[1][..9]);
        Assert.Equal("run,1.blf", lines[1][9]);
        Assert.Equal("RBG:RBG_Report_20261224_132010#2", lines[2][1]);
    }

    [Theory]
    [InlineData(TraceVerdict.Fail, TraceVerdict.Pass, "DIFFERENT")]
    [InlineData(TraceVerdict.Inconclusive, TraceVerdict.Pass, "PARTIAL")]
    [InlineData(TraceVerdict.Inconclusive, TraceVerdict.Inconclusive, "NOT VERIFIABLE")]
    public void OneContradictionIsEnoughAndNothingIsConfirmedWithoutEveryRun(TraceVerdict first, TraceVerdict second, string expected)
    {
        var line = Build(Run(1, 1, "PASS", first, remark: "why; not"), Run(1, 2, "PASS", second))[1];
        Assert.Equal(expected, line[2]);
        Assert.Equal("why, not", line[11]);
    }
}
