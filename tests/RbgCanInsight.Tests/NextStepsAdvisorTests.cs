using RbgCanInsight.Analysis;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class NextStepsAdvisorTests
{
    private sealed class MemorySettings : INextStepsSettings
    {
        public bool Dismissed { get; set; }
    }

    private static NextStepsContext Ctx(int decoded = 0, bool dbc = false, int conv = 0, int errors = 0, int plotted = 0) =>
        new(decoded, dbc, conv, errors, plotted);

    private static string[] Actions(NextStepsContext c) => NextStepsAdvisor.Suggest(c).Select(s => s.ActionId).ToArray();

    [Fact]
    public void NoDbc_SuggestsLoadingOneFirst()
    {
        var steps = NextStepsAdvisor.Suggest(Ctx());
        Assert.Equal(NextStepActions.LoadDbc, steps[0].ActionId);
        Assert.Equal("Load a DBC to decode signals", steps[0].Text);
    }

    [Fact]
    public void WithDbc_NoLoadDbcStep()
    {
        Assert.DoesNotContain(NextStepActions.LoadDbc, Actions(Ctx(decoded: 5, dbc: true)));
    }

    [Fact]
    public void DecodedSignalsNotPlotted_SuggestsPlotting()
    {
        Assert.Contains(NextStepActions.Plot, Actions(Ctx(decoded: 3, dbc: true)));
    }

    [Theory]
    [InlineData(0, 0)]   // nothing decoded
    [InlineData(3, 1)]   // already plotted
    public void PlotStepOnlyWhenThereIsSomethingToPlot(int decoded, int plotted)
    {
        Assert.DoesNotContain(NextStepActions.Plot, Actions(Ctx(decoded: decoded, dbc: true, plotted: plotted)));
    }

    [Theory]
    [InlineData(1, "Review 1 diagnostic conversation")]
    [InlineData(7, "Review 7 diagnostic conversations")]
    [InlineData(1234, "Review 1,234 diagnostic conversations")]
    public void Conversations_AreCountedAndPluralised(int count, string text)
    {
        var step = Assert.Single(NextStepsAdvisor.Suggest(Ctx(dbc: true, conv: count)), s => s.ActionId == NextStepActions.OpenUds);
        Assert.Equal(text, step.Text);
    }

    [Theory]
    [InlineData(1, "Check 1 bus error frame")]
    [InlineData(3, "Check 3 bus error frames")]
    public void ErrorFrames_AreCountedAndPluralised(int count, string text)
    {
        var step = Assert.Single(NextStepsAdvisor.Suggest(Ctx(dbc: true, errors: count)), s => s.ActionId == NextStepActions.OpenErrors);
        Assert.Equal(text, step.Text);
    }

    [Fact]
    public void NoDiagnosticsOrErrors_NoSuchSteps()
    {
        var actions = Actions(Ctx(decoded: 3, dbc: true, plotted: 1));
        Assert.DoesNotContain(NextStepActions.OpenUds, actions);
        Assert.DoesNotContain(NextStepActions.OpenErrors, actions);
    }

    [Fact]
    public void ExportForAi_IsAlwaysLast()
    {
        foreach (var c in new[] { Ctx(), Ctx(5, true, 2, 2, 0), Ctx(5, true, 0, 0, 2) })
            Assert.Equal(NextStepActions.ExportForAi, Actions(c)[^1]);
    }

    [Fact]
    public void QuietTrace_FallsBackToExploring_AndIsNeverEmpty()
    {
        var actions = Actions(Ctx(decoded: 3, dbc: true, plotted: 2));
        Assert.Equal([NextStepActions.ExploreTrace, NextStepActions.ExportForAi], actions);
        Assert.Contains("Explore the Trace view", NextStepsAdvisor.Suggest(Ctx(decoded: 3, dbc: true, plotted: 2))[0].Text);
    }

    [Fact]
    public void EverythingApplies_IsCappedAtFive_WithoutDuplicates()
    {
        var steps = NextStepsAdvisor.Suggest(Ctx(0, false, 4, 4, 0));
        Assert.True(steps.Count <= NextStepsAdvisor.MaxSteps);
        Assert.Equal(steps.Count, steps.Select(s => s.ActionId).Distinct().Count());
        var all = NextStepsAdvisor.Suggest(Ctx(3, false, 4, 4, 0));
        Assert.Equal(5, all.Count);
        Assert.Equal(
            [NextStepActions.LoadDbc, NextStepActions.Plot, NextStepActions.OpenUds, NextStepActions.OpenErrors, NextStepActions.ExportForAi],
            all.Select(s => s.ActionId));
    }

    [Fact]
    public void Suggestions_AreDeterministic()
    {
        var c = Ctx(3, true, 2, 1, 0);
        Assert.Equal(NextStepsAdvisor.Suggest(c), NextStepsAdvisor.Suggest(c));
    }

    [Fact]
    public void AllStepTexts_AreEnglishAsciiAndNonEmpty()
    {
        foreach (var step in NextStepsAdvisor.Suggest(Ctx(3, false, 4, 4, 0)))
        {
            Assert.False(string.IsNullOrWhiteSpace(step.Text));
            Assert.All(step.Text, ch => Assert.True(ch < 128));
        }
    }

    // ------------------------------------------------------------------ panel state

    [Fact]
    public void Panel_ShowsAfterTraceOpen_AndHidesOnRequest()
    {
        var state = new NextStepsPanelState(new MemorySettings());
        Assert.False(state.IsVisible);
        state.OnTraceOpened(Ctx());
        Assert.True(state.IsVisible);
        Assert.NotEmpty(state.Steps);
        state.Hide();
        Assert.False(state.IsVisible);
        Assert.Empty(state.Steps);
    }

    [Fact]
    public void Panel_HiddenOnce_ComesBackWithTheNextTrace()
    {
        var state = new NextStepsPanelState(new MemorySettings());
        state.OnTraceOpened(Ctx());
        state.Hide();
        state.OnContextChanged(Ctx(dbc: true)); // re-analysis of the same trace must not pop it back up
        Assert.False(state.IsVisible);
        state.OnTraceOpened(Ctx());
        Assert.True(state.IsVisible);
    }

    [Fact]
    public void Panel_DismissedForGood_IsPersistedAndNeverShownAutomatically()
    {
        var settings = new MemorySettings();
        var state = new NextStepsPanelState(settings);
        state.OnTraceOpened(Ctx());
        state.DismissForGood();
        Assert.True(settings.Dismissed);
        Assert.False(state.IsVisible);

        // A new app run reads the same settings.
        var next = new NextStepsPanelState(settings);
        Assert.True(next.IsDismissedForGood);
        next.OnTraceOpened(Ctx());
        Assert.False(next.IsVisible);
    }

    [Fact]
    public void Panel_ShowOnRequest_ClearsTheDismissal()
    {
        var settings = new MemorySettings { Dismissed = true };
        var state = new NextStepsPanelState(settings);
        state.ShowOnRequest(Ctx(decoded: 2, dbc: true));
        Assert.True(state.IsVisible);
        Assert.False(settings.Dismissed);
        state.OnTraceOpened(Ctx());
        Assert.True(state.IsVisible);
    }

    [Fact]
    public void Panel_RefreshesStepsWhileVisible()
    {
        var state = new NextStepsPanelState(new MemorySettings());
        state.OnTraceOpened(Ctx());
        Assert.Contains(state.Steps, s => s.ActionId == NextStepActions.LoadDbc);
        state.OnContextChanged(Ctx(decoded: 4, dbc: true));
        Assert.DoesNotContain(state.Steps, s => s.ActionId == NextStepActions.LoadDbc);
        Assert.Contains(state.Steps, s => s.ActionId == NextStepActions.Plot);
    }

    [Fact]
    public void Panel_ClosingTheTrace_HidesIt()
    {
        var state = new NextStepsPanelState(new MemorySettings());
        state.OnTraceOpened(Ctx());
        state.OnTraceClosed();
        Assert.False(state.IsVisible);
    }

    // ---- diagnostic insight suggestions

    [Fact]
    public void ConformanceFindings_AreSuggestedAndPluralised()
    {
        var one = Assert.Single(NextStepsAdvisor.Suggest(new NextStepsContext(0, true, 0, 0, 0, ConformanceFindingCount: 1)),
            s => s.ActionId == NextStepActions.OpenConformance);
        Assert.Equal("Review 1 conformance finding", one.Text);
        var many = Assert.Single(NextStepsAdvisor.Suggest(new NextStepsContext(0, true, 0, 0, 0, ConformanceFindingCount: 1500)),
            s => s.ActionId == NextStepActions.OpenConformance);
        Assert.Equal("Review 1,500 conformance findings", many.Text);
    }

    [Fact]
    public void DtcStoriesAndEvents_AreSuggested()
    {
        var steps = NextStepsAdvisor.Suggest(new NextStepsContext(0, true, 0, 0, 0, DtcStoryCount: 2, VehicleEventCount: 40));
        Assert.Equal("Follow 2 DTC stories", steps.Single(s => s.ActionId == NextStepActions.OpenDtcStories).Text);
        Assert.Equal("Browse 40 vehicle events", steps.Single(s => s.ActionId == NextStepActions.OpenEvents).Text);
        Assert.Equal("Follow 1 DTC story",
            NextStepsAdvisor.Suggest(new NextStepsContext(0, true, 0, 0, 0, DtcStoryCount: 1)).Single(s => s.ActionId == NextStepActions.OpenDtcStories).Text);
    }

    [Fact]
    public void InsightSteps_NeverPushOutTheOriginalSuggestionsOrExportForAi()
    {
        var context = new NextStepsContext(5, false, 3, 2, 0, ConformanceFindingCount: 9, DtcStoryCount: 4, VehicleEventCount: 80);
        var steps = NextStepsAdvisor.Suggest(context);
        Assert.Equal(NextStepsAdvisor.MaxSteps, steps.Count);
        Assert.Equal(NextStepActions.ExportForAi, steps[^1].ActionId);
        foreach (var kept in new[] { NextStepActions.LoadDbc, NextStepActions.Plot, NextStepActions.OpenUds, NextStepActions.OpenErrors })
            Assert.Contains(kept, steps.Select(s => s.ActionId));
        Assert.DoesNotContain(NextStepActions.OpenConformance, steps.Select(s => s.ActionId)); // no room left
    }

    [Fact]
    public void Insight_FillsOnlyTheRoomLeft()
    {
        // No DBC, diagnostics and error frames (like the demo): 3 original steps + 1 insight step + export.
        var steps = NextStepsAdvisor.Suggest(new NextStepsContext(0, false, 3, 2, 0, ConformanceFindingCount: 9, DtcStoryCount: 4));
        Assert.Equal([NextStepActions.LoadDbc, NextStepActions.OpenUds, NextStepActions.OpenErrors, NextStepActions.OpenConformance,
            NextStepActions.ExportForAi], steps.Select(s => s.ActionId));
    }
}
