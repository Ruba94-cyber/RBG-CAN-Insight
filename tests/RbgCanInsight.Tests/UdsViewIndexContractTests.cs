using System.Text.RegularExpressions;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>Source-level guards for the UDS sub-view numbering (Conversations = 0, Advanced views 1..12):
/// the XAML panes, quick buttons and AutomationIds must stay consistent with the view model list.</summary>
public sealed class UdsViewIndexContractTests
{
    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "RbgCanInsight.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }

    private static string Read(string relative) => File.ReadAllText(Path.Combine(Root(), relative));

    private static string UdsSection()
    {
        var xaml = Read("src/RbgCanInsight.App/MainWindow.xaml");
        var start = xaml.IndexOf("UDS TRANSACTION ANALYSIS", StringComparison.Ordinal);
        var end = xaml.IndexOf("<!-- ===== Status bar", start, StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        return xaml[start..end];
    }

    private static int ViewChoiceCount()
    {
        var cs = Read("src/RbgCanInsight.App/ViewModels/UdsAnalysisViewModel.cs");
        var m = Regex.Match(cs, @"ViewChoices \{ get; \} =\s*\[(?<items>[^\]]*)\]", RegexOptions.Singleline);
        Assert.True(m.Success);
        return Regex.Matches(m.Groups["items"].Value, "\"[^\"]+\"").Count;
    }

    [Fact]
    public void ConversationsIsFirstViewChoice()
    {
        var cs = Read("src/RbgCanInsight.App/ViewModels/UdsAnalysisViewModel.cs");
        Assert.Matches(@"ViewChoices \{ get; \} =\s*\[""Conversations"", ""Overview""", cs);
        Assert.Equal(13, ViewChoiceCount());
    }

    [Fact]
    public void EveryViewPaneIndexIsInRangeAndEachIndexHasAPane()
    {
        var indices = Regex.Matches(UdsSection(),
                @"Uds\.SelectedViewIndex, Converter=\{StaticResource NavVisibility\}, ConverterParameter=(\d+)")
            .Select(m => int.Parse(m.Groups[1].Value)).ToHashSet();
        Assert.All(indices, i => Assert.InRange(i, 0, ViewChoiceCount() - 1));
        for (var i = 0; i < ViewChoiceCount(); i++)
            Assert.Contains(i, indices);
    }

    [Fact]
    public void QuickButtonTagsAreInRangeAndConversationsButtonIsIndexZero()
    {
        var section = UdsSection();
        var tags = Regex.Matches(section, @"Tag=""(\d+)"" Click=""OnUdsQuickViewClick""")
            .Select(m => int.Parse(m.Groups[1].Value)).ToArray();
        Assert.All(tags, t => Assert.InRange(t, 0, ViewChoiceCount() - 1));
        Assert.Equal(tags.Length, tags.Distinct().Count());
        Assert.Matches(@"Tag=""0"" Click=""OnUdsQuickViewClick""[^>]*uds\.viewConversations|uds\.viewConversations[^>]*", section);
    }

    [Theory]
    [InlineData("uds.conversationsGrid")]
    [InlineData("uds.conversationFilter")]
    [InlineData("uds.viewConversations")]
    [InlineData("uds.conversationProtocol")]
    [InlineData("uds.conversationCertainty")]
    [InlineData("uds.conversationSearch")]
    [InlineData("uds.conversationDetail")]
    [InlineData("uds.conversationsEmpty")]
    [InlineData("uds.viewSelector")]
    [InlineData("uds.transactionsGrid")]
    public void RequiredAutomationIdsExist(string id) => Assert.Contains($"\"{id}\"", UdsSection());

    [Fact]
    public void MainNavigationAutomationIdsAreUnchanged()
    {
        var xaml = Read("src/RbgCanInsight.App/MainWindow.xaml");
        foreach (var id in new[] { "nav.dashboard", "nav.trace", "nav.dbc", "nav.signals", "nav.matrix",
                     "nav.byteMatrix", "nav.dataStudio", "nav.statistics", "nav.mapping", "nav.uds", "nav.investigation" })
        {
            Assert.Contains($"\"{id}\"", xaml);
        }
    }

    [Fact]
    public void GuiTestSurfaceCoverageListsAllThirteenViews()
    {
        var tests = Read("tests/RbgCanInsight.GuiTests/GuiSurfaceCoverageTests.cs");
        Assert.Contains("[InlineData(0, \"uds.conversationsGrid\")]", tests);
        Assert.Contains("[InlineData(12, \"diagnostics.catalogGrid\")]", tests);
    }

    [Fact]
    public void FocusTargetsPointAtTheShiftedViews()
    {
        // UDS<->CAN is 6, DID samples 3, transactions 2, fault memory 4, catalog definitions 12.
        var vm = Read("src/RbgCanInsight.App/ViewModels/UdsAnalysisViewModel.cs");
        Assert.Contains("SelectedViewIndex = 3;", vm);
        Assert.Contains("SelectedViewIndex = 6;", vm);
        Assert.Contains("SelectedViewIndex = 2; // Transactions", vm);
    }
}
