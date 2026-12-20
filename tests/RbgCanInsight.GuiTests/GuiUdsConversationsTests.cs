using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>Offline-only UIA checks of the Conversations view, the default UDS sub-view.
/// Synthetic frames only; every wait polls a condition instead of sleeping a fixed time.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiUdsConversationsTests
{
    private const string Trace = """
        date Tue Jul 07 10:00:00.000 2026
        base hex  timestamps absolute
        internal events logged
        0.000000 1 7E0 Rx d 8 03 22 F1 90 00 00 00 00
        0.002000 1 7E8 Rx d 8 07 62 F1 90 41 42 43 44
        0.100000 1 7E0 Rx d 8 03 22 F1 87 00 00 00 00
        0.103000 1 7E8 Rx d 8 03 7F 22 31 00 00 00 00
        """;

    private static void LoadTrace(GuiSession ui)
    {
        File.WriteAllText(ui.TracePath, Trace);
        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(ui.TracePath);
        ui.AwaitStatus("Trace loaded:");
        ui.Navigate("nav.uds");
    }

    private static AutomationElement[] Rows(GuiSession ui) =>
        ui.Visible("uds.conversationsGrid").FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem));

    [Fact]
    public void ConversationsIsTheDefaultUdsViewAndListsTheExchanges()
    {
        using var ui = new GuiSession();
        LoadTrace(ui);
        // No view selection: the grid must already be there.
        Assert.False(ui.Visible("uds.conversationsGrid").IsOffscreen);
        var rows = ui.Until(() => Rows(ui) is { Length: 2 } r ? r : null, "two conversation rows");
        Assert.Equal(2, rows.Length);
        var transactions = ui.Find("uds.transactionsGrid");
        Assert.True(transactions is null || transactions.IsOffscreen);
    }

    [Fact]
    public void ProblemsFilterKeepsOnlyTheNegativeResponse()
    {
        using var ui = new GuiSession();
        LoadTrace(ui);
        ui.Until(() => Rows(ui) is { Length: 2 } r ? r : null, "two conversation rows");
        ui.Visible("uds.conversationFilter").AsComboBox().Select("Problems");
        var rows = ui.Until(() => Rows(ui) is { Length: 1 } r ? r : null, "one problem row");
        Assert.Contains("requestOutOfRange", string.Join(" ", rows[0].FindAllDescendants().Select(e => e.Name)));
    }

    [Fact]
    public void AdvancedViewsStayReachableAndConversationsCanBeReopened()
    {
        using var ui = new GuiSession();
        LoadTrace(ui);
        ui.Click("uds.viewTransactions");
        Assert.False(ui.Visible("uds.transactionsGrid").IsOffscreen);
        ui.Click("uds.viewConversations");
        Assert.False(ui.Visible("uds.conversationsGrid").IsOffscreen);
        var hidden = ui.Find("uds.transactionsGrid");
        Assert.True(hidden is null || hidden.IsOffscreen);
    }

    [Fact]
    public void EmptyTraceShowsGuidanceInsteadOfABlankGrid()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.uds");
        Assert.NotNull(ui.Visible("uds.conversationsEmpty"));
    }

    [Fact]
    public void SelectingARowDoesNotResizeTheGrid()
    {
        using var ui = new GuiSession();
        LoadTrace(ui);
        var rows = ui.Until(() => Rows(ui) is { Length: 2 } r ? r : null, "two conversation rows");
        var before = ui.Visible("uds.conversationsGrid").BoundingRectangle;
        rows[1].Click();
        // The detail text is a real UIA text element (its Name is the shown text); the surrounding card has no peer.
        var detail = ui.Until(() => ui.Find("uds.conversationDetailText") is { IsOffscreen: false } t
            && !string.IsNullOrWhiteSpace(t.Name) ? t : null, "conversation detail text for the selected row");
        Assert.False(detail.IsOffscreen);
        var after = ui.Visible("uds.conversationsGrid").BoundingRectangle;
        Assert.Equal(before.Height, after.Height);
    }
}
