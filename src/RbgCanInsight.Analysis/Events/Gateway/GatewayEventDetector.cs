using System.Globalization;
using RbgCanInsight.Analysis.Gateway;

namespace RbgCanInsight.Analysis.Events;

/// <summary>Gateway event configuration: the routes to watch and the limits. Without routes the detector is silent.</summary>
public sealed record GatewayEventSettings
{
    public bool Enabled { get; init; } = true;
    public IReadOnlyList<GatewayRoute> Routes { get; init; } = [];
    /// <summary>Latency above this is an event (milliseconds).</summary>
    public double MaxLatencyMilliseconds { get; init; } = 10;
    public double MatchWindowMilliseconds { get; init; } = 20;
    public int MaxEventsPerRoute { get; init; } = 100;

    public bool IsValid => double.IsFinite(MaxLatencyMilliseconds) && MaxLatencyMilliseconds > 0 &&
                           double.IsFinite(MatchWindowMilliseconds) && MatchWindowMilliseconds > 0 &&
                           MatchWindowMilliseconds >= MaxLatencyMilliseconds && MaxEventsPerRoute >= 1;
}

/// <summary>
/// T3: gateway routing events for the configured routes: latency above the limit, lost frames (consecutive losses
/// are one event), payload modified by the gateway and duplicated frames. Events of an inferred route say so.
/// </summary>
[VehicleEventDetector(VehicleEventSlots.Gateway)]
public sealed class GatewayEventDetector : IVehicleEventDetector
{
    public const string LatencyKind = "gateway.latency";
    public const string LostKind = "gateway.lost";
    public const string MismatchKind = "gateway.payload-mismatch";
    public const string DuplicateKind = "gateway.duplicate";

    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var settings = context.Services.Get<GatewayEventSettings>();
        if (settings is not { Enabled: true, IsValid: true } || settings.Routes.Count == 0 || context.Frames.Count == 0) return [];
        var frames = context.Frames;
        var results = GatewayLatencyAnalyzer.Analyze(frames, settings.Routes,
            new GatewayAnalysisOptions { MatchWindowNanoseconds = (long)(settings.MatchWindowMilliseconds * 1e6) }, cancellationToken);

        var events = new List<VehicleEvent>();
        foreach (var result in results)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var route = result.Route;
            var label = route.Label + (route.Inferred ? " (route inferred from identical payloads)" : "");
            var confidence = route.Inferred ? VehicleEventConfidence.Inferred : VehicleEventConfidence.Observed;
            var source = string.Create(CultureInfo.InvariantCulture, $"CAN {route.SourceChannel + 1} -> CAN {route.DestinationChannel + 1}");
            var emitted = 0;
            void Add(VehicleEvent e) { if (emitted++ < settings.MaxEventsPerRoute) events.Add(e); }
            var limit = (long)(settings.MaxLatencyMilliseconds * 1e6);

            foreach (var m in result.Matches.Where(m => m.LatencyNanoseconds > limit))
                Add(new VehicleEvent(frames[m.DestinationFrameIndex].TimestampNanoseconds, LatencyKind,
                    VehicleEventCategory.BusState, VehicleEventSeverity.Warning,
                    string.Create(CultureInfo.InvariantCulture,
                        $"Gateway latency {m.LatencyNanoseconds / 1e6:0.###} ms exceeds {settings.MaxLatencyMilliseconds:0.###} ms on {label}"),
                    [m.DestinationFrameIndex, m.SourceFrameIndex], source, confidence));

            // Consecutive lost frames (no match in between) are one event.
            var matchedSources = result.Matches.Select(m => m.SourceFrameIndex).ToHashSet();
            var lost = result.Findings.Where(f => f.Kind == GatewayFindingKind.Lost).ToList();
            for (var i = 0; i < lost.Count;)
            {
                var j = i;
                while (j + 1 < lost.Count && !SourceBetween(frames, matchedSources, lost[j].SourceFrameIndex, lost[j + 1].SourceFrameIndex, route)) j++;
                var count = j - i + 1;
                Add(new VehicleEvent(lost[i].TimestampNanoseconds, LostKind, VehicleEventCategory.BusState, VehicleEventSeverity.Error,
                    $"Gateway lost {(count == 1 ? "a frame" : count + " consecutive frames")} on {label}: no matching frame on the destination within {settings.MatchWindowMilliseconds:0.###} ms",
                    lost[i].SourceFrameIndex == lost[j].SourceFrameIndex
                        ? [lost[i].SourceFrameIndex] : [lost[i].SourceFrameIndex, lost[j].SourceFrameIndex], source, confidence));
                i = j + 1;
            }

            foreach (var f in result.Findings.Where(f => f.Kind == GatewayFindingKind.PayloadMismatch))
                Add(new VehicleEvent(f.TimestampNanoseconds, MismatchKind, VehicleEventCategory.BusState, VehicleEventSeverity.Warning,
                    $"Gateway changed the payload (or its length) on {label}", [f.DestinationFrameIndex, f.SourceFrameIndex], source, confidence));
            foreach (var f in result.Findings.Where(f => f.Kind == GatewayFindingKind.Duplicate))
                Add(new VehicleEvent(f.TimestampNanoseconds, DuplicateKind, VehicleEventCategory.BusState, VehicleEventSeverity.Info,
                    $"Gateway forwarded a frame twice on {label}", [f.DestinationFrameIndex, f.SourceFrameIndex], source, confidence));
        }
        return events;
    }

    // True when a source frame of the route that was matched lies between the two lost frames.
    private static bool SourceBetween(IReadOnlyList<RbgCanInsight.Domain.CanFrame> frames, HashSet<int> matchedSources, int a, int b, GatewayRoute route)
    {
        foreach (var index in matchedSources) if (index > a && index < b) return true;
        return false;
    }
}
