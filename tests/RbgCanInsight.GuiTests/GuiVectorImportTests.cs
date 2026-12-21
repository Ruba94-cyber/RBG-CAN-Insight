using System.Text;
using System.Text.Json;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Xunit;

namespace RbgCanInsight.GuiTests;

[Trait("Category", "WindowsFlaUI")]
public sealed class GuiVectorImportTests
{
    [Fact]
    public void VectorConfigurationImportDialogLoadsSyntheticSnapshotIntoWorkspace()
    {
        using var ui = new GuiSession();
        var dbc = Path.Combine(ui.Root, "demo.dbc");
        var asc = Path.Combine(ui.Root, "demo.asc");
        File.WriteAllText(dbc,
            "VERSION \"\"\nBO_ 291 SensorFrame: 8 ECU\n SG_ Temperature : 0|8@1+ (1,-40) [-40|215] \"degC\" Rx\n");
        File.WriteAllText(asc,
            "date Thu Jan 01 00:00:00.000 1970\nbase hex  timestamps absolute\n" +
            "0.000000 1 123 Rx d 8 32 00 00 00 00 00 00 00\n");
        var snapPath = Path.Combine(ui.Root, "bench.vector-snapshot.json");
        File.WriteAllText(snapPath, JsonSerializer.Serialize(new
        {
            ConfigurationName = "GuiBench",
            OfflineSources = new[] { new { FilePath = "demo.asc" } },
            Databases = new[] { new { FilePath = "demo.dbc", BusChannelZeroBased = 0 } },
            DiagnosticDescriptions = Array.Empty<object>()
        }));

        OpenImportDialog(ui, snapPath);

        var dlg = ui.WindowWithTitle("Vector Configuration Import");
        var summary = dlg.FindFirstDescendant(cf => cf.ByAutomationId("vectorImport.summary"))?.AsLabel();
        Assert.NotNull(summary);
        Assert.Contains("Imported: 2", summary!.Text);
        Assert.NotNull(dlg.FindFirstDescendant(cf => cf.ByAutomationId("vectorImport.grid")));

        var loadBtn = dlg.FindFirstDescendant(cf => cf.ByAutomationId("vectorImport.loadWorkspace"))?.AsButton();
        Assert.NotNull(loadBtn);
        loadBtn!.Invoke();

        ui.AwaitStatus("Imported 'GuiBench': 1 DBC(s), 0 catalog(s), 1 trace(s)");
    }

    [Fact]
    public void VectorConfigurationImportDialogInspectsSyntheticCfgNonDestructively()
    {
        using var ui = new GuiSession();
        var cfgDir = Path.Combine(ui.Root, "cfg-folder");
        Directory.CreateDirectory(cfgDir);
        var cfg = Path.Combine(cfgDir, "sample.cfg");
        var originalBytes = Encoding.ASCII.GetBytes("SYNTHETIC_CFG_TEST_BYTES");
        File.WriteAllBytes(cfg, originalBytes);
        File.WriteAllText(cfg + ".ini", "[Runtime]\nEnableChangeInfo=1\n");
        File.WriteAllText(Path.Combine(cfgDir, "bus.dbc"),
            "VERSION \"\"\nBO_ 291 SensorFrame: 8 ECU\n SG_ Temperature : 0|8@1+ (1,-40) [-40|215] \"degC\" Rx\n");
        File.WriteAllText(Path.Combine(cfgDir, "panel.xvp"),
            """
            <?xml version="1.0" encoding="utf-8"?>
            <Panel Type="Vector.CANalyzer.Panels.PanelSerializer, Vector.CANalyzer.Panels.Serializer, Version=20.2.89.0">
              <Object Type="Vector.CANalyzer.Panels.Runtime.Panel" Name="Panel" ControlName="DemoPanel">
                <Object Type="Vector.CANalyzer.Panels.Design.TextBoxControl" Name="TB1" ControlName="TempBox">
                  <Property Name="DescriptionText">Temp:</Property>
                  <Property Name="ReadOnlyControl">True</Property>
                  <Property Name="SymbolConfiguration">8;16;bus;;SensorFrame;Temperature;1;;;-1;;;Value;;;0</Property>
                </Object>
              </Object>
            </Panel>
            """);

        OpenImportDialog(ui, cfg);

        var dlg = ui.WindowWithTitle("Vector Configuration Import");
        var summary = dlg.FindFirstDescendant(cf => cf.ByAutomationId("vectorImport.summary"))?.AsLabel();
        Assert.NotNull(summary);
        Assert.Contains("Imported: 2", summary!.Text);
        Assert.Contains("Partial (folder): 1", summary.Text);
        Assert.Contains("Unsupported: 3", summary.Text);
        Assert.NotNull(dlg.FindFirstDescendant(cf => cf.ByAutomationId("vectorImport.statusFilter")));
        Assert.NotNull(dlg.FindFirstDescendant(cf => cf.ByAutomationId("vectorImport.search")));

        var loadBtn = dlg.FindFirstDescendant(cf => cf.ByAutomationId("vectorImport.loadWorkspace"))?.AsButton();
        Assert.NotNull(loadBtn);
        loadBtn!.Invoke();

        ui.AwaitStatus("Imported 'sample': 1 DBC(s), 0 catalog(s), 0 trace(s)");
        Assert.Equal(originalBytes, File.ReadAllBytes(cfg));
    }

    private static void OpenImportDialog(GuiSession ui, string path)
    {
        var utilities = ui.Find("utilities.panel")!;
        if (utilities.Patterns.ExpandCollapse.IsSupported &&
            utilities.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value == ExpandCollapseState.Collapsed)
            utilities.Patterns.ExpandCollapse.Pattern.Expand();

        var btn = ui.Until(() => ui.Find("utilities.importVectorConfiguration"), "visible import vector button");
        if (btn.IsOffscreen) btn.Patterns.ScrollItem.Pattern.ScrollIntoView();
        ui.Click("utilities.importVectorConfiguration");
        ui.ChooseFile(path);
    }
}
