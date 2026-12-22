using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B1.B1TestSupport;

namespace RbgCanInsight.Tests.Events.B1;

public sealed class NmDetectorTests
{
    private static readonly NmDetector Detector = new();
    private const uint Base = 0x400;

    private static VehicleEventServices Config(NmConfiguration? c = null) =>
        VehicleEventServices.Empty.With(c ?? new NmConfiguration());

    private static TraceBuilder Scenario()
    {
        // Three nodes announce themselves with a 100 ms cycle.
        var b = new TraceBuilder().At(0);
        for (var i = 0; i < 10; i++)
        {
            b.NmFrame(Base, 0x01, 0x01).Advance(10).NmFrame(Base, 0x02, 0x01).Advance(10)
                .NmFrame(Base, 0x03, 0x01).Advance(80);
        }
        return b;
    }

    [Fact]
    public void Registered() => AssertRegistered<NmDetector>(VehicleEventSlots.NetworkManagement);

    [Fact]
    public void WithoutConfiguration_NoEvents_EvenWithNmShapedTraffic() =>
        Assert.Empty(Run(Detector, Scenario().ToFrames()));

    [Fact]
    public void InvalidConfiguration_NoEvents() =>
        Assert.Empty(Run(Detector, Scenario().ToFrames(), Config(new NmConfiguration { NodeCount = 0 })));

    [Fact]
    public void ConfigurationBeyondIdRange_IsInvalid()
    {
        Assert.False(new NmConfiguration { BaseId = 0x7F0, NodeCount = 0x20 }.IsValid);
        Assert.True(new NmConfiguration { BaseId = 0x7F0, NodeCount = 0x10 }.IsValid);
        Assert.True(new NmConfiguration { BaseId = 0x18000000, NodeCount = 0x100, IsExtended = true }.IsValid);
        Assert.False(new NmConfiguration { NodeByteIndex = 70 }.IsValid);
    }

    [Fact]
    public void EmptyTrace_NoEvents() => Assert.Empty(Run(Detector, [], Config()));

    [Fact]
    public void TrafficOutsideTheIdRange_NoEvents()
    {
        var frames = new TraceBuilder().At(0).Periodic(0x300, [1, 0x01], 20, 10).Periodic(0x500, [1, 1], 20, 10).ToFrames();
        Assert.Empty(Run(Detector, frames, Config()));
    }

    [Fact]
    public void FirstFrameAndNodesJoin_InOrder()
    {
        var events = Run(Detector, Scenario().ToFrames(), Config());
        Assert.Equal(NmDetector.FirstFrameKind, events[0].KindId);
        var joined = events.Where(e => e.KindId == NmDetector.NodeJoinedKind).ToList();
        Assert.Equal(["node 0x01", "node 0x02", "node 0x03"], joined.Select(e => e.Source));
        Assert.Equal([0], events[0].FrameIndices);
        Assert.All(events, e => Assert.Equal(VehicleEventCategory.NetworkManagement, e.Category));
    }

    [Fact]
    public void RepeatMessageRequest_ReportedOncePerRisingEdge()
    {
        var b = new TraceBuilder().At(0);
        b.NmFrame(Base, 5, 0x00).Advance(100).NmFrame(Base, 5, 0x01).Advance(100).NmFrame(Base, 5, 0x01).Advance(100)
            .NmFrame(Base, 5, 0x00).Advance(100).NmFrame(Base, 5, 0x01);
        var events = Run(Detector, b.ToFrames(), Config());
        Assert.Equal(2, events.Count(e => e.KindId == NmDetector.RepeatMessageKind));
        Assert.Equal([1, 4], events.Where(e => e.KindId == NmDetector.RepeatMessageKind).Select(e => e.FrameIndices[0]));
    }

    [Fact]
    public void CoordinatorSleepReady_IsSleepPrepare()
    {
        var b = new TraceBuilder().At(0).NmFrame(Base, 2, 0x00).Advance(100).NmFrame(Base, 2, 0x08);
        var e = Assert.Single(Run(Detector, b.ToFrames(), Config()), x => x.KindId == NmDetector.SleepPrepareKind);
        Assert.Equal(VehicleEventConfidence.Observed, e.Confidence);
        Assert.Contains("coordinator-sleep-ready", e.Description);
    }

    [Fact]
    public void PartialNetworkBit_IsMentionedOnJoin()
    {
        var b = new TraceBuilder().At(0).NmFrame(Base, 2, 0x40);
        var e = Assert.Single(Run(Detector, b.ToFrames(), Config()), x => x.KindId == NmDetector.NodeJoinedKind);
        Assert.Contains("partial-network", e.Description);
    }

    [Fact]
    public void NodeLeaves_AfterTimeout_WhileOthersContinue_IsInferred()
    {
        var b = new TraceBuilder().At(0);
        for (var i = 0; i < 5; i++) b.NmFrame(Base, 1, 1).Advance(10).NmFrame(Base, 2, 1).Advance(90);
        for (var i = 0; i < 25; i++) b.NmFrame(Base, 1, 1).Advance(100);
        var events = Run(Detector, b.ToFrames(), Config());
        var left = Assert.Single(events, e => e.KindId == NmDetector.NodeLeftKind);
        Assert.Equal("node 0x02", left.Source);
        Assert.Equal(VehicleEventConfidence.Inferred, left.Confidence);
        Assert.Contains("inferred", left.Description);
        Assert.Equal(9, left.FrameIndices[0]);
    }

    [Fact]
    public void NodeTimeout_Boundary()
    {
        // Node 2 silent for exactly the timeout when node 1 sends: reported; 1 ms less: not reported.
        NmConfiguration cfg = new() { NodeTimeoutNanoseconds = 500_000_000, BusSleepSilenceNanoseconds = 5_000_000_000 };
        var at = new TraceBuilder().At(0).NmFrame(Base, 2, 1).Advance(500).NmFrame(Base, 1, 1);
        Assert.Contains(Run(Detector, at.ToFrames(), Config(cfg)), e => e.KindId == NmDetector.NodeLeftKind);
        var below = new TraceBuilder().At(0).NmFrame(Base, 2, 1).Advance(499).NmFrame(Base, 1, 1);
        Assert.DoesNotContain(Run(Detector, below.ToFrames(), Config(cfg)), e => e.KindId == NmDetector.NodeLeftKind);
    }

    [Fact]
    public void NodeRejoins_IsReportedAgain()
    {
        var b = new TraceBuilder().At(0);
        for (var i = 0; i < 3; i++) b.NmFrame(Base, 1, 1).Advance(10).NmFrame(Base, 2, 1).Advance(90);
        for (var i = 0; i < 20; i++) b.NmFrame(Base, 1, 1).Advance(100);
        b.NmFrame(Base, 2, 1);
        var events = Run(Detector, b.ToFrames(), Config());
        var joins = events.Where(e => e.KindId == NmDetector.NodeJoinedKind && e.Source == "node 0x02").ToList();
        Assert.Equal(2, joins.Count);
        Assert.Contains("again", joins[1].Description);
    }

    [Fact]
    public void BusSleep_WhenOnlyNmFramesPrecedeSilence_ThenWakeUp()
    {
        var b = new TraceBuilder().At(0);
        for (var i = 0; i < 5; i++) b.NmFrame(Base, 1, 1).Advance(100);
        b.Silence(5000);
        b.NmFrame(Base, 4, 0x10).Advance(100).NmFrame(Base, 1, 0x01);
        var events = Run(Detector, b.ToFrames(), Config());
        var sleep = Assert.Single(events, e => e.KindId == NmDetector.BusSleepKind);
        Assert.Equal(VehicleEventConfidence.Inferred, sleep.Confidence);
        Assert.Contains("inferred", sleep.Description);
        Assert.Equal([4, 5], sleep.FrameIndices);
        var wake = Assert.Single(events, e => e.KindId == NmDetector.WakeUpKind);
        Assert.Equal("node 0x04", wake.Source);
        Assert.Contains("active wake-up bit", wake.Description);
        Assert.Contains("candidate wake source", wake.Description);
        Assert.Equal(VehicleEventConfidence.Inferred, wake.Confidence);
        Assert.True(wake.TimestampNanoseconds > sleep.TimestampNanoseconds);
    }

    [Fact]
    public void WakeUp_WithoutActiveWakeBit_SaysFirstFrame()
    {
        var b = new TraceBuilder().At(0).NmFrame(Base, 1, 1).Silence(5000).NmFrame(Base, 3, 1);
        var wake = Assert.Single(Run(Detector, b.ToFrames(), Config()), e => e.KindId == NmDetector.WakeUpKind);
        Assert.Contains("first NM frame after the silence", wake.Description);
    }

    [Fact]
    public void SilenceBelowBusSleepThreshold_NoSleep()
    {
        var b = new TraceBuilder().At(0).NmFrame(Base, 1, 1).Advance(2900).NmFrame(Base, 1, 1);
        var events = Run(Detector, b.ToFrames(), Config());
        Assert.DoesNotContain(events, e => e.KindId is NmDetector.BusSleepKind or NmDetector.WakeUpKind);
    }

    [Fact]
    public void SilenceExactlyAtThreshold_IsSleep()
    {
        var b = new TraceBuilder().At(0).NmFrame(Base, 1, 1).Advance(3000).NmFrame(Base, 1, 1);
        Assert.Contains(Run(Detector, b.ToFrames(), Config()), e => e.KindId == NmDetector.BusSleepKind);
    }

    [Fact]
    public void NmSilentButOtherTrafficContinues_IsNmStoppedNotBusSleep()
    {
        var b = new TraceBuilder().At(0).NmFrame(Base, 1, 1).Advance(100);
        b.Periodic(0x100, [1, 2], 50, 100); // 5 s of ordinary traffic
        b.NmFrame(Base, 1, 1);
        var events = Run(Detector, b.ToFrames(), Config());
        var stopped = Assert.Single(events, e => e.KindId == NmDetector.StoppedKind);
        Assert.Equal(VehicleEventSeverity.Warning, stopped.Severity);
        Assert.DoesNotContain(events, e => e.KindId == NmDetector.BusSleepKind);
        Assert.Contains(events, e => e.KindId == NmDetector.ResumedKind);
        Assert.DoesNotContain(events, e => e.KindId == NmDetector.WakeUpKind);
    }

    [Fact]
    public void NmStoppedAtTraceEnd_WhenLaterTrafficExists()
    {
        var b = new TraceBuilder().At(0).NmFrame(Base, 1, 1).Advance(100);
        b.Periodic(0x100, [1], 50, 100);
        Assert.Contains(Run(Detector, b.ToFrames(), Config()), e => e.KindId == NmDetector.StoppedKind);
    }

    [Fact]
    public void ExtendedConfiguration_IgnoresStandardIdsAndViceVersa()
    {
        var b = new TraceBuilder().At(0).NmFrame(Base, 1, 1);
        var ext = new NmConfiguration { IsExtended = true, BaseId = 0x400 };
        Assert.Empty(Run(Detector, b.ToFrames(), Config(ext)));
    }

    [Fact]
    public void ChannelFilter_OnlyConfiguredChannelCounts()
    {
        var b = new TraceBuilder().OnChannel(1).At(0).NmFrame(Base, 1, 1);
        Assert.Empty(Run(Detector, b.ToFrames(), Config(new NmConfiguration { Channel = 0 })));
        Assert.NotEmpty(Run(Detector, b.ToFrames(), Config(new NmConfiguration { Channel = 1 })));
    }

    [Fact]
    public void NodeByteIndex_OverridesIdOffset()
    {
        var b = new TraceBuilder().At(0).Frame(Base + 7, [0x2A, 0x01, 0, 0, 0, 0, 0, 0]);
        var e = Assert.Single(Run(Detector, b.ToFrames(), Config(new NmConfiguration { NodeByteIndex = 0 })),
            x => x.KindId == NmDetector.NodeJoinedKind);
        Assert.Equal("node 0x2A", e.Source);
    }

    [Fact]
    public void TooShortPayload_IsIgnoredWithoutThrowing()
    {
        var b = new TraceBuilder().At(0).Frame(Base + 1, [0x01]);
        Assert.Empty(Run(Detector, b.ToFrames(), Config()));
    }

    [Fact]
    public void CustomControlMasks_Apply()
    {
        var cfg = new NmConfiguration { RepeatMessageRequestMask = 0x80 };
        var b = new TraceBuilder().At(0).NmFrame(Base, 1, 0x00).Advance(10).NmFrame(Base, 1, 0x80);
        Assert.Single(Run(Detector, b.ToFrames(), Config(cfg)), e => e.KindId == NmDetector.RepeatMessageKind);
        Assert.DoesNotContain(Run(Detector, b.ToFrames(), Config()), e => e.KindId == NmDetector.RepeatMessageKind);
    }

    [Fact]
    public void Osek_RingLimpHomeAndSleepBits()
    {
        var cfg = new NmConfiguration { Flavor = NmFlavor.Osek };
        var b = new TraceBuilder().At(0);
        b.NmFrame(Base, 1, 0x01).Advance(10)      // alive
            .NmFrame(Base, 1, 0x02).Advance(10)   // ring
            .NmFrame(Base, 2, 0x02).Advance(10)   // second ring: no new ring event
            .NmFrame(Base, 2, 0x04).Advance(10)   // limp-home
            .NmFrame(Base, 1, 0x12).Advance(10)   // ring + sleep indication
            .NmFrame(Base, 1, 0x22);              // ring + sleep ack
        var events = Run(Detector, b.ToFrames(), Config(cfg));
        Assert.Single(events, e => e.KindId == NmDetector.OsekRingKind);
        var limp = Assert.Single(events, e => e.KindId == NmDetector.OsekLimpHomeKind);
        Assert.Equal(VehicleEventSeverity.Warning, limp.Severity);
        Assert.Single(events, e => e.KindId == NmDetector.SleepPrepareKind);
        Assert.Single(events, e => e.KindId == NmDetector.OsekSleepAckKind);
        Assert.DoesNotContain(events, e => e.KindId == NmDetector.RepeatMessageKind);
    }

    [Fact]
    public void Decoder_ReportsAutosarFlags()
    {
        var frame = new CanFrame(0, Base + 3, new byte[] { 3, 0x59, 0, 0, 0, 0, 0, 0 }, 0);
        var o = NmFrameDecoder.TryDecode(frame, new NmConfiguration());
        Assert.NotNull(o);
        Assert.Equal(3, o!.Node);
        Assert.True(o.RepeatMessageRequest);
        Assert.True(o.CoordinatorSleepReady);
        Assert.True(o.ActiveWakeup);
        Assert.True(o.PartialNetwork);
    }

    [Fact]
    public void Decoder_RejectsErrorRemoteAndOutsideRange()
    {
        var cfg = new NmConfiguration();
        Assert.Null(NmFrameDecoder.TryDecode(new CanFrame(0, 0, ReadOnlySpan<byte>.Empty, 0, CanFrameFlags.Error), cfg));
        Assert.Null(NmFrameDecoder.TryDecode(new CanFrame(0, Base - 1, new byte[8], 0), cfg));
        Assert.Null(NmFrameDecoder.TryDecode(new CanFrame(0, Base + 0x100, new byte[8], 0), cfg));
        Assert.False(NmFrameDecoder.IsNmFrame(new CanFrame(0, Base, ReadOnlySpan<byte>.Empty, 0, CanFrameFlags.Remote), cfg));
    }

    [Fact]
    public void RealisticDriveCycle_WakeRunSleepWake()
    {
        var b = new TraceBuilder().At(0);
        // Wake by node 4, others join, run, sleep preparation, bus silence, second wake by node 2.
        b.NmFrame(Base, 4, 0x11).Advance(20).NmFrame(Base, 1, 0x01).Advance(20).NmFrame(Base, 2, 0x01).Advance(60);
        for (var i = 0; i < 20; i++)
            b.NmFrame(Base, 4, 0x00).Advance(10).NmFrame(Base, 1, 0x00).Advance(10).NmFrame(Base, 2, 0x00).Advance(80);
        b.NmFrame(Base, 4, 0x08).Advance(100).NmFrame(Base, 4, 0x08);
        b.Silence(6000).NmFrame(Base, 2, 0x10).Advance(100).NmFrame(Base, 2, 0x00);
        var events = Run(Detector, b.ToFrames(), Config());
        var kinds = events.Select(e => e.KindId).ToList();
        Assert.Equal(1, kinds.Count(k => k == NmDetector.FirstFrameKind));
        Assert.Equal(1, kinds.Count(k => k == NmDetector.SleepPrepareKind));
        Assert.Equal(1, kinds.Count(k => k == NmDetector.BusSleepKind));
        Assert.Equal(1, kinds.Count(k => k == NmDetector.WakeUpKind));
        Assert.Equal("node 0x02", events.Single(e => e.KindId == NmDetector.WakeUpKind).Source);
        Assert.Equal(VehicleEventConfidence.Inferred, events.Single(e => e.KindId == NmDetector.BusSleepKind).Confidence);
    }

    [Fact]
    public void Deterministic() => AssertDeterministic(Detector, Scenario().ToFrames(), Config());

    [Fact]
    public void Cancellable() => AssertCancellable(Detector, Scenario().ToFrames(), Config());

    [Fact]
    public void Pipeline_StampsSlot()
    {
        var frames = Scenario().ToFrames();
        var result = VehicleEventPipeline.Default.Run(Context(frames, Config()));
        Assert.Contains(result, e => e.DetectorId == VehicleEventSlots.NetworkManagement);
    }
}
