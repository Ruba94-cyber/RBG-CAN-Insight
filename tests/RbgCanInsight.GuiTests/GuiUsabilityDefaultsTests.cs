using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>Defaults for new sessions: Trace opens in "Latest per ID" and the plot opens fit-all.
/// Saved configurations keep their own stored values.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiUsabilityDefaultsTests
{
    [Fact]
    public void TraceOpensInLatestPerIdByDefault()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.trace");
        var mode = ui.Visible("trace.viewMode").AsComboBox();
        Assert.Equal("Latest per ID", mode.SelectedItem.Name);
    }

    [Fact]
    public void ShowAllTraceFramesSwitchesTheTraceViewToAllFrames()
    {
        using var ui = new GuiSession();
        ui.ShowAllTraceFrames();
        Assert.Equal("All frames", ui.Visible("trace.viewMode").AsComboBox().SelectedItem.Name);
    }

    [Fact]
    public void AggregateStatusNamesTheLatestPerIdTraceView()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.dataStudio");
        ui.Click("studio.openRecords");
        ui.ChooseFile(ui.TracePath);
        ui.AwaitStatus("Trace loaded:");
        ui.Click("studio.results");
        ui.Visible("studio.aggregatePanel").Patterns.ExpandCollapse.Pattern.Expand();
        ui.Click("studio.aggregateRun");
        ui.Until(() => ui.Find("studio.aggregateStatus")?.Name.Contains(
                "(Trace view: Latest per ID)", StringComparison.Ordinal) == true ? "named" : null,
            "aggregate status names the Trace view mode", 60);
    }
}
