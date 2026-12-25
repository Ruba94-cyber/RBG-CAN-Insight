using System.IO;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Definitions;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>A truck recording with one J1939 fault and one refused UDS read: history, signals around it, report.</summary>
public sealed class GuiDtcHistoryTests
{
    private const string Recording =
        "date Tue Jul 07 10:00:00.000 2026\n" +
        "base hex  timestamps absolute\n" +
        "internal events logged\n" +
        "0.000000 1 100 Rx d 8 32 20 00 00 00 00 00 00\n" +
        "1.000000 1 100 Rx d 8 7D 28 00 00 00 00 00 00\n" +
        "1.200000 1 18FECA00x Rx d 8 40 FF 6E 00 04 01 FF FF\n" +
        "2.000000 1 7E0 Rx d 8 03 22 F1 90 00 00 00 00\n" +
        "2.020000 1 7E8 Rx d 8 03 7F 22 78 00 00 00 00\n" +
        "2.520000 1 7E8 Rx d 8 03 7F 22 33 00 00 00 00\n";


    [Theory]
    [InlineData(0, "Trace loaded:", "en")]
    [InlineData(1, "Traccia caricata:", "it")]
    public void AJ1939FaultHasAHistorySignalsAroundItAndAReport(int language, string loaded, string tag)
    {
        using var ui = new GuiSession(languageIndex: language);
        var shots = Environment.GetEnvironmentVariable("RBG_SCREENSHOT_DIR");
        void Shot(AutomationElement element, string name)
        {
            if (string.IsNullOrEmpty(shots)) return;
            Directory.CreateDirectory(shots);
            Thread.Sleep(500);
            Capture.Element(element).ToFile(Path.Combine(shots, $"{tag}-{name}.png"));
        }

        var path = Path.Combine(ui.Root, "truck.asc");
        File.WriteAllText(path, Recording);
        ui.Navigate("nav.dbc");
        ui.Click("dbc.load");
        ui.ChooseFile(ui.DbcPath);
        ui.AwaitStatus("1 DBC");
        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(path);
        ui.AwaitStatus(loaded);

        ui.Navigate("nav.events");
        ui.Click("insight.tab.dtc");
        ui.Until(() => ui.Visible("dtc.grid")
            .FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem)).FirstOrDefault(), "DTC row");
        // The single story is selected on arrival, with its detail and buttons ready.
        ui.Until(() => ui.Visible("dtc.openFrame").IsEnabled ? "enabled" : null, "open frame enabled");
        Assert.Contains("SPN 110 FMI 4", ui.Visible("dtc.detailText").Name);
        Shot(ui.Main, "dtc");

        var report = Path.Combine(ui.Root, "dtc.html");
        ui.Click("dtc.exportReport");
        ui.ChooseFile(report);
        ui.AwaitFile(report, minimumBytes: 500);
        var html = ui.Until(() =>
        {
            try { var text = File.ReadAllText(report); return text.Contains("</html>") ? text : null; }
            catch (IOException) { return null; }
        }, "finished report");
        Assert.Contains("SPN 110 FMI 4", html);
        Assert.Contains("EngineData.EngCoolantTemp", html);
        // The report speaks the language of the interface and keeps the official failure mode name.
        Assert.Contains(language == 0 ? "DTC stories" : "Storie DTC", html);
        Assert.Contains("Voltage below normal or shorted to low source", html);
        if (language == 1) Assert.Contains("Tensione sotto la norma o in corto verso massa", html);
        if (!string.IsNullOrEmpty(shots)) File.Copy(report, Path.Combine(shots, $"{tag}-dtc.html"), true);
        var pdf = Path.Combine(ui.Root, "dtc.pdf");
        ui.Click("dtc.exportReport");
        ui.ChooseFile(pdf);
        ui.AwaitFile(pdf, minimumBytes: 500);
        ui.Until(() =>
        {
            try { return File.ReadAllText(pdf).Contains("%%EOF") ? "written" : null; }
            catch (IOException) { return null; }
        }, "finished PDF");
        if (!string.IsNullOrEmpty(shots)) File.Copy(pdf, Path.Combine(shots, $"{tag}-dtc.pdf"), true);

        ui.Click("dtc.signalsAround");
        var window = ui.WindowWithTitle(language == 0 ? "Nearby CAN signal changes" : "Variazioni vicine");
        ui.Until(() => window.FindFirstDescendant(cf => cf.ByAutomationId("investigation.nearbyChangeGrid"))
            ?.FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem)).FirstOrDefault(), "signal change row");
        Shot(window, "around");
        window.Close();

        ui.Navigate("nav.uds");
        var refused = ui.Until(() => ui.Visible("uds.conversationsGrid")
            .FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem))
            .FirstOrDefault(item => item.FindAllDescendants().Any(cell => cell.Name == "ReadDataByIdentifier")),
            "refused read");
        refused.Patterns.SelectionItem.Pattern.Select();
        ui.Until(() => ui.Visible("uds.conversationDetailText").Name.Contains(
            language == 0 ? "security access is needed first" : "accesso di sicurezza") ? "explained" : null, "explanation");
        Assert.True(ui.Visible("uds.conversationSignals").IsEnabled);
        Shot(ui.Main, "uds");
    }
}
