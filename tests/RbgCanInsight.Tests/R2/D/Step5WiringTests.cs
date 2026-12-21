using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Analysis.Query;
using RbgCanInsight.Analysis.Reports;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.R2.C2;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.Tests.R2.D;

public sealed class Step5WiringTests
{
    private static IReadOnlyList<DiagnosticConversationRow> Rows() =>
        DiagnosticConversationRows.Build(DiagnosticReportData.Compute(C2Fixtures.DiagnosticTrace()).Conversations);

    // ---- partial load ----

    [Fact]
    public void WindowFilterKeepsFramesInsideAndCountsTheRest()
    {
        var filter = new TraceWindowFilter(new TraceLoadWindow(1_000_000_000, 3_000_000_000));
        Assert.False(filter.Accept(Frame(500_000_000)));
        Assert.True(filter.Accept(Frame(1_000_000_000)));
        Assert.True(filter.Accept(Frame(3_000_000_000)));
        Assert.False(filter.Accept(Frame(3_000_000_001)));
        var info = filter.Info;
        Assert.Equal(2, info.FramesLoaded);
        Assert.Equal(2, info.FramesOutsideWindow);
        Assert.False(string.IsNullOrWhiteSpace(info.BannerText));
    }

    [Theory]
    [InlineData("1.5", "4", true)]
    [InlineData("0", "0", true)]
    [InlineData("", "4", false)]
    [InlineData("5", "4", false)]
    [InlineData("-1", "4", false)]
    [InlineData("a", "4", false)]
    public void WindowTextParsesOrExplains(string from, string to, bool ok)
    {
        Assert.Equal(ok, TraceWindowText.TryParse(from, to, out var window, out var error));
        if (ok) { Assert.Equal("", error); Assert.True(window.ToNanoseconds >= window.FromNanoseconds); }
        else Assert.NotEqual("", error);
    }

    // ---- redactor in the AI export ----

    private sealed class MarkRedactor : IRedactor
    {
        public string Redact(string text) => text.Replace("SYNTHNAME", "[redacted]", StringComparison.Ordinal);
        public string RedactIdentifier(int did, string name, string value, bool isSensitive) => "[id]";
        public string RedactPerson(string name) => name;
    }

    [Fact]
    public void AiExportUsesTheConfiguredRedactorOnlyWhileRedactionIsOn()
    {
        var input = new AiTraceContextInput([], [new AiTraceSourceInfo("trace-SYNTHNAME.asc", "ASC", 1)], [], "tool", "1", DateTime.UnixEpoch);
        var on = AiTraceContextExport.Build(input, new AiTraceContextOptions(Redactor: new MarkRedactor()));
        Assert.DoesNotContain("SYNTHNAME", on);
        Assert.Contains("[redacted]", on);
        var off = AiTraceContextExport.Build(input, new AiTraceContextOptions(RedactIdentifiers: false, Redactor: new MarkRedactor()));
        Assert.Contains("SYNTHNAME", off);
    }

    // ---- query box ----

    [Fact]
    public void QueryBoxFiltersFlagsErrorsAndIgnoresPlainText()
    {
        var rows = Rows();
        var plain = ConversationQueryState.Evaluate("engine", rows);
        Assert.False(plain.IsActive);
        Assert.Null(plain.Rows);

        var hit = ConversationQueryState.Evaluate("svc=22", rows);
        Assert.True(hit.IsActive && hit.IsValid);
        Assert.Equal(4, hit.Rows!.Count);
        Assert.Contains("4 of", hit.Feedback);

        var bad = ConversationQueryState.Evaluate("svc=", rows);
        Assert.True(bad.IsActive);
        Assert.False(bad.IsValid);
        Assert.NotEqual("", bad.Feedback);
    }

    [Fact]
    public void SavedQueriesLiveOnTheProjectAndLeaveFrameFiltersAlone()
    {
        var project = new AnalysisProject();
        project.Filters.Add(new SavedFilter { Name = "frames", SearchText = "0x123" });
        Assert.True(ConversationQueryState.Save(project, "svc=22 nrc=31").Saved);
        Assert.False(ConversationQueryState.Save(project, "just words").Saved);
        Assert.False(ConversationQueryState.Save(project, "svc=").Saved);
        var list = SavedQueries.List(project);
        var only = Assert.Single(list);
        Assert.Equal("svc=22 nrc=31", only.Name);
        Assert.Equal(2, project.Filters.Count);
        Assert.True(SavedQueries.Remove(project, only.Name));
        Assert.Single(project.Filters);
    }

    // ---- alignment ----

    [Fact]
    public void ManualOffsetWinsAndIsRememberedOnTheTraceRef()
    {
        var result = TraceAlignmentStore.Estimate([], [], 250.5)!;
        Assert.Equal(250_500_000, result.OffsetNanoseconds);
        var project = new AnalysisProject();
        project.TraceFiles.Add(new TraceFileRef { Path = "runs/b.asc", External = false });
        Assert.False(TraceAlignmentStore.Remember(project, "other.asc", result));
        Assert.True(TraceAlignmentStore.Remember(project, @"C:\data\b.asc", result));
        Assert.Equal(250_500_000, TraceAlignmentStore.RememberedOffset(project, "x/b.asc"));
        Assert.Null(TraceAlignmentStore.Estimate([], []));
    }

    [Fact]
    public void RequestAnchorsGiveTheOffsetBetweenTwoDiagnosticTraces()
    {
        var a = UdsTransactionAnalyzer.Analyze(C2Fixtures.DiagnosticTrace(100), []);
        var b = UdsTransactionAnalyzer.Analyze(C2Fixtures.DiagnosticTrace(2100), []);
        var result = TraceAlignmentStore.Estimate(a, b)!;
        Assert.InRange(result.OffsetNanoseconds, -2_000_000_000L - 1_000_000, -2_000_000_000L + 1_000_000);
    }

    // ---- ROE rows ----

    [Fact]
    public void RoeEventsAreListedIndividuallyInTimeOrder()
    {
        var events = new[]
        {
            new RoeEvent("ECU 1", 3_000_000_000, 0x59, 0, RoeLinkStatus.Linked, "DTC report", [7, 8]),
            new RoeEvent("ECU 1", 1_000_000_000, 0x62, null, RoeLinkStatus.Orphan, "Data", [3])
        };
        var rows = RoeEventRow.Build(new RoeReport([], events));
        Assert.Equal(2, rows.Count);
        Assert.Equal("0x62", rows[0].ServiceText);
        Assert.Equal("none", rows[0].SetupText);
        Assert.Equal("setup 1", rows[1].SetupText);
        Assert.Equal(7, rows[1].FirstFrameIndex);
        Assert.Empty(RoeEventRow.Build(null));
    }

    private static CanFrame Frame(long ns) => new(0, 0x100, new byte[] { 1 }, ns);
}
