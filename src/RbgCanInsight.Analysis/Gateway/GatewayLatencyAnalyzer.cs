using System.Globalization;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis.Gateway;

/// <summary>One gateway route: frames of the source stream are expected to reappear on the destination stream.
/// <see cref="ComparedBytes"/> limits the payload comparison to the listed byte positions (a gateway that rewrites
/// some signals); null compares the whole payload, including its length.</summary>
public sealed record GatewayRoute(
    int SourceChannel, uint SourceId, bool SourceExtended,
    int DestinationChannel, uint DestinationId, bool DestinationExtended,
    string Name = "", bool Inferred = false, IReadOnlyList<int>? ComparedBytes = null)
{
    public string Label => string.IsNullOrWhiteSpace(Name)
        ? string.Create(CultureInfo.InvariantCulture,
            $"CAN {SourceChannel + 1} 0x{SourceId:X} -> CAN {DestinationChannel + 1} 0x{DestinationId:X}")
        : Name;

    public bool IsValid => SourceChannel >= 0 && DestinationChannel >= 0 &&
                           !(SourceChannel == DestinationChannel && SourceId == DestinationId && SourceExtended == DestinationExtended) &&
                           (ComparedBytes is null || ComparedBytes.All(b => b is >= 0 and < 64));
}

public sealed record GatewayAnalysisOptions
{
    /// <summary>A destination frame belongs to a source frame only when it follows within this window (ns).</summary>
    public long MatchWindowNanoseconds { get; init; } = 20_000_000L;
}

public enum GatewayFindingKind { Lost, PayloadMismatch, Duplicate }

/// <summary>A source frame without a destination (Lost), a destination with a different payload (PayloadMismatch) or
/// an extra identical destination frame (Duplicate).</summary>
public sealed record GatewayFinding(GatewayFindingKind Kind, int SourceFrameIndex, int DestinationFrameIndex, long TimestampNanoseconds);

/// <summary>A matched source/destination pair.</summary>
public sealed record GatewayMatch(int SourceFrameIndex, int DestinationFrameIndex, long LatencyNanoseconds);

public sealed record GatewayRouteResult(
    GatewayRoute Route, int SourceFrames, int DestinationFrames, IReadOnlyList<GatewayMatch> Matches,
    IReadOnlyList<GatewayFinding> Findings)
{
    public int Lost => Findings.Count(f => f.Kind == GatewayFindingKind.Lost);
    public int PayloadMismatches => Findings.Count(f => f.Kind == GatewayFindingKind.PayloadMismatch);
    public int Duplicates => Findings.Count(f => f.Kind == GatewayFindingKind.Duplicate);
    public double MinLatencyMs => Matches.Count == 0 ? 0 : Matches.Min(m => m.LatencyNanoseconds) / 1e6;
    public double MaxLatencyMs => Matches.Count == 0 ? 0 : Matches.Max(m => m.LatencyNanoseconds) / 1e6;
    public double AverageLatencyMs => Matches.Count == 0 ? 0 : Matches.Average(m => (double)m.LatencyNanoseconds) / 1e6;

    /// <summary>95th percentile (nearest rank) of the latency.</summary>
    public double P95LatencyMs
    {
        get
        {
            if (Matches.Count == 0) return 0;
            var sorted = Matches.Select(m => m.LatencyNanoseconds).Order().ToArray();
            return sorted[(int)Math.Ceiling(0.95 * sorted.Length) - 1] / 1e6;
        }
    }

    /// <summary>Population standard deviation of the latency.</summary>
    public double JitterMs
    {
        get
        {
            if (Matches.Count < 2) return 0;
            var mean = AverageLatencyMs;
            return Math.Sqrt(Matches.Sum(m => Math.Pow(m.LatencyNanoseconds / 1e6 - mean, 2)) / Matches.Count);
        }
    }
}

/// <summary>A route proposed from identical payload sequences on two channels. Always inferred.</summary>
public sealed record GatewayRouteSuggestion(GatewayRoute Route, int MatchedFrames, bool Ambiguous);

/// <summary>
/// Gateway routing latency and loss between two buses. Source and destination frames are paired in order (FIFO):
/// each source frame takes the first destination frame inside the match window whose payload is identical; a window
/// frame with a different payload is a payload mismatch, no frame is a lost frame, and further identical frames are
/// duplicates. Deterministic and cancellation-aware.
/// </summary>
public static class GatewayLatencyAnalyzer
{
    public static IReadOnlyList<GatewayRouteResult> Analyze(IReadOnlyList<CanFrame> frames, IReadOnlyList<GatewayRoute> routes,
        GatewayAnalysisOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(routes);
        options ??= new GatewayAnalysisOptions();
        var valid = routes.Where(r => r.IsValid).ToArray();
        if (valid.Length == 0 || frames.Count == 0) return [];

        var wanted = new HashSet<(int, uint, bool)>();
        foreach (var r in valid)
        {
            wanted.Add((r.SourceChannel, r.SourceId, r.SourceExtended));
            wanted.Add((r.DestinationChannel, r.DestinationId, r.DestinationExtended));
        }
        var byKey = new Dictionary<(int, uint, bool), List<int>>();
        for (var i = 0; i < frames.Count; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            var f = frames[i];
            if (f.IsError || f.Flags.HasFlag(CanFrameFlags.Remote)) continue;
            var key = (f.Channel, f.Identifier, f.IsExtended);
            if (!wanted.Contains(key)) continue;
            if (!byKey.TryGetValue(key, out var list)) byKey[key] = list = [];
            list.Add(i);
        }

        var results = new List<GatewayRouteResult>();
        foreach (var route in valid)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var src = byKey.GetValueOrDefault((route.SourceChannel, route.SourceId, route.SourceExtended)) ?? [];
            var dst = byKey.GetValueOrDefault((route.DestinationChannel, route.DestinationId, route.DestinationExtended)) ?? [];
            results.Add(Match(frames, route, src, dst, options.MatchWindowNanoseconds, cancellationToken));
        }
        return results;
    }

    private static bool SamePayload(in CanFrame a, in CanFrame b, IReadOnlyList<int>? bytes)
    {
        if (bytes is null) return a.DataLength == b.DataLength && a.GetPayload().AsSpan().SequenceEqual(b.GetPayload());
        foreach (var i in bytes)
        {
            if (i >= a.DataLength || i >= b.DataLength) return false;
            if (a.GetByte(i) != b.GetByte(i)) return false;
        }
        return true;
    }

    private static GatewayRouteResult Match(IReadOnlyList<CanFrame> frames, GatewayRoute route, List<int> src, List<int> dst,
        long window, CancellationToken cancellationToken)
    {
        var matches = new List<GatewayMatch>();
        var findings = new List<GatewayFinding>();
        var j = 0;
        var consumed = new bool[dst.Count]; // a gateway may reorder, so a later destination frame can be taken first
        for (var s = 0; s < src.Count; s++)
        {
            if ((s & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var sf = frames[src[s]];
            var t = sf.TimestampNanoseconds;
            // Destination frames that precede this source frame cannot belong to it.
            while (j < dst.Count && (consumed[j] || frames[dst[j]].TimestampNanoseconds < t)) j++;
            var nextSourceTime = s + 1 < src.Count ? frames[src[s + 1]].TimestampNanoseconds : long.MaxValue;

            var hit = -1;
            var firstInWindow = -1;
            for (var q = j; q < dst.Count && frames[dst[q]].TimestampNanoseconds - t <= window; q++)
            {
                if (consumed[q]) continue;
                if (firstInWindow < 0) firstInWindow = q;
                if (SamePayload(sf, frames[dst[q]], route.ComparedBytes)) { hit = q; break; }
            }

            if (hit >= 0)
            {
                matches.Add(new GatewayMatch(src[s], dst[hit], frames[dst[hit]].TimestampNanoseconds - t));
                consumed[hit] = true;
                // Further identical frames before the next source frame are duplicates.
                for (var q = hit + 1; q < dst.Count && frames[dst[q]].TimestampNanoseconds - t <= window &&
                                      frames[dst[q]].TimestampNanoseconds < nextSourceTime; q++)
                {
                    if (consumed[q] || !SamePayload(sf, frames[dst[q]], route.ComparedBytes)) continue;
                    consumed[q] = true;
                    findings.Add(new GatewayFinding(GatewayFindingKind.Duplicate, src[s], dst[q], frames[dst[q]].TimestampNanoseconds));
                }
            }
            else if (firstInWindow >= 0 && !BelongsToNextSource(frames, route, src, s, dst[firstInWindow]))
            {
                findings.Add(new GatewayFinding(GatewayFindingKind.PayloadMismatch, src[s], dst[firstInWindow],
                    frames[dst[firstInWindow]].TimestampNanoseconds));
                consumed[firstInWindow] = true;
            }
            else
            {
                findings.Add(new GatewayFinding(GatewayFindingKind.Lost, src[s], -1, t));
            }
        }
        return new GatewayRouteResult(route, src.Count, dst.Count, matches, findings);
    }

    private static bool BelongsToNextSource(IReadOnlyList<CanFrame> frames, GatewayRoute route, List<int> src, int s, int dstIndex) =>
        s + 1 < src.Count && SamePayload(frames[src[s + 1]], frames[dstIndex], route.ComparedBytes);

    /// <summary>Candidate routes: a stream on one channel whose payload sequence reappears identically on another
    /// channel. Every suggestion is inferred; <c>Ambiguous</c> is set when several destinations fit one source (for
    /// example constant payloads).</summary>
    public static IReadOnlyList<GatewayRouteSuggestion> SuggestRoutes(IReadOnlyList<CanFrame> frames, int minimumFrames = 8,
        int signatureFrames = 32, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (minimumFrames < 2) minimumFrames = 2;
        var sequences = new Dictionary<(int Channel, uint Id, bool Ext), List<byte[]>>();
        var counts = new Dictionary<(int, uint, bool), int>();
        for (var i = 0; i < frames.Count; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            var f = frames[i];
            if (f.IsError || f.Flags.HasFlag(CanFrameFlags.Remote)) continue;
            var key = (f.Channel, f.Identifier, f.IsExtended);
            counts[key] = counts.GetValueOrDefault(key) + 1;
            if (!sequences.TryGetValue(key, out var list)) sequences[key] = list = [];
            if (list.Count < signatureFrames) list.Add(f.GetPayload());
        }

        string Signature(List<byte[]> list) => string.Join("|", list.Select(Convert.ToHexString));
        var eligible = sequences.Where(p => p.Value.Count >= minimumFrames && counts[p.Key] >= minimumFrames)
            .OrderBy(p => p.Key.Channel).ThenBy(p => p.Key.Id).ThenBy(p => p.Key.Ext).ToArray();
        var bySignature = eligible.ToLookup(p => Signature(p.Value));
        var suggestions = new List<GatewayRouteSuggestion>();
        foreach (var group in bySignature)
        {
            var members = group.ToArray();
            if (members.Length < 2) continue;
            foreach (var a in members)
            {
                var others = members.Where(b => b.Key.Channel != a.Key.Channel).ToArray();
                // A message that exists on two channels is routed both ways; keep one direction (lower key first).
                foreach (var b in others.Where(b => (b.Key.Channel, b.Key.Id, b.Key.Ext).CompareTo((a.Key.Channel, a.Key.Id, a.Key.Ext)) > 0))
                {
                    var ambiguous = members.Count(m => m.Key.Channel == b.Key.Channel) > 1 ||
                                    members.Count(m => m.Key.Channel == a.Key.Channel) > 1;
                    suggestions.Add(new GatewayRouteSuggestion(
                        new GatewayRoute(a.Key.Channel, a.Key.Id, a.Key.Ext, b.Key.Channel, b.Key.Id, b.Key.Ext, Inferred: true),
                        a.Value.Count, ambiguous));
                }
            }
        }
        return suggestions.OrderBy(s => s.Route.SourceChannel).ThenBy(s => s.Route.SourceId)
            .ThenBy(s => s.Route.DestinationChannel).ThenBy(s => s.Route.DestinationId).ToArray();
    }
}
