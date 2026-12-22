using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Analysis.Reports;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>A DoIP-only capture is "loaded" (it carries diagnostic conversations) yet has zero CAN frames.
/// Every analysis that runs on load must treat that as empty data, not index frames[0] / frames[^1].</summary>
public sealed class EmptyCanFrameCaptureTests
{
    private static readonly IReadOnlyList<CanFrame> NoFrames = [];

    [Fact]
    public void AiExportBuildsOnEmptyFrames()
    {
        var input = new AiTraceContextInput(NoFrames,
            [new AiTraceSourceInfo("capture.pcap", "pcap", 0, null, null, null, 0, null)],
            [], "RBG CAN Insight", "1.0", new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        var text = AiTraceContextExport.Build(input);
        Assert.Contains("# CAN trace context for AI analysis", text);
        var raw = AiTraceContextExport.Build(input, new AiTraceContextOptions(IncludeRawFrameExcerpt: true,
            WindowStartSeconds: 0, WindowEndSeconds: 10));
        Assert.NotEmpty(raw);
        Assert.NotEmpty(AiTraceContextExport.BuildParts(input, new AiTraceContextOptions(MaxBytesPerPart: 4096)));
    }

    [Fact]
    public void DiagnosticReportBuildsOnEmptyFrames()
    {
        var model = DiagnosticReportBuilder.Build(new DiagnosticReportInput("capture.pcap", NoFrames, DiagnosticReportData.Empty));
        Assert.NotEmpty(model.Sections);
    }

    [Fact]
    public void InsightDriveCycleAndStatisticsAreEmpty()
    {
        Assert.Same(DiagnosticInsightReport.Empty,
            DiagnosticInsightBuilder.Build(NoFrames, [], [], null));
        Assert.Same(DriveCycleModel.Empty, DriveCycleSegmenter.Build(NoFrames, []));
        Assert.Empty(TraceStatistics.Compute(NoFrames));
        Assert.Empty(TraceStatistics.FindTimingIncidents(NoFrames, []));
    }

    [Fact]
    public void NextStepsDoNotSuggestTheCanTraceViewWhenThereAreNoCanFrames()
    {
        var steps = NextStepsAdvisor.Suggest(new NextStepsContext(0, true, 0, 0, 0, CanFrameCount: 0));
        Assert.DoesNotContain(steps, s => s.ActionId == NextStepActions.ExploreTrace);
        Assert.Contains(steps, s => s.ActionId == NextStepActions.ExportForAi);
        // Unknown or non-zero counts keep the long-standing suggestion.
        Assert.Contains(NextStepsAdvisor.Suggest(new NextStepsContext(0, true, 0, 0, 0)),
            s => s.ActionId == NextStepActions.ExploreTrace);
        Assert.Contains(NextStepsAdvisor.Suggest(new NextStepsContext(0, true, 0, 0, 0, CanFrameCount: 5)),
            s => s.ActionId == NextStepActions.ExploreTrace);
    }
}
