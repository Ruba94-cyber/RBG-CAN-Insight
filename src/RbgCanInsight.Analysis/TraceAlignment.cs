using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis;

/// <summary>
/// Result of aligning a candidate trace to a baseline trace. A candidate timestamp t maps to the baseline time axis as
/// <c>t + OffsetNanoseconds + (t - ReferenceNanoseconds) * DriftPpm / 1e6</c>.
/// </summary>
public sealed record TraceAlignmentResult(
    long OffsetNanoseconds,
    double DriftPpm,
    long ReferenceNanoseconds,
    double Confidence,
    bool LowConfidence,
    int AnchorCount,
    double ResidualNanoseconds,
    string Method,
    string Note)
{
    public long ToBaseline(long candidateNanoseconds) =>
        candidateNanoseconds + OffsetNanoseconds
        + (long)Math.Round((candidateNanoseconds - ReferenceNanoseconds) * DriftPpm / 1e6);

    /// <summary>Scales a candidate duration into baseline time (removes the clock drift).</summary>
    public double ScaleDuration(double candidateDuration) => candidateDuration * (1 + DriftPpm / 1e6);
}

/// <summary>An anchor: the same real-world event seen in both traces.</summary>
public readonly record struct AlignmentAnchor(long BaselineNanoseconds, long CandidateNanoseconds);

/// <summary>
/// R2-21: pure, deterministic time alignment of two traces recorded on different clocks. Offsets come from anchor
/// pairs (a shared frame, marker, or the first occurrence of a request) or from cross-correlating a shared periodic or
/// presence timeline within a bounded lag window. Several anchors also give the residual clock drift (linear fit).
/// Returns null when nothing can be aligned; never invents an offset.
/// </summary>
public static class TraceAlignment
{
    public const double LowConfidenceThreshold = 0.6;

    /// <summary>Offset (and, with 2+ anchors spread over time, drift) from anchor pairs via a least-squares line.</summary>
    public static TraceAlignmentResult? FromAnchors(IReadOnlyList<AlignmentAnchor> anchors)
    {
        ArgumentNullException.ThrowIfNull(anchors);
        if (anchors.Count == 0) return null;
        var sorted = anchors.OrderBy(a => a.CandidateNanoseconds).ToArray();
        var reference = sorted[0].CandidateNanoseconds;
        if (sorted.Length == 1)
            return new(sorted[0].BaselineNanoseconds - sorted[0].CandidateNanoseconds, 0, reference, 0.5, true, 1, 0,
                "anchor", "Single anchor: offset only, drift unknown.");

        var n = sorted.Length;
        var xs = sorted.Select(a => (double)(a.CandidateNanoseconds - reference)).ToArray();
        var ys = sorted.Select(a => (double)(a.BaselineNanoseconds - a.CandidateNanoseconds)).ToArray(); // offset at x
        var mx = xs.Average();
        var my = ys.Average();
        var sxx = xs.Sum(x => (x - mx) * (x - mx));
        var slope = sxx > 0 ? xs.Zip(ys, (x, y) => (x - mx) * (y - my)).Sum() / sxx : 0;
        var intercept = my - slope * mx;
        var residual = Math.Sqrt(xs.Zip(ys, (x, y) => Math.Pow(y - (intercept + slope * x), 2)).Average());
        var spread = ys.Max() - ys.Min();
        var span = xs.Max() - xs.Min();
        // Confidence: how well the line explains the anchors, relative to 1 ms; few anchors cap it.
        var fit = 1.0 / (1.0 + residual / 1_000_000.0);
        var confidence = Math.Min(fit, n >= 3 ? 1.0 : 0.8);
        var low = confidence < LowConfidenceThreshold;
        var note = span <= 0 ? "Anchors share one candidate time; drift not estimated." : $"Linear fit over {n} anchors (spread {spread / 1e6:F3} ms).";
        if (span <= 0) { slope = 0; intercept = my; }
        return new((long)Math.Round(intercept), slope * 1e6, reference, confidence, low, n, residual, "anchors", note);
    }

    /// <summary>Anchors from the first occurrence of the same arbitrary frame id in both traces.</summary>
    public static AlignmentAnchor? FirstFrameAnchor(IReadOnlyList<CanFrame> baseline, IReadOnlyList<CanFrame> candidate, uint id)
    {
        var a = FirstTime(baseline, id);
        var b = FirstTime(candidate, id);
        return a is { } x && b is { } y ? new(x, y) : null;
    }

    /// <summary>The n-th occurrence pairs of a request (payload prefix, e.g. <c>22 F1 90</c>) in both traces.</summary>
    public static IReadOnlyList<AlignmentAnchor> RequestAnchors(
        IReadOnlyList<DiagnosticTransaction> baseline, IReadOnlyList<DiagnosticTransaction> candidate, byte[] requestPrefix, int max = 16)
    {
        ArgumentNullException.ThrowIfNull(requestPrefix);
        var a = StartTimes(baseline, requestPrefix);
        var b = StartTimes(candidate, requestPrefix);
        var count = Math.Min(Math.Min(a.Length, b.Length), Math.Max(1, max));
        var list = new List<AlignmentAnchor>(count);
        for (var i = 0; i < count; i++) list.Add(new(a[i], b[i]));
        return list;
    }

    /// <summary>
    /// Cross-correlates two event-time lists (e.g. the timestamps of a periodic ID or any presence timeline) by
    /// histogramming pairwise time differences within <paramref name="maxLagNanoseconds"/>. The peak bin gives the
    /// offset; confidence is the peak's share of the smaller list; a second, comparable peak elsewhere flags ambiguity.
    /// </summary>
    public static TraceAlignmentResult? CrossCorrelate(
        IReadOnlyList<long> baselineTimes, IReadOnlyList<long> candidateTimes, long maxLagNanoseconds,
        long binNanoseconds = 1_000_000, int maxEvents = 50_000, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baselineTimes);
        ArgumentNullException.ThrowIfNull(candidateTimes);
        if (baselineTimes.Count == 0 || candidateTimes.Count == 0 || maxLagNanoseconds <= 0 || binNanoseconds <= 0) return null;
        var a = baselineTimes.Order().Take(maxEvents).ToArray();
        var b = candidateTimes.Order().Take(maxEvents).ToArray();
        var hist = new Dictionary<long, (int Count, double Sum)>();
        var start = 0;
        foreach (var t in b)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // baseline events within [t - maxLag, t + maxLag] after shifting: diff = base - cand
            var low = t - maxLagNanoseconds;
            while (start < a.Length && a[start] < low) start++;
            for (var i = start; i < a.Length && a[i] <= t + maxLagNanoseconds; i++)
            {
                var diff = a[i] - t;
                var key = (long)Math.Floor((double)diff / binNanoseconds);
                hist.TryGetValue(key, out var cur);
                hist[key] = (cur.Count + 1, cur.Sum + diff);
            }
        }
        if (hist.Count == 0) return null;
        var ranked = hist.OrderByDescending(kv => kv.Value.Count).ThenBy(kv => kv.Key).ToArray();
        var best = ranked[0];
        var peak = best.Value.Count;
        var neighbours = hist.GetValueOrDefault(best.Key - 1).Count + hist.GetValueOrDefault(best.Key + 1).Count;
        var support = Math.Min(peak + neighbours, Math.Min(a.Length, b.Length));
        var confidence = (double)support / Math.Min(a.Length, b.Length);
        var rival = ranked.Skip(1).FirstOrDefault(kv => Math.Abs(kv.Key - best.Key) > 1);
        var ambiguous = rival.Value.Count >= 0.9 * peak && rival.Value.Count > 0;
        if (ambiguous) confidence = Math.Min(confidence, 0.5);
        var offset = (long)Math.Round(best.Value.Sum / peak);
        var low2 = confidence < LowConfidenceThreshold;
        var note = ambiguous
            ? $"Ambiguous: a second lag ({rival.Key * binNanoseconds / 1e6:F1} ms) correlates almost as well; use an explicit anchor."
            : $"Correlation peak supports {support} of {Math.Min(a.Length, b.Length)} events.";
        return new(offset, 0, 0, confidence, low2, 0, 0, "correlation", note);
    }

    /// <summary>Timestamps of one CAN id, for use with <see cref="CrossCorrelate"/>.</summary>
    public static IReadOnlyList<long> IdTimes(IReadOnlyList<CanFrame> frames, uint id)
    {
        var list = new List<long>();
        foreach (var f in frames) if (f.Identifier == id) list.Add(f.TimestampNanoseconds);
        return list;
    }

    private static long? FirstTime(IReadOnlyList<CanFrame> frames, uint id)
    {
        foreach (var f in frames) if (f.Identifier == id) return f.TimestampNanoseconds;
        return null;
    }

    private static long[] StartTimes(IReadOnlyList<DiagnosticTransaction> items, byte[] prefix) =>
        items.Where(t => t.Request is { } r && r.Payload.AsSpan().StartsWith(prefix))
            .Select(t => t.StartTimestampNanoseconds).Order().ToArray();
}
