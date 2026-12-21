using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>A2 wiring: UDS over Ethernet (DoIP) captures open like any trace and show up in the diagnostics view,
/// labelled with their source. Synthetic capture only; runs on an interactive Windows desktop (CI).</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiStep3WiringTests
{
    private static string AllText(AutomationElement element) =>
        string.Join(" ", element.FindAllDescendants().Select(e => e.Name));

    [Fact]
    public void DoipPcapOpensAndFeedsTheConversationsLabelledEthernet()
    {
        using var ui = new GuiSession();
        var path = Path.Combine(ui.Root, "synthetic-doip.pcapng");
        File.WriteAllBytes(path, new PcapBuilder()
            .Packet(PcapBuilder.Tcp(PcapBuilder.DiagnosticMessage(0x0E80, 0x1010, 0x22, 0xF1, 0x90), 1, 50000, 13400))
            .Packet(PcapBuilder.Tcp(PcapBuilder.DiagnosticMessage(0x1010, 0x0E80, 0x62, 0xF1, 0x90, 0x41, 0x42), 1, 13400, 50000, 2, 1))
            .ToPcapng());
        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(path);
        ui.AwaitStatus("Ethernet / DoIP");
        ui.Navigate("nav.uds");
        var grid = ui.Visible("uds.conversationsGrid");
        ui.Until(() => grid.FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem))
            .FirstOrDefault(r => AllText(r).Contains("Ethernet / DoIP")), "a conversation labelled Ethernet / DoIP");
    }

    /// <summary>A DoIP-only capture is loaded but carries no CAN frames: every workspace must open cleanly
    /// (no error status, no message box) instead of indexing an empty frame list.</summary>
    [Fact]
    public void DoipOnlyCaptureOpensEveryWorkspaceWithoutErrors()
    {
        using var ui = new GuiSession();
        var path = Path.Combine(ui.Root, "synthetic-doip-only.pcapng");
        File.WriteAllBytes(path, new PcapBuilder()
            .Packet(PcapBuilder.Tcp(PcapBuilder.DiagnosticMessage(0x0E80, 0x1010, 0x22, 0xF1, 0x90), 1, 50000, 13400))
            .Packet(PcapBuilder.Tcp(PcapBuilder.DiagnosticMessage(0x1010, 0x0E80, 0x62, 0xF1, 0x90, 0x41, 0x42), 1, 13400, 50000, 2, 1))
            .ToPcapng());
        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(path);
        ui.AwaitStatus("Ethernet / DoIP");

        foreach (var nav in new[] { "nav.dashboard", "nav.trace", "nav.signals", "nav.statistics", "nav.events" })
        {
            ui.Navigate(nav);
            // The destination must render (its nav button stays addressable and the window answers UI Automation)
            // and settle without an error line or a modal dialog.
            ui.Until(() => ui.Find("app.status") is not null ? "ready" : null, "status bar after " + nav);
            Thread.Sleep(400);
            Assert.False(ui.HasMessageBox(), "message box after opening " + nav + ": " + ui.Status);
            var status = ui.Status;
            Assert.DoesNotContain("error", status, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("exception", status, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("failed", status, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("could not", status, StringComparison.OrdinalIgnoreCase);
        }
    }
}
