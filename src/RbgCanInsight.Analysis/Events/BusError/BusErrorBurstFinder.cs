using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis.Events;

/// <summary>A run of consecutive error frames on one channel (no good frame in between).</summary>
/// <param name="FrameIndices">Indices (into the trace) of every error frame of the run, in order.</param>
/// <param name="NextFrameIndex">Next frame of any kind on the same channel after the run, or -1 at the end of the trace.</param>
public sealed record BusErrorBurst(int Channel, IReadOnlyList<int> FrameIndices, int NextFrameIndex)
{
    public int Count => FrameIndices.Count;
    public int FirstIndex => FrameIndices[0];
    public int LastIndex => FrameIndices[^1];
}

/// <summary>Pure helper: groups the error frames of every channel into bursts. Channels are isolated from each
/// other. A burst ends at a good frame, or at a gap of at least <c>continuationLimit</c> between two error frames.</summary>
public static class BusErrorBurstFinder
{
    public static IReadOnlyList<BusErrorBurst> Find(
        IReadOnlyList<CanFrame> frames, Func<int, long> continuationLimitNanosecondsByChannel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(continuationLimitNanosecondsByChannel);
        var perChannel = new SortedDictionary<int, List<int>>();
        for (var i = 0; i < frames.Count; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            // A controller status / driver report is not an error frame on the wire and neither ends nor extends a burst.
            if (frames[i].IsDriverReport) continue;
            if (!perChannel.TryGetValue(frames[i].Channel, out var list))
                perChannel[frames[i].Channel] = list = [];
            list.Add(i);
        }

        var bursts = new List<BusErrorBurst>();
        foreach (var (channel, indices) in perChannel)
        {
            var limit = continuationLimitNanosecondsByChannel(channel);
            var p = 0;
            while (p < indices.Count)
            {
                if ((p & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                if (!frames[indices[p]].IsError) { p++; continue; }
                var run = new List<int> { indices[p] };
                var q = p + 1;
                while (q < indices.Count && frames[indices[q]].IsError &&
                       frames[indices[q]].TimestampNanoseconds - frames[indices[q - 1]].TimestampNanoseconds < limit)
                {
                    run.Add(indices[q]);
                    q++;
                }
                bursts.Add(new BusErrorBurst(channel, run, q < indices.Count ? indices[q] : -1));
                p = q;
            }
        }
        return bursts;
    }
}
