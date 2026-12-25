using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>R2-23: "Open demo" also loads the synthetic demo CDD, so the diagnostic views show catalog-sourced names with
/// a source tag. Offline only; every wait polls a condition. Runs only on an interactive Windows desktop (CI).</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiDemoCatalogTests
{
    private static void OpenDemo(GuiSession ui)
    {
        ui.Click("dashboard.openDemo");
        ui.AwaitStatus("Trace loaded:");
        // The demo loads the trace, the DBC and the CDD and only then switches to the Trace view.
        ui.Visible("trace.grid");
    }

    private static string AllText(AutomationElement element) =>
        string.Join(" ", element.FindAllDescendants().Select(e => e.Name));

    [Fact]
    public void ConversationDetailNamesTheDidFromTheDemoCdd()
    {
        using var ui = new GuiSession();
        OpenDemo(ui);
        ui.Navigate("nav.uds");
        var grid = ui.Visible("uds.conversationsGrid");
        // The CDD finishes loading after the trace view appears; the VIN row carries the catalog name once it did.
        var row = ui.Until(() => grid.FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem))
            .FirstOrDefault(r => AllText(r).Contains("0xF190")), "the VIN read conversation");
        row.Press(); // UI Automation selection: mouse coordinates are wrong under display scaling
        var detail = ui.Until(() => ui.Find("uds.conversationDetailText") is { IsOffscreen: false } t &&
            t.Name.Contains("VehicleIdentificationNumber") ? t : null, "catalog DID name in the conversation detail");
        Assert.Contains("[source: CDD]", detail.Name);
    }

    [Fact]
    public void DtcStoriesShowTheDtcTextFromTheDemoCdd()
    {
        using var ui = new GuiSession();
        OpenDemo(ui);
        ui.Navigate("nav.events");
        ui.Click("insight.tab.dtc");
        var grid = ui.Visible("dtc.grid");
        var row = ui.Until(() => grid.FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem))
            .FirstOrDefault(r => AllText(r).Contains("Throttle position sensor circuit high")), "DTC description from the CDD");
        Assert.Contains("[source: CDD]", AllText(row));
    }

    [Fact]
    public void IdentityCardNamesTheVinDidFromTheDemoCdd()
    {
        using var ui = new GuiSession();
        OpenDemo(ui);
        ui.Navigate("nav.events");
        ui.Click("insight.tab.identity");
        ui.Visible("identity.summary");
        // The cards are an ItemsControl (not exposed as one element): search the window's text elements.
        ui.Until(() => ui.Main.FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
            .Any(t => t.Name.Contains("VehicleIdentificationNumber [source: CDD]")) ? "named" : null,
            "catalog DID name on the identity card");
    }
}
