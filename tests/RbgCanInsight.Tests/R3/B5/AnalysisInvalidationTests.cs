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
}
