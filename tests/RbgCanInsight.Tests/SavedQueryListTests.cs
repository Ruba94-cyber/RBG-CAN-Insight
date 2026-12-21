using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Analysis.Query;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class SavedQueryListTests
{
    [Fact]
    public void RefreshShowsTheQueriesOfAnOpenedProject()
    {
        var list = new SavedQueryList();
        Assert.False(list.Refresh(new AnalysisProject()));
        Assert.Empty(list.Names);

        var opened = new AnalysisProject();
        SavedQueries.Save(opened, "Reads", "svc=22");
        SavedQueries.Save(opened, "Resets", "svc=11");

        Assert.True(list.Refresh(opened));
        Assert.Equal(new[] { "Reads", "Resets" }, list.Names);
        Assert.False(list.Refresh(opened));
    }

    [Fact]
    public void RefreshDropsASelectionThatTheNewProjectDoesNotHave()
    {
        var first = new AnalysisProject();
        SavedQueries.Save(first, "Reads", "svc=22");
        var list = new SavedQueryList();
        list.Refresh(first);
        list.Select("Reads");

        Assert.True(list.Refresh(new AnalysisProject()));
        Assert.Empty(list.Names);
        Assert.Null(list.Selected);
    }
}
