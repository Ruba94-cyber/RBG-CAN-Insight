using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis;

/// <summary>
/// A greyed "ghost" row shown directly below the latest row of an ID in the Trace's
/// "Latest per ID" view: the previous frame of that ID whose payload differs from the
/// current one. <see cref="FrameIndex"/> is the ghost's own frame,
/// <see cref="ParentFrameIndex"/> the real (latest) frame it hangs under and
/// <see cref="Opacity"/> its current fade, from 1 (just replaced) down to 0 (gone).
/// A ghost is a display artefact only: it is never selected, exported, counted or searched.
/// </summary>
public readonly record struct GhostRow(int FrameIndex, int ParentFrameIndex, double Opacity);

/// <summary>
/// Pure logic for ghost rows. Time is trace time: the timestamp of the replay head
/// (the last visible frame), not the wall clock, so the fade follows replay speed,
/// pausing and scrubbing.
/// </summary>
public static class TraceGhostRows
{
    /// <summary>How many same-ID frames are inspected when looking for the last payload change.</summary>
    public const int MaxLookback = 64;

    /// <summary>Linear fade: 1 at elapsed 0, 0 at or beyond the duration; 0 when disabled (duration &lt;= 0).</summary>
    public static double Opacity(long elapsedNs, long durationNs)
    {
        if (durationNs <= 0) return 0;
        if (elapsedNs <= 0) return 1;
        if (elapsedNs >= durationNs) return 0;
        return 1d - (double)elapsedNs / durationNs;
    }

    /// <summary>
    /// Ghost for one latest frame, or null. The ghost is the most recent earlier frame of the
    /// same ID (via <paramref name="previousSameKeyIndex"/>) whose payload differs from the
    /// latest frame. The fade starts when the current payload first appeared, so repeated
    /// identical frames do not restart it. Returns null when disabled, when no earlier payload
    /// differs, or when the change is older than the duration.
    /// </summary>
    public static GhostRow? ForLatest(
        IReadOnlyList<CanFrame> frames, int[] previousSameKeyIndex, int latestIndex,
        long traceTimeNs, long durationNs)
    {
        if (durationNs <= 0 || latestIndex < 0 || latestIndex >= frames.Count) return null;

        var latest = frames[latestIndex];
        var current = latestIndex; // oldest frame seen so far that still carries the latest payload
        for (var step = 0; step < MaxLookback; step++)
        {
            var previous = current < previousSameKeyIndex.Length ? previousSameKeyIndex[current] : -1;
            if (previous < 0 || previous >= current) return null;

            if (!SamePayload(frames[previous], latest))
            {
                var opacity = Opacity(traceTimeNs - frames[current].TimestampNanoseconds, durationNs);
                return opacity > 0 ? new GhostRow(previous, latestIndex, opacity) : null;
            }

            current = previous;
            if (traceTimeNs - frames[current].TimestampNanoseconds >= durationNs) return null;
        }

        return null;
    }

    /// <summary>
    /// Ghosts for every latest row, in the order of <paramref name="latestIndices"/>
    /// (ascending frame index), at most one per row.
    /// </summary>
    public static IReadOnlyList<GhostRow> ForLatestRows(
        IReadOnlyList<CanFrame> frames, int[] previousSameKeyIndex, IReadOnlyList<int> latestIndices,
        long traceTimeNs, long durationNs)
    {
        if (durationNs <= 0 || latestIndices.Count == 0) return [];

        var ghosts = new List<GhostRow>();
        for (var position = 0; position < latestIndices.Count; position++)
        {
            if (ForLatest(frames, previousSameKeyIndex, latestIndices[position], traceTimeNs, durationNs) is { } ghost)
            {
                ghosts.Add(ghost);
            }
        }

        return ghosts;
    }

    private static bool SamePayload(CanFrame a, CanFrame b)
    {
        if (a.DataLength != b.DataLength) return false;
        Span<byte> left = stackalloc byte[64];
        Span<byte> right = stackalloc byte[64];
        a.CopyPayloadTo(left);
        b.CopyPayloadTo(right);
        return left[..a.DataLength].SequenceEqual(right[..b.DataLength]);
    }
}
