using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Dbc;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B1.B1TestSupport;

namespace RbgCanInsight.Tests.R2.C1;

public sealed class PlausibilityDetectorTests
{
    private static readonly PlausibilityDetector Detector = new();

    private static DbcSignal Sig(string name, int start, int bits, double factor = 1, double min = 0, double max = 0,
        IReadOnlyDictionary<long, string>? table = null) =>
        new(name, start, bits, DbcByteOrder.Intel, false, factor, 0, min, max, "", "", ValueDescriptions: table);

    private static VehicleEventServices Dbc(uint id, bool extended, params DbcSignal[] signals) =>
        VehicleEventServices.Empty.With(new VehicleEventDatabases([new DbcDatabase("Synthetic",
            new Dictionary<uint, DbcMessage>
            {
                [id] = new DbcMessage(id, "Msg", 8, "ECU", extended, signals)
            })]));

    /// <summary>One frame per row (10 ms apart) from byte columns.</summary>
    private static List<CanFrame> Rows(uint id, Func<int, byte[]> bytes, int count, double periodMs = 10, bool extended = false)
    {
        var b = new TraceBuilder().At(0);
        for (var i = 0; i < count; i++) b.Frame(id, bytes(i), extended).Advance(periodMs);
        return b.ToFrames();
    }

    [Fact]
    public void Registered_AndSilentWithoutDatabases() =>
        Assert.Empty(Run(Detector, Rows(0x100, i => [(byte)i, 0, 0, 0, 0, 0, 0, 0], 50)));

    [Fact]
    public void Registered() => AssertRegistered<PlausibilityDetector>(VehicleEventSlots.SignalPlausibility);

    [Fact]
    public void DbcRange_ExcursionIsOneEventWithCount()
    {
        var services = Dbc(0x100, false, Sig("Temp", 0, 8, 1, 0, 100));
        var frames = Rows(0x100, i => [(byte)(i is >= 10 and <= 14 ? 200 : 50 + i % 3), 0, 0, 0, 0, 0, 0, 0], 40);
        var e = Assert.Single(Run(Detector, frames, services), x => x.KindId == PlausibilityDetector.OutOfRangeKind);
        Assert.Contains("5 sample(s)", e.Description);
        Assert.Contains("200", e.Description);
        Assert.Equal([10, 14], e.FrameIndices);
    }

    [Fact]
    public void ValueOnTheRangeLimit_IsNotFlagged_AndUndeclaredRangeIsIgnored()
    {
        var onLimit = Dbc(0x100, false, Sig("Temp", 0, 8, 1, 0, 100));
        Assert.Empty(Run(Detector, Rows(0x100, i => [(byte)(i % 2 == 0 ? 100 : 99), 0, 0, 0, 0, 0, 0, 0], 40), onLimit));
        var none = Dbc(0x100, false, Sig("Temp", 0, 8));
        Assert.DoesNotContain(Run(Detector, Rows(0x100, i => [(byte)(i * 5), 0, 0, 0, 0, 0, 0, 0], 40), none),
            x => x.KindId == PlausibilityDetector.OutOfRangeKind);
    }

    [Fact]
    public void ValueTable_ReportsEachUnknownRawValueOnce()
    {
        var table = new Dictionary<long, string> { [0] = "Off", [1] = "On" };
        var services = Dbc(0x100, false, Sig("Mode", 0, 8, table: table));
        var frames = Rows(0x100, i => [(byte)(i is 5 or 6 or 20 ? 7 : i % 2), 0, 0, 0, 0, 0, 0, 0], 30);
        var events = Run(Detector, frames, services).Where(x => x.KindId == PlausibilityDetector.NotInTableKind).ToList();
        Assert.Single(events);
        Assert.Equal(VehicleEventSeverity.Info, events[0].Severity);
    }

    [Fact]
    public void J1939States_ErrorAndNotAvailableTransitions()
    {
        var services = Dbc(0x18FEF100, true, Sig("Speed", 0, 8, 1, 0, 250));
        var frames = Rows(0x18FEF100, i => [(byte)(i switch { < 10 => 50, 10 or 11 => 0xFE, < 20 => 60, _ => 0xFF }), 0, 0, 0, 0, 0, 0, 0], 30, extended: true);
        var events = Run(Detector, frames, services);
        Assert.Single(events, x => x.KindId == PlausibilityDetector.J1939ErrorKind);
        Assert.Single(events, x => x.KindId == PlausibilityDetector.J1939NotAvailableKind);
        // 0xFE / 0xFF are not "out of range" findings in a J1939 message.
        Assert.DoesNotContain(events, x => x.KindId == PlausibilityDetector.OutOfRangeKind);
    }

    [Fact]
    public void J1939NotAvailableFromTheStart_IsNormalAndSilent()
    {
        var services = Dbc(0x18FEF100, true, Sig("Speed", 0, 8, 1, 0, 250));
        Assert.Empty(Run(Detector, Rows(0x18FEF100, _ => [0xFF, 0, 0, 0, 0, 0, 0, 0], 30, extended: true), services));
    }

    [Fact]
    public void FrozenSignal_WithLiveNeighbours_IsReportedOnce()
    {
        var services = Dbc(0x100, false, Sig("Frozen", 0, 8), Sig("Live", 8, 8));
        // Frozen changes during the first 2 s, then holds 42 for 20 s while Live keeps changing every frame.
        var frames = Rows(0x100, i => [(byte)(i < 200 ? i % 50 : 42), (byte)(i % 200), 0, 0, 0, 0, 0, 0], 2200);
        var e = Assert.Single(Run(Detector, frames, services), x => x.KindId == PlausibilityDetector.StuckKind);
        Assert.Contains("Frozen", e.Description);
        Assert.Contains("frozen at 42", e.Description);
    }

    [Fact]
    public void SignalAloneInItsMessageOrConstantFromTheStart_IsNotFrozen()
    {
        var alone = Dbc(0x100, false, Sig("Only", 0, 8));
        var aloneEvents = Run(Detector, Rows(0x100, i => [(byte)(i < 100 ? i % 7 : 3), 0, 0, 0, 0, 0, 0, 0], 3000), alone);
        Assert.True(aloneEvents.Count == 0, string.Join("; ", aloneEvents.Select(x => x.Description)));
        var config = Dbc(0x100, false, Sig("Config", 0, 8), Sig("Live", 8, 8));
        Assert.DoesNotContain(Run(Detector, Rows(0x100, i => [9, (byte)(i % 100), 0, 0, 0, 0, 0, 0], 3000), config),
            x => x.KindId == PlausibilityDetector.StuckKind);
    }

    [Fact]
    public void RampWithSpike_ProducesOneRateEvent()
    {
        var services = Dbc(0x100, false, Sig("Pressure", 0, 8, 1, 0, 255));
        var frames = Rows(0x100, i => [(byte)(i == 150 ? 240 : 20 + i / 2), 0, 0, 0, 0, 0, 0, 0], 200);
        var events = Run(Detector, frames, services);
        var rate = Assert.Single(events, x => x.KindId == PlausibilityDetector.RateKind);
        Assert.Equal(150, rate.PrimaryFrameIndex);
        Assert.DoesNotContain(events, x => x.KindId == PlausibilityDetector.OutOfRangeKind);
    }

    [Fact]
    public void SmoothRamp_NoRateEvent()
    {
        var services = Dbc(0x100, false, Sig("Pressure", 0, 8, 1, 0, 255));
        Assert.Empty(Run(Detector, Rows(0x100, i => [(byte)(10 + i), 0, 0, 0, 0, 0, 0, 0], 200), services));
    }

    [Fact]
    public void Dropout_ToZero_ReportedWithoutADuplicateRateEvent()
    {
        var services = Dbc(0x100, false, Sig("Rpm", 0, 8, 1, 0, 255));
        var frames = Rows(0x100, i => [(byte)(i < 100 ? 120 + i % 5 : i == 100 ? 0 : 122), 0, 0, 0, 0, 0, 0, 0], 130);
        var events = Run(Detector, frames, services);
        Assert.Single(events, x => x.KindId == PlausibilityDetector.DropoutKind);
        Assert.DoesNotContain(events, x => x.KindId == PlausibilityDetector.RateKind && x.PrimaryFrameIndex == 100);
    }

    [Fact]
    public void StaticCounter_Reported_ButChangingCounterIsNot()
    {
        var services = Dbc(0x100, false, Sig("AliveCounter", 0, 4), Sig("Value", 8, 8));
        var events = Run(Detector, Rows(0x100, i => [3, (byte)(i % 9), 0, 0, 0, 0, 0, 0], 40), services);
        Assert.Single(events, x => x.KindId == PlausibilityDetector.StaticCounterKind);
        Assert.Empty(Run(Detector, Rows(0x100, i => [(byte)(i % 16), (byte)(i % 9), 0, 0, 0, 0, 0, 0], 40), services));
    }

    [Fact]
    public void EventBudgetAndIncludeExclude()
    {
        var signal = Sig("Temp", 0, 8, 1, 0, 100);
        var frames = Rows(0x100, i => [(byte)(i % 2 == 0 ? 200 : 50), 0, 0, 0, 0, 0, 0, 0], 100);
        var capped = Dbc(0x100, false, signal).With(new PlausibilitySettings { MaxEventsPerSignal = 3 });
        Assert.Equal(3, Run(Detector, frames, capped).Count);
        var excluded = Dbc(0x100, false, signal).With(new PlausibilitySettings { ExcludeSignals = ["Msg.Temp"] });
        Assert.Empty(Run(Detector, frames, excluded));
        var includedOther = Dbc(0x100, false, signal).With(new PlausibilitySettings { IncludeSignals = ["Other"] });
        Assert.Empty(Run(Detector, frames, includedOther));
        var disabled = Dbc(0x100, false, signal).With(new PlausibilitySettings { Enabled = false });
        Assert.Empty(Run(Detector, frames, disabled));
    }

    [Fact]
    public void Cancellation_Determinism_Pipeline()
    {
        var services = Dbc(0x100, false, Sig("Temp", 0, 8, 1, 0, 100));
        var frames = Rows(0x100, i => [(byte)(i % 120), 0, 0, 0, 0, 0, 0, 0], 6000);
        AssertCancellable(Detector, frames, services);
        AssertDeterministic(Detector, frames, services);
        var piped = VehicleEventPipeline.Default.Run(Context(frames, services), CancellationToken.None);
        Assert.Contains(piped, e => e.DetectorId == VehicleEventSlots.SignalPlausibility);
    }

    [Fact]
    public void Persistence_NotRequiredForDefaults_ComposerAddsSettings()
    {
        var services = VehicleEventServicesComposer.Compose(null, null, null, null);
        Assert.NotNull(services.Get<PlausibilitySettings>());
        var custom = VehicleEventServicesComposer.Compose(new VehicleEventSettings
        {
            Plausibility = new PlausibilitySettings { StuckNanoseconds = 5_000_000_000L, ExcludeSignals = ["A"] }
        }, null, null, null);
        Assert.Equal(5_000_000_000L, custom.Get<PlausibilitySettings>()!.StuckNanoseconds);
        var back = ProjectVehicleEventSettings.ToSettings(System.Text.Json.JsonSerializer.Deserialize<ProjectVehicleEventSettings>(
            System.Text.Json.JsonSerializer.Serialize(ProjectVehicleEventSettings.FromSettings(
                new VehicleEventSettings { Plausibility = new PlausibilitySettings { CheckStuck = false, ExcludeSignals = ["A"], StuckMinSiblingChanges = 9 } })))).Plausibility;
        Assert.False(back.CheckStuck);
        Assert.Equal(["A"], back.ExcludeSignals);
        Assert.Equal(9, back.StuckMinSiblingChanges);
        Assert.Equal(new PlausibilitySettings().StuckNanoseconds, ProjectVehicleEventSettings.ToSettings(new ProjectVehicleEventSettings()).Plausibility.StuckNanoseconds);
        var bad = new ProjectVehicleEventSettings { Plausibility = new ProjectPlausibilitySettings { StuckNanoseconds = -1, CheckRateOfChange = false } };
        Assert.Equal(new PlausibilitySettings().StuckNanoseconds, ProjectVehicleEventSettings.ToSettings(bad).Plausibility.StuckNanoseconds);
    }
}
