using RbgCanInsight.Analysis.Insight;
using Xunit;

namespace RbgCanInsight.Tests.R3.B5;

public sealed class AnalysisInvalidationTests
{
    public static TheoryData<AnalysisSettingsSection> Sections()
    {
        var data = new TheoryData<AnalysisSettingsSection>();
        foreach (var s in Enum.GetValues<AnalysisSettingsSection>()) data.Add(s);
        return data;
    }

    [Theory, MemberData(nameof(Sections))]
    public void EverySectionInvalidatesSomething(AnalysisSettingsSection section) =>
        Assert.NotEqual(AnalysisStage.None, AnalysisInvalidation.StagesFor(section));

    [Fact]
    public void CatalogsAndJ1939PgnsRebuildConversations_EventSettingsDoNot()
    {
        Assert.True(AnalysisInvalidation.NeedsFullRefresh(AnalysisSettingsSection.Catalogs));
        Assert.True(AnalysisInvalidation.NeedsFullRefresh(AnalysisSettingsSection.J1939UdsPgns));
        Assert.False(AnalysisInvalidation.NeedsFullRefresh(AnalysisSettingsSection.VehicleEvents));
        Assert.True(AnalysisInvalidation.StagesFor(AnalysisSettingsSection.VehicleEvents).HasFlag(AnalysisStage.AiExportCache));
    }

    [Fact]
    public void OlderGenerationBecomesStale()
    {
        var generation = new AnalysisGeneration();
        var first = generation.Begin();
        Assert.True(generation.IsCurrent(first));
        var second = generation.Begin();
        Assert.False(generation.IsCurrent(first));
        Assert.True(generation.IsCurrent(second));
    }

    [Fact]
    public void RedactionOnlyAffectsOutputsNotAnalyses()
    {
        var plan = AnalysisInvalidation.PlanFor(AnalysisSettingsSection.Redaction, isBusy: false);
        Assert.False(plan.FullRefresh);
        Assert.False(plan.RebuildEvents);
        Assert.False(plan.RerunCompare);
        Assert.True(plan.DropReportCaches);
    }

    [Fact]
    public void AlignmentRerunsOnlyTheComparison()
    {
        var plan = AnalysisInvalidation.PlanFor(AnalysisSettingsSection.Alignment, isBusy: false);
        Assert.True(plan.RerunCompare);
        Assert.False(plan.FullRefresh);
        Assert.False(plan.RebuildEvents);
    }

    [Fact]
    public void CatalogsTriggerAFullRefreshAndEventSettingsOnlyAnEventRebuild()
    {
        Assert.True(AnalysisInvalidation.PlanFor(AnalysisSettingsSection.Catalogs, false).FullRefresh);
        var events = AnalysisInvalidation.PlanFor(AnalysisSettingsSection.VehicleEvents, false);
        Assert.True(events.RebuildEvents);
        Assert.False(events.FullRefresh);
    }

    [Fact]
    public void WhileBusyEventSettingsWidenToAFullRefresh()
    {
        var plan = AnalysisInvalidation.PlanFor(AnalysisSettingsSection.VehicleEvents, isBusy: true);
        Assert.True(plan.FullRefresh);
        Assert.False(plan.RebuildEvents);
        // A busy state does not make output-only sections re-run analyses.
        Assert.False(AnalysisInvalidation.PlanFor(AnalysisSettingsSection.Redaction, isBusy: true).FullRefresh);
    }

    [Theory, MemberData(nameof(Sections))]
    public void EveryPlanIsNonEmpty(AnalysisSettingsSection section) =>
        Assert.False(AnalysisInvalidation.PlanFor(section, false).IsEmpty);
}
