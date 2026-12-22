using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B1.B1TestSupport;

namespace RbgCanInsight.Tests.Events.B1;

public sealed class BusErrorDetectorTests
{
    private static readonly BusErrorDetector Detector = new();

    private static TraceBuilder Background(double fromMs = 0, int count = 20) =>
        new TraceBuilder().At(fromMs).Periodic(0x100, [1, 2, 3, 4, 5, 6, 7, 8], count, 1);

    private static VehicleEventServices Bitrate(int bps) =>
        VehicleEventServices.Empty.With(new BusErrorSettings { DefaultBitRate = bps });

    [Fact]
    public void Registered_InTheBusErrorSlot() => AssertRegistered<BusErrorDetector>(VehicleEventSlots.BusError);

    [Fact]
    public void EmptyTrace_NoEvents() => Assert.Empty(Run(Detector, []));

    [Fact]
    public void TraceWithoutErrorFrames_NoEvents() =>
        Assert.Empty(Run(Detector, Background(count: 200).ToFrames()));

    [Fact]
    public void SingleErrorFrame_IsNotABurst()
    {
        var frames = Background().ErrorFrame().Advance(1).Periodic(0x100, [0], 5, 1).ToFrames();
        Assert.Empty(Run(Detector, frames));
    }

    [Fact]
    public void ErrorBurst_BoundaryAtMinimum()
    {
        var below = Background().ErrorBurst(2, 0.5).Periodic(0x100, [0], 3, 1).ToFrames();
        Assert.Empty(Run(Detector, below));
        var exact = Background().ErrorBurst(3, 0.5).Periodic(0x100, [0], 3, 1).ToFrames();
        var e = Assert.Single(Run(Detector, exact));
        Assert.Equal(BusErrorDetector.BurstKind, e.KindId);
        Assert.Equal(VehicleEventSeverity.Warning, e.Severity);
        Assert.Equal(VehicleEventConfidence.Observed, e.Confidence);
        Assert.Contains("3 error frames", e.Description);
        Assert.Equal("CAN 1", e.Source);
        Assert.Equal(VehicleEventCategory.BusState, e.Category);
    }

    [Fact]
    public void ErrorBurst_CitesFirstAndLastErrorFrame()
    {
        var frames = Background().ErrorBurst(5, 0.5).Periodic(0x100, [0], 3, 1).ToFrames();
        var e = Assert.Single(Run(Detector, frames));
        Assert.Equal([20, 24], e.FrameIndices);
        Assert.Equal(frames[20].TimestampNanoseconds, e.TimestampNanoseconds);
    }

    [Fact]
    public void GoodFrameBetweenErrors_SplitsTheBurst()
    {
        var b = Background().ErrorBurst(2, 0.5).Frame(0x100, [1]).Advance(0.5).ErrorBurst(2, 0.5)
            .Periodic(0x100, [1], 2, 1);
        Assert.Empty(Run(Detector, b.ToFrames()));
    }

    [Fact]
    public void WideSpacing_SplitsTheBurst()
    {
        // 30 ms between errors exceeds the 20 ms continuation limit.
        var b = Background().ErrorBurst(2, 30).ErrorBurst(2, 30).Periodic(0x100, [1], 2, 1);
        Assert.Empty(Run(Detector, b.ToFrames()));
    }

    [Fact]
    public void FewerThanPassiveThreshold_NoInferredEvents()
    {
        var frames = Background().ErrorBurst(15, 0.2).Periodic(0x100, [1], 5, 1).ToFrames();
        var events = Run(Detector, frames);
        Assert.Equal([BusErrorDetector.BurstKind], events.Select(e => e.KindId));
    }

    [Fact]
    public void ErrorPassive_InferredAtTheSixteenthError_WithAssumptionWording()
    {
        var frames = Background().ErrorBurst(16, 0.2).Periodic(0x100, [1], 5, 1).ToFrames();
        var passive = Assert.Single(Run(Detector, frames), e => e.KindId == BusErrorDetector.ErrorPassiveKind);
        Assert.Equal(VehicleEventConfidence.Inferred, passive.Confidence);
        Assert.Contains("inferred", passive.Description);
        Assert.Contains("assumes", passive.Description);
        Assert.Equal(35, passive.FrameIndices[0]);
        Assert.Equal(20, passive.FrameIndices[1]);
    }

    [Fact]
    public void BusOff_UnknownBitRate_UsesFallbackAndSaysSo()
    {
        var frames = Background().BusOffBurst(16, 0.2, 100).Periodic(0x100, [1], 5, 1).ToFrames();
        var events = Run(Detector, frames);
        var off = Assert.Single(events, e => e.KindId == BusErrorDetector.BusOffKind);
        Assert.Equal(VehicleEventConfidence.Inferred, off.Confidence);
        Assert.Equal(VehicleEventSeverity.Error, off.Severity);
        Assert.Contains("bit rate unknown", off.Description);
        Assert.Contains("inferred", off.Description);
        Assert.Equal(35, off.FrameIndices[0]);
        var recovery = Assert.Single(events, e => e.KindId == BusErrorDetector.RecoveryKind);
        Assert.Equal(36, recovery.FrameIndices[0]);
        Assert.Contains("recovery", recovery.Description);
        Assert.True(recovery.TimestampNanoseconds > off.TimestampNanoseconds);
    }

    [Fact]
    public void BusOff_KnownBitRate_SilenceThresholdIs128x11Bits()
    {
        // 500 kbit/s: 1408 bit times = 2.816 ms.
        var below = Background().ErrorBurst(16, 0.2).Silence(2.4).Periodic(0x100, [1], 2, 1).ToFrames();
        Assert.DoesNotContain(Run(Detector, below, Bitrate(500_000)), e => e.KindId == BusErrorDetector.BusOffKind);
        var above = Background().ErrorBurst(16, 0.2).Silence(2.8).Periodic(0x100, [1], 2, 1).ToFrames();
        var off = Assert.Single(Run(Detector, above, Bitrate(500_000)), e => e.KindId == BusErrorDetector.BusOffKind);
        Assert.Contains("128 x 11 bit times", off.Description);
        Assert.Contains("500000 bit/s", off.Description);
    }

    [Fact]
    public void BusOff_PerChannelBitRateOverridesDefault()
    {
        var settings = new BusErrorSettings
        {
            BitRatesByChannel = new Dictionary<int, int> { [1] = 125_000 }, DefaultBitRate = 1_000_000
        };
        Assert.Equal(11264000L, settings.BusOffSilenceNanoseconds(1));
        Assert.Equal(1_408_000L, settings.BusOffSilenceNanoseconds(0));
        Assert.Equal(1_408_000L, settings.BusOffSilenceNanoseconds(5));
        Assert.Null(new BusErrorSettings().BusOffSilenceNanoseconds(0));
    }

    [Fact]
    public void BurstWithoutSilence_IsNotBusOff()
    {
        var frames = Background().ErrorBurst(20, 0.2).Periodic(0x100, [1], 5, 1).ToFrames();
        Assert.DoesNotContain(Run(Detector, frames), e => e.KindId == BusErrorDetector.BusOffKind);
    }

    [Fact]
    public void BurstThenLogEnds_NoBusOffClaim()
    {
        var frames = Background().ErrorBurst(20, 0.2).Silence(500).ToFrames();
        var events = Run(Detector, frames);
        Assert.DoesNotContain(events, e => e.KindId is BusErrorDetector.BusOffKind or BusErrorDetector.RecoveryKind);
        Assert.Contains(events, e => e.KindId == BusErrorDetector.BurstKind);
    }

    [Fact]
    public void BusOffMinErrors_BoundaryIsInclusive()
    {
        var f15 = Background().ErrorBurst(15, 0.2).Silence(100).Periodic(0x100, [1], 2, 1).ToFrames();
        Assert.DoesNotContain(Run(Detector, f15), e => e.KindId == BusErrorDetector.BusOffKind);
        var f16 = Background().ErrorBurst(16, 0.2).Silence(100).Periodic(0x100, [1], 2, 1).ToFrames();
        Assert.Contains(Run(Detector, f16), e => e.KindId == BusErrorDetector.BusOffKind);
    }

    [Fact]
    public void Channels_AreIsolated()
    {
        // Channel 0 bursts but channel 1 keeps talking: still bus-off for channel 0 only.
        var b = new TraceBuilder().At(0).Periodic(0x100, [1], 5, 1);
        b.OnChannel(0).ErrorBurst(16, 0.2);
        b.OnChannel(1).At(5).Periodic(0x200, [1], 100, 1);
        b.OnChannel(0).At(150).Periodic(0x100, [1], 2, 1);
        var events = Run(Detector, b.ToFrames());
        Assert.All(events, e => Assert.Equal("CAN 1", e.Source));
        Assert.Contains(events, e => e.KindId == BusErrorDetector.BusOffKind);
    }

    [Fact]
    public void ErrorsOnTwoChannels_ProduceSeparateBursts()
    {
        var b = new TraceBuilder().At(0);
        b.OnChannel(0).ErrorBurst(4, 0.1);
        b.OnChannel(1).At(0).ErrorBurst(4, 0.1);
        b.OnChannel(0).Advance(1).Frame(0x100, [1]);
        b.OnChannel(1).Frame(0x100, [1]);
        var events = Run(Detector, b.ToFrames()).Where(e => e.KindId == BusErrorDetector.BurstKind).ToList();
        Assert.Equal(["CAN 1", "CAN 2"], events.Select(e => e.Source).OrderBy(s => s));
    }

    [Fact]
    public void InterleavedChannelsDoNotBreakABurst()
    {
        var b = new TraceBuilder().At(0);
        for (var i = 0; i < 5; i++)
        {
            b.OnChannel(0).ErrorFrame();
            b.OnChannel(1).Frame(0x200, [1]);
            b.Advance(0.2);
        }
        Assert.Single(Run(Detector, b.ToFrames()), e => e.KindId == BusErrorDetector.BurstKind);
    }

    [Fact]
    public void ErrorRate_SustainedErrorsRaiseOneEvent()
    {
        // 1 error every 40 ms (no bursts) for 2 s = 25 per second.
        var b = Background();
        for (var i = 0; i < 50; i++) b.ErrorFrame().Advance(20).Frame(0x100, [1]).Advance(20);
        var events = Run(Detector, b.ToFrames());
        var rate = Assert.Single(events, e => e.KindId == BusErrorDetector.RateKind);
        Assert.Contains("High error rate on CAN 1", rate.Description);
        Assert.DoesNotContain(events, e => e.KindId == BusErrorDetector.BurstKind);
    }

    [Fact]
    public void ErrorRate_BelowThreshold_NoEvent()
    {
        var b = Background();
        for (var i = 0; i < 15; i++) b.ErrorFrame().Advance(20).Frame(0x100, [1]).Advance(20);
        Assert.DoesNotContain(Run(Detector, b.ToFrames()), e => e.KindId == BusErrorDetector.RateKind);
    }

    [Fact]
    public void ErrorRate_SecondEpisodeAfterQuietPeriodRaisesAgain()
    {
        var b = Background();
        for (var i = 0; i < 25; i++) b.ErrorFrame().Advance(20).Frame(0x100, [1]).Advance(20);
        b.Silence(3000).Frame(0x100, [1]).Advance(10);
        for (var i = 0; i < 25; i++) b.ErrorFrame().Advance(20).Frame(0x100, [1]).Advance(20);
        Assert.Equal(2, Run(Detector, b.ToFrames()).Count(e => e.KindId == BusErrorDetector.RateKind));
    }

    [Fact]
    public void CustomSettings_ChangeBurstThreshold()
    {
        var frames = Background().ErrorBurst(2, 0.5).Periodic(0x100, [1], 2, 1).ToFrames();
        var services = VehicleEventServices.Empty.With(new BusErrorSettings { BurstMinErrors = 2 });
        Assert.Single(Run(Detector, frames, services));
    }

    [Fact]
    public void InvalidSettings_ProduceNothingInsteadOfThrowing()
    {
        var frames = Background().ErrorBurst(20, 0.2).Silence(100).Periodic(0x100, [1], 2, 1).ToFrames();
        var services = VehicleEventServices.Empty.With(new BusErrorSettings { BurstMinErrors = 0 });
        Assert.Empty(Run(Detector, frames, services));
    }

    private static CanFrame Fd(long ns, uint id, bool passive) =>
        new(0, id, new byte[8], ns, CanFrameFlags.FlexibleDataRate | CanFrameFlags.CanFdErrorStateKnown |
            (passive ? CanFrameFlags.CanFdErrorPassive : CanFrameFlags.None));

    [Fact]
    public void Esi_PassiveThenActive_AreObservedEvents()
    {
        CanFrame[] frames = [Fd(1_000_000, 0x123, false), Fd(2_000_000, 0x123, true), Fd(3_000_000, 0x123, true),
            Fd(4_000_000, 0x123, false)];
        var events = Run(Detector, frames);
        Assert.Equal([BusErrorDetector.EsiPassiveKind, BusErrorDetector.EsiActiveKind], events.Select(e => e.KindId));
        Assert.All(events, e => Assert.Equal(VehicleEventConfidence.Observed, e.Confidence));
        Assert.Equal([1], events[0].FrameIndices);
        Assert.Contains("0x123", events[0].Source);
    }

    [Fact]
    public void Esi_FirstFrameAlreadyPassive_IsReported()
    {
        var events = Run(Detector, [Fd(1_000_000, 0x55, true)]);
        Assert.Equal(BusErrorDetector.EsiPassiveKind, Assert.Single(events).KindId);
    }

    [Fact]
    public void Esi_TrackedPerIdentifier()
    {
        var events = Run(Detector, [Fd(1, 0x10, true), Fd(2, 0x11, false), Fd(3, 0x11, true), Fd(4, 0x10, true)]);
        Assert.Equal(2, events.Count);
    }

    [Fact]
    public void Esi_AbsentWithoutKnownState()
    {
        Assert.Empty(Run(Detector, new TraceBuilder().At(1).Periodic(0x100, [1], 5, 1).ToFrames()));
    }

    [Fact]
    public void BurstFinder_ReturnsRunsWithNextFrame()
    {
        var frames = Background(count: 3).ErrorBurst(3, 0.2).Periodic(0x100, [1], 2, 1).ToFrames();
        var burst = Assert.Single(BusErrorBurstFinder.Find(frames, _ => 20_000_000));
        Assert.Equal([3, 4, 5], burst.FrameIndices);
        Assert.Equal(6, burst.NextFrameIndex);
        Assert.Equal(3, burst.Count);
    }

    [Fact]
    public void BurstFinder_EmptyAndNoErrors()
    {
        Assert.Empty(BusErrorBurstFinder.Find([], _ => 1));
        Assert.Empty(BusErrorBurstFinder.Find(Background().ToFrames(), _ => 1));
    }

    [Fact]
    public void RealisticScenario_SeveralChannelsAndRecovery()
    {
        var b = new TraceBuilder().At(0);
        b.OnChannel(0).Periodic(0x100, [1, 2], 50, 10);
        b.OnChannel(0).ErrorBurst(40, 0.15).Silence(250);
        b.OnChannel(0).Periodic(0x100, [1, 2], 20, 10);
        b.OnChannel(1).At(0).Periodic(0x300, [1], 100, 10);
        var events = Run(Detector, b.ToFrames(), Bitrate(500_000));
        var kinds = events.Select(e => e.KindId).ToHashSet();
        Assert.Contains(BusErrorDetector.BurstKind, kinds);
        Assert.Contains(BusErrorDetector.ErrorPassiveKind, kinds);
        Assert.Contains(BusErrorDetector.BusOffKind, kinds);
        Assert.Contains(BusErrorDetector.RecoveryKind, kinds);
        Assert.All(events, e => Assert.Equal("CAN 1", e.Source));
        var off = events.Single(e => e.KindId == BusErrorDetector.BusOffKind);
        var recovery = events.Single(e => e.KindId == BusErrorDetector.RecoveryKind);
        Assert.InRange(recovery.TimestampNanoseconds - off.TimestampNanoseconds, 249_000_000, 251_000_000);
    }

    [Fact]
    public void Deterministic() =>
        AssertDeterministic(Detector, Background().BusOffBurst(20, 0.2, 100).Periodic(0x100, [1], 5, 1).ToFrames());

    [Fact]
    public void Cancellable() =>
        AssertCancellable(Detector, Background().BusOffBurst(20, 0.2, 100).Periodic(0x100, [1], 5, 1).ToFrames());

    [Fact]
    public void Pipeline_RunsTheDetectorAndStampsItsSlot()
    {
        var frames = Background().BusOffBurst(20, 0.2, 100).Periodic(0x100, [1], 5, 1).ToFrames();
        var result = VehicleEventPipeline.Default.Run(Context(frames));
        Assert.Contains(result.Where(e => e.DetectorId == VehicleEventSlots.BusError), e => e.KindId == BusErrorDetector.BusOffKind);
    }
}
