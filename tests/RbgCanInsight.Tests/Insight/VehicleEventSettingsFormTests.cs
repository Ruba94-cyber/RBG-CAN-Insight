using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Insight;
using Xunit;

namespace RbgCanInsight.Tests.Insight;

public sealed class VehicleEventSettingsFormTests
{
    [Fact]
    public void DefaultSettingsRoundTripUnchanged()
    {
        var original = new VehicleEventSettings();
        var form = VehicleEventSettingsForm.From(original);
        Assert.Empty(form.Validate());
        var back = form.ToSettings(original);
        Assert.Equal(original.BusError, back.BusError);
        Assert.Null(back.NetworkManagement);
        Assert.Equal(original.PowerState.BusSilenceNanoseconds, back.PowerState.BusSilenceNanoseconds);
        Assert.Empty(back.LevelRules);
    }

    [Fact]
    public void ConfiguredSettingsRoundTrip()
    {
        var original = new VehicleEventSettings
        {
            BusError = new BusErrorSettings { BurstMinErrors = 5, DefaultBitRate = 500_000, ErrorRateWindowNanoseconds = 2_500_000_000 },
            NetworkManagement = new NmConfiguration { BaseId = 0x510, NodeCount = 32, Flavor = NmFlavor.Osek, Channel = 1 },
            PowerState = new PowerStateSettings { BusSilenceNanoseconds = 8_000_000_000, IncludeDiagnosticPowerEvents = false },
            PowerStateSignalKeys = ["db|Ignition|KL15"],
            LevelRules = [new SignalLevelRule("Overheat", "db|Coolant|Temp", 110.5, SignalLevelDirection.Above, 2, 500_000_000, VehicleEventSeverity.Error)]
        };
        var back = VehicleEventSettingsForm.From(original).ToSettings(original);
        Assert.Equal(original.BusError, back.BusError);
        Assert.Equal(original.NetworkManagement, back.NetworkManagement);
        Assert.Equal(original.PowerState.BusSilenceNanoseconds, back.PowerState.BusSilenceNanoseconds);
        Assert.False(back.PowerState.IncludeDiagnosticPowerEvents);
        Assert.Equal(original.PowerStateSignalKeys, back.PowerStateSignalKeys);
        Assert.Equal(original.LevelRules, back.LevelRules);
    }

    [Fact]
    public void RulesTheDialogCannotEditArePreserved()
    {
        var original = new VehicleEventSettings
        {
            SignalRules = [new SignalRuleDefinition("Rule", new RbgCanInsight.Analysis.SignalTriggerRule("k", RbgCanInsight.Analysis.SignalTriggerMode.CrossesAbove, 1), VehicleEventSeverity.Info)]
        };
        var form = VehicleEventSettingsForm.From(original);
        Assert.Equal(1, form.PreservedRuleCount);
        Assert.Single(form.ToSettings(original).SignalRules);
    }

    [Theory]
    [InlineData(nameof(VehicleEventSettingsForm.BurstMinErrors), "0", "Burst: minimum errors")]
    [InlineData(nameof(VehicleEventSettingsForm.BurstMinErrors), "abc", "Burst: minimum errors")]
    [InlineData(nameof(VehicleEventSettingsForm.BurstSpacingMilliseconds), "-1", "Burst: maximum spacing")]
    [InlineData(nameof(VehicleEventSettingsForm.ErrorRateWindowSeconds), "1,5", "Error rate: window")]
    [InlineData(nameof(VehicleEventSettingsForm.DefaultBitRateKbps), "x", "Bit rate")]
    [InlineData(nameof(VehicleEventSettingsForm.PowerSilenceSeconds), "0", "Power state: bus silence")]
    public void InvalidBusAndPowerFieldsAreReported(string property, string value, string expected)
    {
        var form = VehicleEventSettingsForm.From(new VehicleEventSettings());
        typeof(VehicleEventSettingsForm).GetProperty(property)!.SetValue(form, value);
        Assert.Contains(form.Validate(), e => e.StartsWith(expected, StringComparison.Ordinal));
        Assert.Throws<InvalidOperationException>(() => form.ToSettings(new VehicleEventSettings()));
    }

    [Fact]
    public void NetworkManagementFieldsAreOnlyCheckedWhenEnabled()
    {
        var form = VehicleEventSettingsForm.From(new VehicleEventSettings());
        form.NmBaseId = "zzz";
        Assert.Empty(form.Validate());
        form.NmEnabled = true;
        Assert.Contains(form.Validate(), e => e.Contains("hexadecimal"));
        form.NmBaseId = "0x7F0";
        form.NmNodeCount = "64";
        Assert.Contains(form.Validate(), e => e.Contains("0x7FF"));
        form.NmExtended = true;
        Assert.Empty(form.Validate());
        Assert.True(form.ToSettings(new VehicleEventSettings()).NetworkManagement!.IsValid);
    }

    [Fact]
    public void SignalRulesNeedANameAKeyAndNumbersAndUniqueNames()
    {
        var form = VehicleEventSettingsForm.From(new VehicleEventSettings());
        form.LevelRules.Add(new LevelRuleForm { Name = " ", SignalKey = "", Threshold = "hot" });
        var errors = form.Validate();
        Assert.Contains(errors, e => e.Contains("a name is required"));
        Assert.Contains(errors, e => e.Contains("a signal key is required"));
        Assert.Contains(errors, e => e.Contains("threshold"));

        form.LevelRules.Clear();
        form.LevelRules.Add(new LevelRuleForm { Name = "A", SignalKey = "k", Threshold = "1" });
        form.LevelRules.Add(new LevelRuleForm { Name = "a", SignalKey = "k2", Threshold = "2", DirectionIndex = 1 });
        Assert.Contains(form.Validate(), e => e.Contains("used more than once"));
    }

    [Fact]
    public void PowerSignalKeysAreOnePerLineAndDeduplicated()
    {
        var form = VehicleEventSettingsForm.From(new VehicleEventSettings());
        form.PowerStateSignalKeys = " a|b \r\n\nc|d\na|b";
        Assert.Equal(["a|b", "c|d"], form.ToSettings(new VehicleEventSettings()).PowerStateSignalKeys);
    }

    [Fact]
    public void ResultIsAcceptedByTheComposerAndTheProjectStore()
    {
        var form = VehicleEventSettingsForm.From(new VehicleEventSettings());
        form.NmEnabled = true;
        form.LevelRules.Add(new LevelRuleForm { Name = "Hot", SignalKey = "k", Threshold = "100", SeverityIndex = 2 });
        var settings = form.ToSettings(new VehicleEventSettings());
        var stored = RbgCanInsight.Analysis.Projects.ProjectVehicleEventSettings.FromSettings(settings);
        var restored = RbgCanInsight.Analysis.Projects.ProjectVehicleEventSettings.ToSettings(stored);
        Assert.Equal(settings.NetworkManagement, restored.NetworkManagement);
        Assert.Equal(settings.LevelRules, restored.LevelRules);
        Assert.NotNull(VehicleEventServicesComposer.Compose(settings, [], [], []));
    }
}
