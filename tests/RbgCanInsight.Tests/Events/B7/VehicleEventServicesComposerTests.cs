using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Dbc;
using RbgCanInsight.Diagnostics;
using Xunit;
using static RbgCanInsight.Tests.Events.B6.B6TestSupport;

namespace RbgCanInsight.Tests.Events.B7;

public sealed class VehicleEventServicesComposerTests
{
    private static SignalTimeline Timeline(string signalName, uint id = 0x100)
    {
        var signal = new DbcSignal(signalName, 0, 8, DbcByteOrder.Intel, false, 1, 0, 0, 255, "", "X");
        return new SignalTimeline(new DbcMessage(id, "Msg" + id.ToString("X"), 8, "X", false, [signal]), signal, "db", 0);
    }

    [Fact]
    public void NothingConfigured_GivesDefaultsAndNoOptionalInputs()
    {
        var s = VehicleEventServicesComposer.Compose(null, null, null, null);
        Assert.NotNull(s.Get<BusErrorSettings>());
        Assert.NotNull(s.Get<PowerStateSettings>());
        Assert.NotNull(s.Get<IsoTpConformanceSettings>());
        Assert.Empty(s.Get<VehicleEventDatabases>()!.Databases);
        Assert.False(s.Has<NmConfiguration>());
        Assert.False(s.Has<SignalRuleEventInputs>());
        Assert.False(s.Has<SpecConformanceCatalogs>());
    }

    [Fact]
    public void CatalogsAndDatabasesAreForwarded()
    {
        var catalog = Catalog([Did(0xF190)]);
        var db = new DbcDatabase("db", new Dictionary<uint, DbcMessage>());
        var s = VehicleEventServicesComposer.Compose(null, [db], [catalog], null);
        Assert.Same(catalog, Assert.Single(s.Get<SpecConformanceCatalogs>()!.Catalogs));
        Assert.Same(catalog, Assert.Single(s.Get<VehicleEventDidCatalogs>()!.Catalogs));
        Assert.Same(db, Assert.Single(s.Get<VehicleEventDatabases>()!.Databases));
    }

    [Fact]
    public void ConfiguredNmAndInvalidNm()
    {
        var good = new VehicleEventSettings { NetworkManagement = new NmConfiguration { BaseId = 0x500, NodeCount = 8 } };
        Assert.Equal(0x500u, VehicleEventServicesComposer.Compose(good, null, null, null).Get<NmConfiguration>()!.BaseId);
        var bad = new VehicleEventSettings { NetworkManagement = new NmConfiguration { NodeCount = 0 } };
        Assert.False(VehicleEventServicesComposer.Compose(bad, null, null, null).Has<NmConfiguration>());
    }

    [Fact]
    public void PowerStateSignalsAreResolvedByKeyAndSorted()
    {
        var a = Timeline("Ign", 0x100);
        var b = Timeline("Other", 0x101);
        var settings = new VehicleEventSettings { PowerStateSignalKeys = [a.Key, "missing"] };
        var s = VehicleEventServicesComposer.Compose(settings, null, null, [b, a]);
        Assert.Same(a, Assert.Single(s.Get<PowerStateSettings>()!.StateSignals));
    }

    [Fact]
    public void SignalRulesNeedTimelinesAndRules()
    {
        var t = Timeline("Temp");
        var rule = new SignalLevelRule("hot", t.Key, 90);
        var settings = new VehicleEventSettings { LevelRules = [rule] };
        Assert.False(VehicleEventServicesComposer.Compose(settings, null, null, null).Has<SignalRuleEventInputs>());
        Assert.False(VehicleEventServicesComposer.Compose(null, null, null, [t]).Has<SignalRuleEventInputs>());
        var inputs = VehicleEventServicesComposer.Compose(settings, null, null, [t]).Get<SignalRuleEventInputs>()!;
        Assert.Equal(rule, Assert.Single(inputs.LevelRules!));
        Assert.Same(t, Assert.Single(inputs.Timelines));
    }

    [Fact]
    public void ComposedServicesDriveTheDefaultPipeline()
    {
        var trace = new Synthetic.TraceBuilder()
            .UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41, 0x42]).Advance(5)
            .UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41, 0x42]);
        var services = VehicleEventServicesComposer.Compose(null, null, [Catalog([Did(0xF405)])], null);
        var ctx = new VehicleEventContext(trace.ToFrames(), [], null, VehicleEventContext.DefaultGapThresholdNanoseconds, services);
        var result = VehicleEventPipeline.Default.RunDetailed(ctx, CancellationToken.None);
        Assert.Empty(result.Failures);
        Assert.Contains(result.Events, e => e.DetectorId == VehicleEventSlots.SpecConformance);
    }
}

public sealed class ProjectVehicleEventSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rbgproj-ve-" + Guid.NewGuid().ToString("N"));
    public ProjectVehicleEventSettingsTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static VehicleEventSettings Sample() => new()
    {
        NetworkManagement = new NmConfiguration
        {
            Flavor = NmFlavor.Osek, BaseId = 0x600, NodeCount = 16, IsExtended = false, Channel = 2,
            NodeByteIndex = 0, ControlByteIndex = 1, ActiveWakeupMask = 0x20, NodeTimeoutNanoseconds = 2_000_000_000L
        },
        PowerState = new PowerStateSettings
        {
            BusSilenceNanoseconds = 7_000_000_000L, IncludeDiagnosticPowerEvents = false, MaxChangesPerSignal = 50
        },
        PowerStateSignalKeys = ["db|ign"],
        SignalRules =
        [
            new SignalRuleDefinition("rise", new SignalTriggerRule("db|temp", SignalTriggerMode.CrossesAbove, 80, null, 0, 1000),
                VehicleEventSeverity.Error),
            new SignalRuleDefinition("state", new SignalTriggerRule("db|gear", SignalTriggerMode.EntersNamedState, 0, "Reverse"))
        ],
        LevelRules = [new SignalLevelRule("hot", "db|temp", 95, SignalLevelDirection.Below, 2, 500, VehicleEventSeverity.Info)]
    };

    private AnalysisProject Reload(AnalysisProject project)
    {
        var path = Path.Combine(_root, "p.rbgproj");
        ProjectStore.Save(path, project);
        return ProjectStore.Load(path).Project;
    }

    [Fact]
    public void SettingsRoundTripThroughTheProjectFile()
    {
        var original = Sample();
        var loaded = Reload(new AnalysisProject { Name = "x", VehicleEvents = ProjectVehicleEventSettings.FromSettings(original) });
        var back = ProjectVehicleEventSettings.ToSettings(loaded.VehicleEvents);
        Assert.Equal(original.NetworkManagement, back.NetworkManagement);
        Assert.Equal(original.PowerState, back.PowerState);
        Assert.Equal(original.PowerStateSignalKeys, back.PowerStateSignalKeys);
        Assert.Equal(original.SignalRules, back.SignalRules);
        Assert.Equal(original.LevelRules, back.LevelRules);
    }

    [Fact]
    public void OldProjectWithoutTheSectionLoadsWithDefaults()
    {
        var path = Path.Combine(_root, "old.rbgproj");
        File.WriteAllText(path, "{\"schemaVersion\":1,\"name\":\"old\",\"traceMergeMode\":\"ByTime\"}");
        var project = ProjectStore.Load(path).Project;
        Assert.Null(project.VehicleEvents);
        var s = ProjectVehicleEventSettings.ToSettings(project.VehicleEvents);
        Assert.Null(s.NetworkManagement);
        Assert.Empty(s.SignalRules);
        Assert.Equal(new PowerStateSettings(), s.PowerState);
    }

    [Fact]
    public void ProjectWithoutSettingsDoesNotWriteTheSection()
    {
        var path = Path.Combine(_root, "n.rbgproj");
        ProjectStore.Save(path, new AnalysisProject { Name = "n" });
        Assert.DoesNotContain("vehicleEvents", File.ReadAllText(path));
    }

    [Fact]
    public void InvalidStoredValuesFallBackInsteadOfFailing()
    {
        var path = Path.Combine(_root, "bad.rbgproj");
        File.WriteAllText(path, """
            {"schemaVersion":1,"name":"b","vehicleEvents":{
              "networkManagement":{"nodeCount":0,"future":1},
              "signalRules":[{"name":"","signalKey":"k","mode":"CrossesAbove"},{"name":"ok","signalKey":"k","mode":"Nope"}],
              "levelRules":[{"name":"l","signalKey":"","threshold":1}],
              "newThing":{"a":1}}}
            """);
        var project = ProjectStore.Load(path).Project;
        var s = ProjectVehicleEventSettings.ToSettings(project.VehicleEvents);
        Assert.Null(s.NetworkManagement);
        Assert.Empty(s.SignalRules);
        Assert.Empty(s.LevelRules);
        // Unknown properties survive a save.
        var again = Path.Combine(_root, "again.rbgproj");
        ProjectStore.Save(again, project);
        Assert.Contains("newThing", File.ReadAllText(again));
    }

    [Fact]
    public void ExistingSectionIsKeptWhenTheProjectIsCaptured()
    {
        var project = new AnalysisProject { Name = "k", VehicleEvents = ProjectVehicleEventSettings.FromSettings(Sample()) };
        var capture = ProjectAssembler.Capture(Path.Combine(_root, "c.rbgproj"), project, [], [], [], []);
        Assert.NotNull(capture.Project.VehicleEvents);
    }
}
