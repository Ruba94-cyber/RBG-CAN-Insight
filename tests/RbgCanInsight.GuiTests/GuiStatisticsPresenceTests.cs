using System.Globalization;
using System.IO;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Definitions;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>A recording without a database: who sends what, and which identifier went silent.</summary>
public sealed class GuiStatisticsPresenceTests
{

    [Theory]
    [InlineData(0, "Trace loaded:", "Stops at 2.000 s", "en")]
    [InlineData(1, "Traccia caricata:", "Si ferma a 2.000 s", "it")]
    public void AnIdentifierThatStopsIsSaidSoAndA29BitSenderIsRead(int language, string loaded, string stops, string tag)
    {
        var text = new StringBuilder("date Tue Jul 07 10:00:00.000 2026\nbase hex  timestamps absolute\ninternal events logged\n");
        for (var i = 0; i <= 100; i++)
        {
            var time = (i / 10d).ToString("F6", CultureInfo.InvariantCulture);
            text.Append(time).Append(" 1 100 Rx d 8 00 00 00 00 00 00 00 00\n");
            if (i <= 20) text.Append(time).Append(" 1 18FEEE00x Rx d 8 00 00 00 00 00 00 00 00\n");
        }
        using var ui = new GuiSession(languageIndex: language);
        var path = Path.Combine(ui.Root, "nodbc.asc");
        File.WriteAllText(path, text.ToString());
        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(path);
        ui.AwaitStatus(loaded);

        ui.Navigate("nav.statistics");
        var cells = ui.Until(() => ui.Visible("statistics.grid")
            .FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem))
            .Select(row => string.Join("|", row.FindAllDescendants().Select(cell => cell.Name)))
            .FirstOrDefault(row => row.Contains("18FEEE00x")), "29-bit row");
        Assert.Contains(stops, cells);
        Assert.Contains("PGN 65262 (J1939?)", cells);
        Assert.Contains("SA 0x00?", cells);

        var shots = Environment.GetEnvironmentVariable("RBG_SCREENSHOT_DIR");
        if (string.IsNullOrEmpty(shots)) return;
        Directory.CreateDirectory(shots);
        Thread.Sleep(500);
        Capture.Element(ui.Main).ToFile(Path.Combine(shots, $"{tag}-stats.png"));
    }
}
