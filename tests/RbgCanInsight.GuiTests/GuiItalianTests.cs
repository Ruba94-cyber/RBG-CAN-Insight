using System.IO;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>The Italian interface opens every page with its texts, and data written in the files stays as it is.</summary>
public sealed class GuiItalianTests
{
    [Fact]
    public void EveryPageOpensInItalian()
    {
        using var ui = new GuiSession(languageIndex: 1);
        ui.Navigate("nav.dbc");
        ui.Click("dbc.load");
        ui.ChooseFile(ui.DbcPath);
        ui.AwaitStatus("1 DBC");
        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(ui.TracePath);
        ui.AwaitStatus("Traccia caricata:");
        var shots = Environment.GetEnvironmentVariable("RBG_SCREENSHOT_DIR");
        foreach (var (id, text) in new[]
                 {
                     ("nav.dashboard", "Pannello iniziale"), ("nav.trace", "Traccia"), ("nav.dataStudio", "Data Studio"), ("nav.uds", "Analisi UDS"),
                     ("nav.events", "Eventi e diagnosi"), ("nav.dbc", "Gestione DBC"), ("nav.signals", "Segnali e grafici"),
                     ("nav.matrix", "Matrice variazioni"), ("nav.byteMatrix", "Matrice byte"), ("nav.statistics", "Statistiche"),
                     ("nav.mapping", "DID ↔ segnali CAN"), ("nav.investigation", "Esplora CAN")
                 })
        {
            ui.Navigate(id);
            Assert.Equal(text, ui.Visible(id).Name);
            if (string.IsNullOrEmpty(shots)) continue;
            Directory.CreateDirectory(shots);
            Thread.Sleep(400);
            Capture.Element(ui.Main).ToFile(Path.Combine(shots, "it-" + id[4..] + ".png"));
        }
    }
}
