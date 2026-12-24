using System.Text;
using RbgCanInsight.Analysis.FaultTests;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class FaultBaselineComparerTests
{
    private const string Head = "loop;test;requirement;message;fault;changed_frames;reaction_ms;limit_ms;recovery_ms;verdict;remark;signal;expected\n";

    private static string Run(int loop, int test, string requirement, string verdict, int ms, string expected = "Lamp = 1", int fault = 2) =>
        $"{loop};{test};{requirement};EEC1;{fault};5;{ms};500;0;{verdict};;EngineSpeed;{expected}\n";

    private static BaselineComparison Compare(string now, string before) =>
        FaultBaselineComparer.Compare(FaultTestReport.Parse("now", Head + now), FaultTestReport.Parse("before", Head + before));

    [Fact]
    public void TestsAreMatchedByWhatTheyDoNotByTheirNumber()
    {
        var c = Compare(
            Run(1, 1, "R-NEW", "PASS", 100) + Run(1, 2, "R-A", "FAIL", 0) + Run(1, 3, "R-B", "PASS", 200) + Run(1, 4, "R-C", "PASS", 100) +
            Run(1, 5, "R-D", "INCONCLUSIVE", 0) + Run(1, 6, "R-E", "PASS", 120) + Run(1, 7, "R-F", "PASS", 60),
            Run(1, 1, "R-A", "PASS", 100) + Run(1, 2, "R-B", "PASS", 120) + Run(1, 3, "R-C", "FAIL", 0) + Run(1, 4, "R-D", "PASS", 90) +
            Run(1, 5, "R-GONE", "PASS", 90) + Run(1, 6, "R-E", "PASS", 100) + Run(1, 7, "R-F", "PASS", 100));

        Assert.Equal([BaselineChange.New, BaselineChange.Worse, BaselineChange.Slower, BaselineChange.Fixed, BaselineChange.NotComparable,
            BaselineChange.Unchanged, BaselineChange.Faster], c.Tests.OrderBy(t => t.Key).Select(t => t.Value.Change));
        Assert.Equal((120, 200, 80), (c.Tests[3].PreviousMs, c.Tests[3].CurrentMs, c.Tests[3].DeltaMs));
        Assert.Equal("R-GONE", Assert.Single(c.NotRun).Requirement);
    }

    [Fact]
    public void AllLoopsCountAndTheSlowestDecides()
    {
        var c = Compare(Run(1, 1, "R", "PASS", 100) + Run(2, 1, "R", "PASS", 180), Run(1, 1, "R", "PASS", 100) + Run(2, 1, "R", "PASS", 110));
        Assert.Equal((BaselineChange.Slower, 70L), (c.Tests[1].Change, c.Tests[1].DeltaMs));
        c = Compare(Run(1, 1, "R", "PASS", 100) + Run(2, 1, "R", "FAIL", 0), Run(1, 1, "R", "PASS", 100));
        Assert.Equal((BaselineChange.Worse, null), (c.Tests[1].Change, c.Tests[1].DeltaMs));
    }

    [Fact]
    public void AnotherFaultOrReactionIsAnotherTestAndEqualTestsKeepTheirOrder()
    {
        var c = Compare(Run(1, 1, "R", "PASS", 100) + Run(1, 2, "R", "PASS", 300), Run(1, 1, "R", "PASS", 100) + Run(1, 2, "R", "PASS", 300));
        Assert.All(c.Tests.Values, t => Assert.Equal(BaselineChange.Unchanged, t.Change));
        c = Compare(Run(1, 1, "R", "PASS", 100, fault: 1) + Run(1, 2, "R", "PASS", 100, "Lamp = 0"), Run(1, 1, "R", "PASS", 100));
        Assert.All(c.Tests.Values, t => Assert.Equal(BaselineChange.New, t.Change));
        Assert.Single(c.NotRun);
    }

    [Fact]
    public void TheExampleReportIsCompleteForEveryKindOfReaction()
    {
        var report = FaultTestReport.Parse("example", FaultTestReport.Example);
        Assert.Equal((4, 0, true), (report.Runs.Count, report.SkippedLines, report.HasTimes));
        Assert.All(FaultTestReport.Example.Split("\r\n", StringSplitOptions.RemoveEmptyEntries), line => Assert.Equal(42, line.Split(';').Length));
        Assert.Equal([FaultReactionKind.Signal, FaultReactionKind.Dtc, FaultReactionKind.Dm1, FaultReactionKind.MessageMissing], report.Runs.Select(r => r.Definition!.Kind));
        Assert.Equal(("ParkingBrake", "1", 500L, 800L), (report.Runs[0].Definition!.Signal, report.Runs[0].Definition!.Value, report.Runs[0].Definition!.LimitMs, report.Runs[0].Definition!.RecoveryLimitMs));
        Assert.Equal("0123", report.Runs[1].Definition!.Dtc);
        Assert.Equal((110, 3), (report.Runs[2].Definition!.Spn, report.Runs[2].Definition!.Fmi));
        Assert.Equal(("CCVS1", 150L), (report.Runs[3].Definition!.Message, report.Runs[3].Definition!.GapMs));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NamesWithAccentsSurviveAnsiAndUtf8(bool utf8)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            File.WriteAllBytes(path, (utf8 ? Encoding.UTF8 : Encoding.Latin1).GetBytes(Head + Run(1, 1, "Velocità", "PASS", 100)));
            Assert.Equal("Velocità", FaultTestReport.Load(path).Runs[0].Requirement);
        }
        finally { File.Delete(path); }
    }
}
