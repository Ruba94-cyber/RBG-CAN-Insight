using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.E2E;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Gateway;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using Xunit;

namespace RbgCanInsight.Tests.R2.D;

public sealed class Step4WiringTests
{
    [Fact]
    public void DefaultFormRoundTripsTheDefaultSettings()
    {
        var original = new VehicleEventSettings();
        var form = VehicleEventSettingsForm.From(original);
        Assert.Empty(form.Validate());
        var back = form.ToSettings(original);
        Assert.Equal(original.CycleTiming, back.CycleTiming);
        Assert.Equal(original.Plausibility with { IncludeSignals = [], ExcludeSignals = [] }, back.Plausibility);
        Assert.Equal(original.DriveCycle.BusSilenceNanoseconds, back.DriveCycle.BusSilenceNanoseconds);
        Assert.Equal(original.Gateway.MaxLatencyMilliseconds, back.Gateway.MaxLatencyMilliseconds);
        Assert.Empty(back.E2e.Configs);
    }

    [Fact]
    public void CycleTimingFieldsAreAppliedAndValidated()
    {
        var form = VehicleEventSettingsForm.From(new VehicleEventSettings());
        form.CycleTolerancePercent = "35";
        form.CycleTimeoutFactor = "5";
        form.CycleLearn = true;
        var s = form.ToSettings(new VehicleEventSettings());
        Assert.Equal(0.35, s.CycleTiming.Tolerance, 6);
        Assert.Equal(5, s.CycleTiming.TimeoutFactor);
        Assert.True(s.CycleTiming.LearnPeriods);
        form.CycleTimeoutFactor = "1";
        Assert.Contains(form.Validate(), e => e.StartsWith("Cycle timing: timeout factor"));
        form.CycleEnabled = false;
        Assert.DoesNotContain(form.Validate(), e => e.StartsWith("Cycle timing"));
        Assert.False(form.ToSettings(new VehicleEventSettings()).CycleTiming.Enabled);
    }

    [Fact]
    public void E2eRowsBuildProfilesWithTheirLayouts()
    {
        var form = VehicleEventSettingsForm.From(new VehicleEventSettings());
        form.E2eConfigs.Add(new E2eConfigForm { Channel = "1", IdHex = "1A0", ProfileIndex = 2, DataIdHex = "12345678", FirstByte = "2", PayloadLength = "20" });
        form.E2eConfigs.Add(new E2eConfigForm { Channel = "2", IdHex = "1A1", ProfileIndex = 6, DataIdHex = "1A2B", FirstByte = "0", CounterBit = "8" });
        Assert.Empty(form.Validate());
        var cfgs = form.ToSettings(new VehicleEventSettings()).E2e.Configs;
        Assert.Equal(E2eProfile.P04, cfgs[0].Profile);
        Assert.Equal(0x12345678u, cfgs[0].DataId32);
        Assert.Equal(2, cfgs[0].HeaderByteOffset);
        Assert.Equal(E2eProfile.P11, cfgs[1].Profile);
        Assert.Equal(1, cfgs[1].Channel);
        Assert.Equal(8, cfgs[1].CounterBitOffset);
        // Round trip through From keeps the rows.
        var again = VehicleEventSettingsForm.From(new VehicleEventSettings { E2e = new E2eEventSettings { Configs = cfgs } });
        Assert.Equal(2, again.E2eConfigs.Count);
        Assert.Equal("12345678", again.E2eConfigs[0].DataIdHex);
    }

    [Fact]
    public void E2eRowErrorsNameTheRow()
    {
        var form = VehicleEventSettingsForm.From(new VehicleEventSettings());
        form.E2eConfigs.Add(new E2eConfigForm { IdHex = "zz", DataIdHex = "1" });
        form.E2eConfigs.Add(new E2eConfigForm { IdHex = "100", ProfileIndex = 3, DataIdHex = "1", FirstByte = "9", CounterBit = "16" });
        var errors = form.Validate();
        Assert.Contains(errors, e => e.StartsWith("E2E stream 1:"));
        Assert.Contains(errors, e => e.StartsWith("E2E stream 2:"));
    }

    [Fact]
    public void GatewayRoutesAndSuggestions()
    {
        var frames = new List<CanFrame>();
        for (var i = 0; i < 20; i++)
        {
            byte[] data = [(byte)i, (byte)(i * 7), 3];
            frames.Add(new CanFrame(0, 0x100, data, i * 10_000_000L));
            frames.Add(new CanFrame(1, 0x300, data, i * 10_000_000L + 2_000_000));
        }
        var form = VehicleEventSettingsForm.From(new VehicleEventSettings());
        Assert.Equal(1, form.AddSuggestedRoutes(GatewayLatencyAnalyzer.SuggestRoutes(frames)));
        Assert.Equal(0, form.AddSuggestedRoutes(GatewayLatencyAnalyzer.SuggestRoutes(frames)));
        Assert.Empty(form.Validate());
        var route = Assert.Single(form.ToSettings(new VehicleEventSettings()).Gateway.Routes);
        Assert.True(route.Inferred);
        Assert.Equal(0x300u, route.DestinationId);
        Assert.Equal(1, route.DestinationChannel);
        form.GatewayRoutes[0].ComparedBytes = "0, 1, 99";
        Assert.Contains(form.Validate(), e => e.StartsWith("Gateway route 1:"));
        form.GatewayRoutes[0].ComparedBytes = "";
        form.GatewayWindowMilliseconds = "5";
        Assert.Contains(form.Validate(), e => e.Contains("match window"));
    }

    [Fact]
    public void DriveCycleAndPlausibilityFields()
    {
        var form = VehicleEventSettingsForm.From(new VehicleEventSettings());
        form.DriveIgnitionKeys = "Db|Msg|Ign\nDb|Msg|Ign\n";
        form.DriveEngineKeys = "Db|Eng|Rpm";
        form.DriveBusSilenceSeconds = "12";
        form.PlausStuck = false;
        form.PlausExcludeSignals = "Msg.Counter";
        var s = form.ToSettings(new VehicleEventSettings());
        Assert.Equal(["Db|Msg|Ign"], s.DriveCycle.IgnitionSignalKeys);
        Assert.Equal(["Db|Eng|Rpm"], s.DriveCycle.EngineSignalKeys);
        Assert.Equal(12_000_000_000L, s.DriveCycle.BusSilenceNanoseconds);
        Assert.False(s.Plausibility.CheckStuck);
        Assert.False(s.Plausibility.Includes("Msg", "Counter"));
        form.DriveBusSilenceSeconds = "0";
        Assert.Contains(form.Validate(), e => e.StartsWith("Drive cycle: bus silence"));
    }

    [Fact]
    public void ProjectPersistenceKeepsTheEditedValues()
    {
        var form = VehicleEventSettingsForm.From(new VehicleEventSettings());
        form.CycleTimeoutFactor = "4";
        form.E2eConfigs.Add(new E2eConfigForm { IdHex = "1A0", ProfileIndex = 4, DataIdHex = "1A2B", FirstByte = "1" });
        var settings = form.ToSettings(new VehicleEventSettings());
        var stored = RbgCanInsight.Analysis.Projects.ProjectVehicleEventSettings.FromSettings(settings);
        var restored = RbgCanInsight.Analysis.Projects.ProjectVehicleEventSettings.ToSettings(stored);
        Assert.Equal(4, restored.CycleTiming.TimeoutFactor);
        Assert.Equal(E2eProfile.P06, Assert.Single(restored.E2e.Configs).Profile);
    }

    [Fact]
    public void E2eCheckLogicHandlesAllSevenProfiles()
    {
        Assert.Equal((0, 0), E2eCheckLogic.DefaultLayout(E2eProfile.P04));
        Assert.Equal((0, 8), E2eCheckLogic.DefaultLayout(E2eProfile.P11));
        Assert.Equal((0, 16), E2eCheckLogic.DefaultLayout(E2eProfile.P05));
        Assert.Equal("Header start byte", E2eCheckLogic.LayoutCaptions(E2eProfile.P07).First);
        Assert.Equal(E2eProfile.P11, E2eCheckLogic.ParseProfile("p11"));
        Assert.Equal(E2eProfile.P04, E2eCheckLogic.ParseProfile("Profile 4"));
        Assert.Null(E2eCheckLogic.ParseProfile("p3"));
        var id = new E2eIdEntry(0, 0x100, false, 10);
        var (cfg, error) = E2eCheckLogic.BuildConfig(id, E2eProfile.P04, "12345678", "10", "0", null, 16);
        Assert.Null(error);
        Assert.Equal(0x12345678u, cfg!.DataId32);
        Assert.True(cfg.IsWideProfile);
        Assert.NotNull(E2eCheckLogic.BuildConfig(id, E2eProfile.P01, "123456789", null, null, null, 8).Error);
        Assert.NotNull(E2eCheckLogic.BuildConfig(id, E2eProfile.P06, "1A2B", null, "7", null, 8).Error);
    }

    [Fact]
    public void DtcStoryRowShowsTheCycleColumn()
    {
        var frames = new List<CanFrame>();
        for (var i = 0; i < 40; i++) frames.Add(new CanFrame(0, 0x100, [1], (i < 20 ? i : i + 10_000) * 100_000_000L));
        var model = DriveCycleSegmenter.Build(frames, []);
        Assert.True(model.Cycles.Count >= 2);
        var story = new DtcStory(DtcProtocol.Uds, "ECU 1", 0x123456, "0x123456", 0, 0,
            [new DtcStoryStep(0, DtcStoryStepKind.Active, 0x09, "", [25])], 0, 0, false, 0x09);
        var row = Assert.Single(DtcStoryRow.Build([story], model));
        Assert.Equal("cycle 2 (inferred)", row.CycleText);
    }
}
