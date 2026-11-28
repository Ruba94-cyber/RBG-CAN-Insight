using FlaUI.Core.Definitions;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.GuiTests;

[Trait("Category", "WindowsFlaUI")]
public sealed class GuiErrorFrameExportWorkflowTests
{
    [Fact]
    public async Task TrcAndAscVisibleExportReportOmittedErrorsAndUnrepresentedMetadata()
    {
        using var ui = new GuiSession();
        var srcBlf = Path.Combine(ui.Root, "err-mix.blf");
        await TraceExporter.WriteBlfAsync(srcBlf, [
            new CanFrame(0, 0x321, [0xDE, 0xAD], 1_000_000_000, CanFrameFlags.Error),
            new CanFrame(0, 0x123, [0x11, 0x22], 2_000_000_000)
        ]);

        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(srcBlf);
        ui.AwaitStatus("Trace loaded:");

        var trcOut = Path.Combine(ui.Root, "exported.trc");
        ui.Click("trace.exportVisible");
        ui.ChooseFile(trcOut);
        var trcMsg = ui.WindowWithTitle("Export completed with omitted information");
        var trcMsgText = string.Join(" ", trcMsg.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).Select(e => e.Name));
        Assert.Contains("1 error frame(s) were omitted", trcMsgText);
        ui.AnswerMessageBox("Export completed with omitted information", buttonId: 2);
        var trcText = await File.ReadAllTextAsync(trcOut);
        Assert.DoesNotContain("321", trcText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(" 123 ", trcText, StringComparison.OrdinalIgnoreCase);

        var ascOut = Path.Combine(ui.Root, "exported.asc");
        ui.Click("trace.exportVisible");
        ui.ChooseFile(ascOut);
        var ascMsg = ui.WindowWithTitle("Export completed with omitted information");
        var ascMsgText = string.Join(" ", ascMsg.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).Select(e => e.Name));
        Assert.Contains("exported with unrepresented flags or metadata", ascMsgText);
        ui.AnswerMessageBox("Export completed with omitted information", buttonId: 2);
        var ascText = await File.ReadAllTextAsync(ascOut);
        Assert.Contains("ErrorFrame", ascText, StringComparison.Ordinal);
    }
}
