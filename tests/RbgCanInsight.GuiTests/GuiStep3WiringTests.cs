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
}
