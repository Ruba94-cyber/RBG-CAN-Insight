using System.Text;
using System.Text.Json;
using System.Xml;
using RbgCanInsight.Analysis.Projects;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class VectorConfigurationImportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"rbg-vec-import-{Guid.NewGuid():N}");

    public VectorConfigurationImportTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { } }

    [Fact]
    public void ImportsSnapshotJsonWithResolvedAndMissingItems()
    {
        var dbc = Path.Combine(_dir, "veh.dbc");
        var asc = Path.Combine(_dir, "run.asc");
        File.WriteAllText(dbc, "VERSION \"\"\nBO_ 256 Engine: 8 ECU\n SG_ Speed : 0|16@1+ (1,0) [0|300] \"km/h\" Rx\n");
        File.WriteAllText(asc, "date Thu Jan 01 00:00:00.000 1970\nbase hex  timestamps absolute\n0.000000 1 100 Rx d 8 00 00 00 00 00 00 00 00\n");

        var snapPath = Path.Combine(_dir, "bench.vector-snapshot.json");
        var snap = new VectorMetadataSnapshot(
            "BenchConfig",
            [new VectorOfflineSourceMetadata("run.asc")],
            [new VectorDatabaseMetadata("veh.dbc", 0), new VectorDatabaseMetadata("missing.dbc", 1)],
            [new VectorDiagnosticMetadata("missing.cdd", "ECU_A", "CAN1", "CAN", "Port1")]);
        File.WriteAllText(snapPath, JsonSerializer.Serialize(snap));

        var report = VectorConfigurationImportManager.Import(snapPath);
        Assert.Equal("BenchConfig", report.ConfigurationName);
        Assert.Equal("Snapshot", report.ImportMethod);
        Assert.Equal(2, report.ImportedCount);
        Assert.Equal(2, report.MissingCount);
        Assert.Single(report.ResolvedTracePaths);
        Assert.Single(report.ResolvedDbcSources);
        Assert.Equal(0, report.ResolvedDbcSources[0].BusChannel);
    }

    [Fact]
    public void ImportsSyntheticCfgDirectoryAndReportsUnsupportedBinaryVisualsWithoutModifyingCfg()
    {
        var cfg = Path.Combine(_dir, "sample.cfg");
        var cfgBytes = Encoding.ASCII.GetBytes("SYNTHETIC_CFG_HEADER_DO_NOT_MODIFY");
        File.WriteAllBytes(cfg, cfgBytes);
        File.WriteAllText(cfg + ".ini", "[Runtime]\nEnableChangeInfo=1\n[CAPL]\nShareEqualStringConstants=1\n");
        File.WriteAllText(Path.Combine(_dir, "bus.dbc"), "VERSION \"\"\nBO_ 256 Engine: 8 ECU\n SG_ Speed : 0|16@1+ (1,0) [0|300] \"km/h\" Rx\n");
        File.WriteAllText(Path.Combine(_dir, "panel.xvp"),
            """
            <?xml version="1.0" encoding="utf-8"?>
            <Panel Type="Vector.CANalyzer.Panels.PanelSerializer, Vector.CANalyzer.Panels.Serializer, Version=20.2.89.0">
              <Object Type="Vector.CANalyzer.Panels.Runtime.Panel" Name="Panel" ControlName="SpeedMonitor">
                <Object Type="Vector.CANalyzer.Panels.Design.TextBoxControl" Name="TB1" ControlName="SpeedBox">
                  <Property Name="DescriptionText">Speed:</Property>
                  <Property Name="ReadOnlyControl">True</Property>
                  <Property Name="SymbolConfiguration">8;16;bus;;Engine;Speed;1;;;-1;;;Value;;;0</Property>
                </Object>
              </Object>
            </Panel>
            """);
        File.WriteAllText(Path.Combine(_dir, "vars.vsysvar"),
            """
            <?xml version="1.0" encoding="utf-8"?>
            <systemvariables version="4">
              <namespace name="DemoNS">
                <variable name="TargetSpeed" type="int" unit="km/h" startValue="0">
                  <valuetable name="TargetSpeed" definesMinMax="false">
                    <valuetableentry value="0" lowerBound="0" upperBound="0" description="Stop" displayString="Stop" />
                    <valuetableentry value="1" lowerBound="1" upperBound="1" description="Cruise" displayString="Cruise" />
                  </valuetable>
                </variable>
              </namespace>
            </systemvariables>
            """);

        var report = VectorConfigurationImportManager.Import(cfg);
        Assert.Equal(cfgBytes, File.ReadAllBytes(cfg)); // Non-destructive
        Assert.Equal("CfgDirectoryAndIni", report.ImportMethod);
        Assert.Equal(3, report.ImportedCount);   // .cfg.ini + .xvp + .vsysvar
        Assert.Equal(1, report.PartialCount);    // bus.dbc (co-located)
        Assert.Equal(3, report.UnsupportedCount); // Graphics, Trace/Desktop, CAPL derived
        Assert.Single(report.Panels);
        Assert.Single(report.Panels[0].Controls);
        Assert.Equal("Speed", report.Panels[0].Controls[0].SignalOrVariableName);
        var panelItem = Assert.Single(report.Items, i => i.Category == "Panel (XVP)");
        Assert.Contains("1 matched in DBC", panelItem.Detail);
        Assert.Single(report.SystemVariables);
        Assert.Equal("TargetSpeed", report.SystemVariables[0].Name);
        Assert.NotNull(report.SystemVariables[0].ValueTable);
        Assert.Equal("Cruise", report.SystemVariables[0].ValueTable!["1"]);
    }

    [Fact]
    public void BuildsAndRoundTripsSharedVisualizationWithAlarmAxisBounds()
    {
        var dbcPath = Path.Combine(_dir, "veh.dbc");
        File.WriteAllText(dbcPath, "VERSION \"\"\nBO_ 256 Engine: 8 ECU\n SG_ Speed : 0|16@1+ (1,0) [0|300] \"km/h\" Rx\n");
        var xvpPath = Path.Combine(_dir, "speed.xvp");
        File.WriteAllText(xvpPath,
            """
            <?xml version="1.0" encoding="utf-8"?>
            <Panel Type="Vector.CANalyzer.Panels.PanelSerializer, Vector.CANalyzer.Panels.Serializer, Version=20.2.89.0">
              <Object Type="Vector.CANalyzer.Panels.Runtime.Panel" Name="Panel" ControlName="SpeedPanel">
                <Object Type="Vector.CANalyzer.Panels.Design.TextBoxControl" Name="TB1" ControlName="SpeedBox">
                  <Property Name="AlarmGeneralSettings">1;0;10;220</Property>
                  <Property Name="SymbolConfiguration">8;16;veh;;Engine;Speed;1</Property>
                </Object>
              </Object>
            </Panel>
            """);

        var report = VectorConfigurationImportManager.Import(xvpPath);
        var ctrl = Assert.Single(report.Panels[0].Controls);
        Assert.Equal(10d, ctrl.MinAlarm);
        Assert.Equal(220d, ctrl.MaxAlarm);

        RbgCanInsight.Dbc.DbcDatabase db;
        using (var reader = File.OpenText(dbcPath))
            db = new RbgCanInsight.Dbc.DbcParser().Parse("veh", reader);
        var msg = db.Messages[256];
        var sig = Assert.Single(msg.Signals);
        var tl = new RbgCanInsight.Analysis.SignalTimeline(msg, sig, "veh", 0, 256u, false, 0);

        var cfg = VectorConfigurationImportManager.BuildVisualizationConfiguration("SpeedPanel", report.Panels, [tl]);
        Assert.NotNull(cfg);
        Assert.Single(cfg!.Bindings);
        Assert.NotNull(cfg.Extras?.Axes);
        var axis = Assert.Single(cfg.Extras!.Axes!);
        Assert.Equal(10d, axis.Min);
        Assert.Equal(220d, axis.Max);

        var outCfg = Path.Combine(_dir, "shared.rbgconfig");
        VectorConfigurationImportManager.SaveSharedVisualization(outCfg, cfg);
        var reloaded = new RbgCanInsight.Analysis.NativeAnalysisConfigurationStore(outCfg).Read();
        Assert.Equal("SpeedPanel", reloaded.Name);
        Assert.Single(reloaded.Bindings);
    }

    [Fact]
    public void RejectsXmlWithDtdEntityInXvp()
    {
        var xvp = Path.Combine(_dir, "xxe.xvp");
        File.WriteAllText(xvp, "<!DOCTYPE foo [<!ENTITY bar \"baz\">]><Panel/>");
        Assert.Throws<XmlException>(() => VectorConfigurationImportManager.Import(xvp));
    }

    [Fact]
    public async Task CliImportVectorWritesProjectAndReport()
    {
        var dbc = Path.Combine(_dir, "veh.dbc");
        File.WriteAllText(dbc, "VERSION \"\"\nBO_ 256 Engine: 8 ECU\n SG_ Speed : 0|16@1+ (1,0) [0|300] \"km/h\" Rx\n");
        var snapPath = Path.Combine(_dir, "cli.vector-snapshot.json");
        File.WriteAllText(snapPath, JsonSerializer.Serialize(new VectorMetadataSnapshot(
            "CliBench", [], [new VectorDatabaseMetadata("veh.dbc", 0)], [])));

        var outProj = Path.Combine(_dir, "cli.rbgproj");
        var outRep = Path.Combine(_dir, "cli-report.json");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = await RbgCanInsight.Cli.CliCommands.RunAsync(
            ["import-vector", snapPath, "--out", outProj, "--report", outRep], stdout, stderr);

        Assert.Equal(0, code);
        Assert.True(File.Exists(outProj));
        Assert.True(File.Exists(outRep));
        Assert.Contains("Imported=1", stdout.ToString());
    }
}
