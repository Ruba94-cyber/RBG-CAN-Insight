using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Gateway;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B1.B1TestSupport;

namespace RbgCanInsight.Tests.R2.C1;

public sealed class GatewayTests
{
    private static readonly GatewayRoute Route = new(0, 0x100, false, 1, 0x100, false);

    /// <summary>Source frames on channel 0 and forwarded copies on channel 1 after <paramref name="latencyMs"/>;
    /// <paramref name="mutate"/> returns null to drop a copy or a changed payload.</summary>
    private static List<CanFrame> Trace(int count, Func<int, double> latencyMs, Func<int, byte[], byte[]?>? mutate = null,
        uint dstId = 0x100, double periodMs = 10)
    {
        var frames = new List<CanFrame>();
        for (var i = 0; i < count; i++)
        {
            var t = (long)(i * periodMs * 1e6);
            var payload = new byte[] { (byte)i, (byte)(i >> 8), 3, 4, 5, 6, 7, 8 };
            frames.Add(new CanFrame(0, 0x100, payload, t));
            var forwarded = mutate is null ? payload : mutate(i, payload);
            if (forwarded is not null)
                frames.Add(new CanFrame(1, dstId, forwarded, t + (long)(latencyMs(i) * 1e6)));
        }
        return frames.OrderBy(f => f.TimestampNanoseconds).Select((f, i) => new CanFrame(f.Channel, f.Identifier, f.GetPayload(),
            f.TimestampNanoseconds, f.Flags, i + 1)).ToList();
    }

    private static GatewayRouteResult One(List<CanFrame> frames, GatewayRoute? route = null) =>
        Assert.Single(GatewayLatencyAnalyzer.Analyze(frames, [route ?? Route]));

    [Fact]
    public void ConstantLatency_Statistics()
    {
        var r = One(Trace(50, _ => 1.2));
        Assert.Equal(50, r.Matches.Count);
        Assert.Equal(1.2, r.MinLatencyMs, 6);
        Assert.Equal(1.2, r.MaxLatencyMs, 6);
        Assert.Equal(1.2, r.AverageLatencyMs, 6);
        Assert.Equal(1.2, r.P95LatencyMs, 6);
        Assert.Equal(0, r.JitterMs, 6);
        Assert.Empty(r.Findings);
    }

    [Fact]
    public void Jitter_IsMeasured()
    {
        var r = One(Trace(100, i => i % 2 == 0 ? 1.0 : 3.0));
        Assert.Equal(1.0, r.MinLatencyMs, 6);
        Assert.Equal(3.0, r.MaxLatencyMs, 6);
        Assert.Equal(2.0, r.AverageLatencyMs, 6);
        Assert.Equal(1.0, r.JitterMs, 6);
        Assert.Equal(3.0, r.P95LatencyMs, 6);
    }

    [Fact]
    public void DroppedFrame_IsLost_AndRestStillMatches()
    {
        var r = One(Trace(20, _ => 1, (i, p) => i == 7 ? null : p));
        Assert.Equal(1, r.Lost);
        Assert.Equal(19, r.Matches.Count);
        Assert.Equal(0, r.PayloadMismatches);
    }

    [Fact]
    public void ModifiedPayload_IsMismatch_NotLoss()
    {
        var r = One(Trace(20, _ => 1, (i, p) => i == 4 ? [.. p.Take(7), (byte)0xEE] : p));
        Assert.Equal(1, r.PayloadMismatches);
        Assert.Equal(0, r.Lost);
        Assert.Equal(19, r.Matches.Count);
    }

    [Fact]
    public void IdRemap_RouteMatchesDifferentDestinationId()
    {
        var frames = Trace(10, _ => 2, dstId: 0x555);
        Assert.Empty(One(frames, Route).Matches);
        var remapped = Route with { DestinationId = 0x555 };
        Assert.Equal(10, One(frames, remapped).Matches.Count);
    }

    [Fact]
    public void DuplicatedForward_IsCounted()
    {
        var frames = Trace(10, _ => 1);
        var extra = frames.Where(f => f.Channel == 1 && f.GetByte(0) == 3).Select(f =>
            new CanFrame(1, f.Identifier, f.GetPayload(), f.TimestampNanoseconds + 500_000)).ToList();
        var all = frames.Concat(extra).OrderBy(f => f.TimestampNanoseconds).ToList();
        var r = One(all);
        Assert.Equal(1, r.Duplicates);
        Assert.Equal(10, r.Matches.Count);
    }

    [Fact]
    public void FdLengthDifference_IsAMismatch_UnlessOnlyComparedBytesAreChecked()
    {
        var frames = new List<CanFrame>
        {
            new(0, 0x100, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, 0, CanFrameFlags.FlexibleDataRate),
            new(1, 0x100, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 0, 0, 0, 0 }, 1_000_000, CanFrameFlags.FlexibleDataRate),
        };
        Assert.Equal(1, One(frames).PayloadMismatches);
        var partial = Route with { ComparedBytes = [0, 1, 2, 3] };
        Assert.Single(One(frames, partial).Matches);
    }

    [Fact]
    public void SixtyFourByteFrames_Match()
    {
        var payload = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
        var frames = new List<CanFrame>
        {
            new(0, 0x100, payload, 0, CanFrameFlags.FlexibleDataRate),
            new(1, 0x100, payload, 2_000_000, CanFrameFlags.FlexibleDataRate),
        };
        Assert.Equal(2.0, Assert.Single(One(frames).Matches).LatencyNanoseconds / 1e6, 6);
    }

    [Fact]
    public void Suggestion_FindsIdenticalSequences_AsInferred()
    {
        var frames = Trace(20, _ => 1, dstId: 0x300);
        var s = Assert.Single(GatewayLatencyAnalyzer.SuggestRoutes(frames));
        Assert.True(s.Route.Inferred);
        Assert.False(s.Ambiguous);
        Assert.Equal(0x300u, s.Route.DestinationId);
    }

    [Fact]
    public void Suggestion_ConstantPayloadsAreAmbiguous_AndShortStreamsIgnored()
    {
        var frames = new List<CanFrame>();
        for (var i = 0; i < 12; i++)
        {
            frames.Add(new CanFrame(0, 0x10, new byte[] { 1 }, i * 10_000_000L));
            frames.Add(new CanFrame(1, 0x20, new byte[] { 1 }, i * 10_000_000L + 1000));
            frames.Add(new CanFrame(1, 0x21, new byte[] { 1 }, i * 10_000_000L + 2000));
        }
        Assert.All(GatewayLatencyAnalyzer.SuggestRoutes(frames), s => Assert.True(s.Ambiguous));
        Assert.Empty(GatewayLatencyAnalyzer.SuggestRoutes(Trace(4, _ => 1, dstId: 0x300)));
    }

    [Fact]
    public void InvalidRoutesAndEmptyTraces_AreHarmless()
    {
        Assert.Empty(GatewayLatencyAnalyzer.Analyze([], [Route]));
        Assert.Empty(GatewayLatencyAnalyzer.Analyze(Trace(3, _ => 1), [Route with { DestinationChannel = 0, DestinationId = 0x100 }]));
        var r = One(Trace(3, _ => 1), new GatewayRoute(5, 1, false, 6, 1, false));
        Assert.Equal(0, r.SourceFrames);
    }

    // ------------------------------------------------------------------ detector

    private static VehicleEventServices Services(GatewayEventSettings s) => VehicleEventServices.Empty.With(s);
    private static readonly GatewayEventDetector Detector = new();

    [Fact]
    public void Detector_Registered_AndSilentWithoutRoutes()
    {
        AssertRegistered<GatewayEventDetector>(VehicleEventSlots.Gateway);
        Assert.Empty(Run(Detector, Trace(10, _ => 100)));
        Assert.Empty(Run(Detector, Trace(10, _ => 1), Services(new GatewayEventSettings { Routes = [Route] })));
    }

    [Fact]
    public void Detector_ReportsLatencyLossMismatchAndDuplicate()
    {
        var frames = Trace(30, i => i == 5 ? 15 : 1, (i, p) => i == 9 ? null : i == 11 ? null : i == 20 ? [.. p.Take(7), (byte)0xEE] : p);
        var events = Run(Detector, frames, Services(new GatewayEventSettings { Routes = [Route], MaxLatencyMilliseconds = 8, MatchWindowMilliseconds = 30 }));
        var kinds = events.Select(e => e.KindId).ToList();
        Assert.Equal(1, kinds.Count(k => k == GatewayEventDetector.LatencyKind));
        Assert.Equal(2, kinds.Count(k => k == GatewayEventDetector.LostKind));
        Assert.Equal(1, kinds.Count(k => k == GatewayEventDetector.MismatchKind));
        Assert.All(events, e => Assert.Equal(VehicleEventConfidence.Observed, e.Confidence));
    }

    [Fact]
    public void Detector_ConsecutiveLosses_AreOneEvent()
    {
        var frames = Trace(30, _ => 1, (i, p) => i is >= 5 and <= 8 ? null : p);
        var e = Assert.Single(Run(Detector, frames, Services(new GatewayEventSettings { Routes = [Route] })));
        Assert.Equal(GatewayEventDetector.LostKind, e.KindId);
        Assert.Contains("4 consecutive", e.Description);
    }

    [Fact]
    public void Detector_InferredRoute_SaysSo()
    {
        var frames = Trace(10, _ => 1, (i, p) => i == 3 ? null : p);
        var e = Assert.Single(Run(Detector, frames, Services(new GatewayEventSettings { Routes = [Route with { Inferred = true }] })));
        Assert.Equal(VehicleEventConfidence.Inferred, e.Confidence);
        Assert.Contains("inferred", e.Description);
    }

    [Fact]
    public void Detector_Budget_Cancellation_Determinism_Pipeline()
    {
        var frames = Trace(60, i => 20, null);
        var s = Services(new GatewayEventSettings { Routes = [Route], MaxLatencyMilliseconds = 5, MatchWindowMilliseconds = 30, MaxEventsPerRoute = 3 });
        Assert.Equal(3, Run(Detector, frames, s).Count);
        var big = Trace(9000, _ => 1);
        var s2 = Services(new GatewayEventSettings { Routes = [Route] });
        AssertCancellable(Detector, big, s2);
        AssertDeterministic(Detector, frames, s);
        var piped = VehicleEventPipeline.Default.Run(Context(frames, s), CancellationToken.None);
        Assert.Contains(piped, e => e.DetectorId == VehicleEventSlots.Gateway);
    }

    [Fact]
    public void Persistence_RoundTrips_AndOldProjectsGetDefaults()
    {
        var settings = new VehicleEventSettings
        {
            Gateway = new GatewayEventSettings { Routes = [Route with { Name = "A to B", ComparedBytes = [0, 1] }], MaxLatencyMilliseconds = 4 }
        };
        var json = System.Text.Json.JsonSerializer.Serialize(ProjectVehicleEventSettings.FromSettings(settings));
        var back = ProjectVehicleEventSettings.ToSettings(System.Text.Json.JsonSerializer.Deserialize<ProjectVehicleEventSettings>(json)).Gateway;
        Assert.Equal(4, back.MaxLatencyMilliseconds);
        var route = Assert.Single(back.Routes);
        Assert.Equal("A to B", route.Name);
        Assert.Equal([0, 1], route.ComparedBytes);
        Assert.Empty(ProjectVehicleEventSettings.ToSettings(new ProjectVehicleEventSettings()).Gateway.Routes);
        var bad = new ProjectVehicleEventSettings { Gateway = new ProjectGatewaySettings { MaxLatencyMilliseconds = -1 } };
        Assert.Equal(10, ProjectVehicleEventSettings.ToSettings(bad).Gateway.MaxLatencyMilliseconds);
    }
}
