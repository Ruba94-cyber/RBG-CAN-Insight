using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis.Events;

/// <summary>The effective traffic-gap threshold: never smaller than a few median inter-frame times.</summary>
public static class GapThreshold
{
    /// <summary>The effective gap threshold is also at least this many times the trace's median inter-frame
    /// time, so a slow-cadence trace does not report a gap between every pair of frames.</summary>
    public const int MedianMultiplier = 3;

    private const int MaxCadenceSamples = 100_000;

    /// <summary>max(<paramref name="minimumNanoseconds"/>, 3 x median positive inter-frame time).</summary>
    public static long Effective(IReadOnlyList<CanFrame> frames, long minimumNanoseconds)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count < 3) return minimumNanoseconds;
        var step = Math.Max(1, (frames.Count - 1) / MaxCadenceSamples);
        var deltas = new List<long>(Math.Min(frames.Count, MaxCadenceSamples + 1));
        for (var i = step; i < frames.Count; i += step)
        {
            var d = frames[i].TimestampNanoseconds - frames[i - step].TimestampNanoseconds;
            if (d > 0) deltas.Add(d / step);
        }
        if (deltas.Count == 0) return minimumNanoseconds;
        deltas.Sort();
        var median = deltas[deltas.Count / 2];
        return Math.Max(minimumNanoseconds,
            median > long.MaxValue / MedianMultiplier ? long.MaxValue : median * MedianMultiplier);
    }
}
