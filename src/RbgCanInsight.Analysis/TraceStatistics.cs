using System.Runtime.InteropServices;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis;

/// <summary>
/// One specific timing gap between two consecutive frames of the same identifier, anomalously
/// large relative to that identifier's own average period. Unlike <see cref="MessageStatisticsRow"/>
/// (one row per identifier, summarizing its single worst gap over the whole trace), every
/// occurrence is captured here so incidents can be read back in chronological order — "what
/// happened, and when" across the whole trace, not "which IDs have issues".
/// </summary>
public sealed record TimingIncident(
    int Channel,
    uint Identifier,
    bool IsExtended,
    long TimestampNanoseconds,
    int FrameIndex,
    double GapMilliseconds,
    double AveragePeriodMilliseconds,
    double RatioVsAverage);

public sealed record MessageStatisticsRow(
    int Channel,
    uint Identifier,
    bool IsExtended,
    long FrameCount,
    long FirstTimestampNanoseconds,
    long LastTimestampNanoseconds,
    double AveragePeriodMilliseconds,
    double MinPeriodMilliseconds,
    double MaxPeriodMilliseconds,
    int MinLength,
    int MaxLength,
    double StdDevPeriodMilliseconds = 0,
    int BurstCount = 0);

/// <summary>One source-verified per-identifier statistical result. SourceIndex is
/// the zero-based original logger index, never the CAN channel.</summary>
public sealed record SourceMessageStatisticsRow(int SourceIndex, MessageStatisticsRow Row);

/// <summary>One timing incident with the immutable identity of its original
/// physical logger. The embedded frame index addresses the merged frame store.</summary>
public sealed record SourceTimingIncident(int SourceIndex, TimingIncident Incident);

/// <summary>Per-identifier statistics over a loaded trace. The ordered path keeps streaming
/// summaries; only keys with timestamp inversions materialize compact frame indices for a
/// chronological fallback. CAN frames/payloads are not copied, and the trace is never globally
/// sorted.</summary>
public static class TraceStatistics
{
    /// <summary>A gap this much shorter than the identifier's own average period counts as a
    /// "burst" occurrence — symmetric to <see cref="FindTimingIncidents"/>'s default 2.5x-slower
    /// threshold, but for messages arriving unusually fast (retries, event-triggered supplementary
    /// sends) rather than unusually slow.</summary>
    private const double BurstRatioThreshold = 0.4;

    /// <summary>Says when a periodic identifier was silent at the start or the end of its channel's recording: at
    /// least 1 s, 5 average periods and twice its longest gap, so slow or event messages are not flagged. Empty when
    /// it was there throughout or has fewer than 5 frames.</summary>
    public static string Presence(MessageStatisticsRow row, long channelStartNanoseconds, long channelEndNanoseconds)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.FrameCount < 5 || row.AveragePeriodMilliseconds <= 0) return string.Empty;
        var quiet = 1e6 * Math.Max(1000, Math.Max(5 * row.AveragePeriodMilliseconds, 2 * row.MaxPeriodMilliseconds));
        var late = row.FirstTimestampNanoseconds - channelStartNanoseconds > quiet;
        var early = channelEndNanoseconds - row.LastTimestampNanoseconds > quiet;
        string S(long ns) => (ns / 1e9).ToString("F3", System.Globalization.CultureInfo.InvariantCulture);
        return late && early ? $"Only from {S(row.FirstTimestampNanoseconds)} s to {S(row.LastTimestampNanoseconds)} s"
            : late ? $"Starts at {S(row.FirstTimestampNanoseconds)} s"
            : early ? $"Stops at {S(row.LastTimestampNanoseconds)} s"
            : string.Empty;
    }

    /// <summary>
    /// Computes legacy channel/ID statistics. This signature has no original-logger identity,
    /// so same-ID frames from merged sources remain in one group; use <see cref="ComputeBySource"/>
    /// when an exact source map is available.
    /// </summary>
    public static IReadOnlyList<MessageStatisticsRow> Compute(IReadOnlyList<CanFrame> frames)
    {
        var accumulators = new Dictionary<(int Channel, uint Identifier, bool IsExtended), Accumulator>();
        for (var index = 0; index < frames.Count; index++)
        {
            var frame = frames[index];
            var key = (frame.Channel, frame.Identifier, frame.IsExtended);
            ref var accumulator = ref CollectionsMarshal.GetValueRefOrAddDefault(
                accumulators, key, out _);
            accumulator.Add(frame);
        }

        var unorderedKeys = accumulators.Where(pair => !pair.Value.IsChronological)
            .Select(pair => pair.Key).ToHashSet();
        if (unorderedKeys.Count > 0)
        {
            var indicesByKey = new Dictionary<(int Channel, uint Identifier, bool IsExtended), List<int>>();
            for (var index = 0; index < frames.Count; index++)
            {
                var frame = frames[index];
                var key = (frame.Channel, frame.Identifier, frame.IsExtended);
                if (!unorderedKeys.Contains(key)) continue;
                if (!indicesByKey.TryGetValue(key, out var indices))
                    indicesByKey.Add(key, indices = []);
                indices.Add(index);
            }
            foreach (var (key, indices) in indicesByKey)
            {
                var accumulator = accumulators[key];
                accumulator.SetFrameIndices(indices);
                accumulators[key] = accumulator;
            }
        }

        var rows = accumulators
            .OrderBy(pair => pair.Key.Channel)
            .ThenBy(pair => pair.Key.Identifier)
            .ThenBy(pair => pair.Key.IsExtended)
            .Select(pair => pair.Value.ToRow(frames, pair.Key.Channel, pair.Key.Identifier, pair.Key.IsExtended))
            .ToArray();
        return AttachBurstCounts(frames, rows, unorderedKeys, accumulators);
    }

    /// <summary>
    /// Calculate cycle statistics independently for each original logger.
    /// The source callback maps an index of the merged frame store to the
    /// original acquisition; timestamps are NEVER aligned across loggers.
    /// Streaming summaries are used unless a source/ID has out-of-order timestamps; only then
    /// does a second pass retain indices for affected groups. CAN frame payloads are not copied.
    /// </summary>
    public static IReadOnlyList<SourceMessageStatisticsRow> ComputeBySource(
        IReadOnlyList<CanFrame> frames, Func<int, int> sourceAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(sourceAt);
        var accumulators = new Dictionary<(int Source, int Channel, uint Id, bool Extended), Accumulator>();
        for (var index = 0; index < frames.Count; index++)
        {
            if ((index & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            var source = sourceAt(index);
            if (source < 0) throw new ArgumentOutOfRangeException(nameof(sourceAt),
                "A CAN frame has no valid original recording index.");
            var frame = frames[index];
            var key = (source, frame.Channel, frame.Identifier, frame.IsExtended);
            ref var accumulator = ref CollectionsMarshal.GetValueRefOrAddDefault(
                accumulators, key, out _);
            accumulator.Add(frame);
        }

        var unorderedKeys = accumulators.Where(pair => !pair.Value.IsChronological)
            .Select(pair => pair.Key).ToHashSet();
        if (unorderedKeys.Count > 0)
        {
            var indicesByKey = new Dictionary<(int Source, int Channel, uint Id, bool Extended), List<int>>();
            for (var index = 0; index < frames.Count; index++)
            {
                if ((index & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                var frame = frames[index];
                var source = sourceAt(index);
                if (source < 0) throw new ArgumentOutOfRangeException(nameof(sourceAt),
                    "A CAN frame has no valid original recording index.");
                var key = (source, frame.Channel, frame.Identifier, frame.IsExtended);
                if (!unorderedKeys.Contains(key)) continue;
                if (!indicesByKey.TryGetValue(key, out var indices))
                    indicesByKey.Add(key, indices = []);
                indices.Add(index);
            }
            foreach (var (key, indices) in indicesByKey)
            {
                var accumulator = accumulators[key];
                accumulator.SetFrameIndices(indices);
                accumulators[key] = accumulator;
            }
        }

        var rows = accumulators.OrderBy(pair => pair.Key.Source)
            .ThenBy(pair => pair.Key.Channel)
            .ThenBy(pair => pair.Key.Id)
            .ThenBy(pair => pair.Key.Extended)
            .Select(pair => new SourceMessageStatisticsRow(pair.Key.Source,
                pair.Value.ToRow(frames, pair.Key.Channel, pair.Key.Id, pair.Key.Extended,
                    cancellationToken)))
            .ToArray();
        return AttachBurstCountsBySource(frames, sourceAt, rows, unorderedKeys,
            accumulators, cancellationToken);
    }

    private static IReadOnlyList<MessageStatisticsRow> AttachBurstCounts(
        IReadOnlyList<CanFrame> frames,
        IReadOnlyList<MessageStatisticsRow> rows,
        IReadOnlySet<(int Channel, uint Identifier, bool IsExtended)> unorderedKeys,
        IReadOnlyDictionary<(int Channel, uint Identifier, bool IsExtended), Accumulator> accumulators)
    {
        var averages = rows.Where(row => row.FrameCount >= 3 && row.AveragePeriodMilliseconds > 0)
            .ToDictionary(row => (row.Channel, row.Identifier, row.IsExtended),
                row => row.AveragePeriodMilliseconds);
        if (averages.Count == 0) return rows;

        var counts = new Dictionary<(int Channel, uint Identifier, bool IsExtended), int>();
        var last = new Dictionary<(int Channel, uint Identifier, bool IsExtended), long>();
        for (var index = 0; index < frames.Count; index++)
        {
            var frame = frames[index];
            var key = (frame.Channel, frame.Identifier, frame.IsExtended);
            if ((unorderedKeys.Count > 0 && unorderedKeys.Contains(key)) ||
                !averages.TryGetValue(key, out var averageMs))
                continue;
            if (last.TryGetValue(key, out var previous))
                AddBurstIfShort(key, GapMilliseconds(frame.TimestampNanoseconds, previous), averageMs, counts);
            last[key] = frame.TimestampNanoseconds;
        }

        foreach (var key in unorderedKeys)
        {
            if (!averages.TryGetValue(key, out var averageMs)) continue;
            var accumulator = accumulators[key];
            counts[key] = CountBursts(accumulator.FrameIndices!, frames, averageMs);
        }

        return rows.Select(row =>
        {
            var key = (row.Channel, row.Identifier, row.IsExtended);
            return counts.TryGetValue(key, out var count) ? row with { BurstCount = count } : row;
        }).ToArray();
    }

    private static IReadOnlyList<SourceMessageStatisticsRow> AttachBurstCountsBySource(
        IReadOnlyList<CanFrame> frames,
        Func<int, int> sourceAt,
        IReadOnlyList<SourceMessageStatisticsRow> rows,
        IReadOnlySet<(int Source, int Channel, uint Id, bool Extended)> unorderedKeys,
        IReadOnlyDictionary<(int Source, int Channel, uint Id, bool Extended), Accumulator> accumulators,
        CancellationToken cancellationToken)
    {
        var averages = rows.Where(item => item.Row.FrameCount >= 3 && item.Row.AveragePeriodMilliseconds > 0)
            .ToDictionary(item => (item.SourceIndex, item.Row.Channel,
                    item.Row.Identifier, item.Row.IsExtended),
                item => item.Row.AveragePeriodMilliseconds);
        if (averages.Count == 0) return rows;

        var counts = new Dictionary<(int Source, int Channel, uint Id, bool Extended), int>();
        var last = new Dictionary<(int Source, int Channel, uint Id, bool Extended), long>();
        for (var index = 0; index < frames.Count; index++)
        {
            if ((index & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            var frame = frames[index];
            var source = sourceAt(index);
            if (source < 0) throw new ArgumentOutOfRangeException(nameof(sourceAt));
            var key = (source, frame.Channel, frame.Identifier, frame.IsExtended);
            if ((unorderedKeys.Count > 0 && unorderedKeys.Contains(key)) ||
                !averages.TryGetValue(key, out var averageMs))
                continue;
            if (last.TryGetValue(key, out var previous))
                AddBurstIfShort(key, GapMilliseconds(frame.TimestampNanoseconds, previous), averageMs, counts);
            last[key] = frame.TimestampNanoseconds;
        }

        foreach (var key in unorderedKeys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!averages.TryGetValue(key, out var averageMs)) continue;
            var accumulator = accumulators[key];
            counts[key] = CountBursts(accumulator.FrameIndices!, frames, averageMs,
                cancellationToken);
        }

        return rows.Select(item =>
        {
            var key = (item.SourceIndex, item.Row.Channel,
                item.Row.Identifier, item.Row.IsExtended);
            return counts.TryGetValue(key, out var count)
                ? item with { Row = item.Row with { BurstCount = count } }
                : item;
        }).ToArray();
    }

    private static int CountBursts(List<int> frameIndices,
        IReadOnlyList<CanFrame> frames, double averageMs,
        CancellationToken cancellationToken = default)
    {
        var count = 0;
        var thresholdMs = averageMs * BurstRatioThreshold;
        for (var i = 1; i < frameIndices.Count; i++)
        {
            if ((i & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            var gapMs = GapMilliseconds(frames[frameIndices[i]].TimestampNanoseconds,
                frames[frameIndices[i - 1]].TimestampNanoseconds);
            if (gapMs <= thresholdMs) count++;
        }
        return count;
    }

    private static void AddBurstIfShort<TKey>(TKey key, double gapMs,
        double averageMs, Dictionary<TKey, int> counts) where TKey : notnull
    {
        if (gapMs >= 0 && gapMs <= averageMs * BurstRatioThreshold)
            counts[key] = counts.GetValueOrDefault(key) + 1;
    }

    /// <summary>Find observed period gaps only between frames from the
    /// same original recording, bus, wire ID and frame format. The returned
    /// global frame index remains usable to open exact raw evidence.</summary>
    public static IReadOnlyList<SourceTimingIncident> FindTimingIncidentsBySource(
        IReadOnlyList<CanFrame> frames,
        IReadOnlyList<SourceMessageStatisticsRow> statistics,
        Func<int, int> sourceAt,
        double ratioThreshold = 2.5,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(sourceAt);
        if (!double.IsFinite(ratioThreshold) || ratioThreshold <= 0)
            throw new ArgumentOutOfRangeException(nameof(ratioThreshold));

        var averages = new Dictionary<(int Source, int Channel, uint Id, bool Extended), double>();
        foreach (var sourceRow in statistics)
        {
            var row = sourceRow.Row;
            if (row.FrameCount >= 3 && row.AveragePeriodMilliseconds > 0)
                averages[(sourceRow.SourceIndex, row.Channel, row.Identifier,
                    row.IsExtended)] = row.AveragePeriodMilliseconds;
        }
        var previous = new Dictionary<(int Source, int Channel, uint Id, bool Extended), long>();
        var unorderedKeys = new HashSet<(int Source, int Channel, uint Id, bool Extended)>();
        var incidents = new List<SourceTimingIncident>();
        for (var index = 0; index < frames.Count; index++)
        {
            if ((index & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            var frame = frames[index];
            var source = sourceAt(index);
            if (source < 0) throw new ArgumentOutOfRangeException(nameof(sourceAt));
            var key = (source, frame.Channel, frame.Identifier, frame.IsExtended);
            if (!averages.TryGetValue(key, out var averageMs)) continue;
            if (previous.TryGetValue(key, out var last))
            {
                if (frame.TimestampNanoseconds < last)
                    unorderedKeys.Add(key);
                else if (unorderedKeys.Count == 0 || !unorderedKeys.Contains(key))
                {
                    var gapMs = GapMilliseconds(frame.TimestampNanoseconds, last);
                    if (gapMs / averageMs >= ratioThreshold)
                        incidents.Add(new SourceTimingIncident(source,
                        new TimingIncident(frame.Channel, frame.Identifier,
                            frame.IsExtended, frame.TimestampNanoseconds,
                            index, gapMs, averageMs, gapMs / averageMs)));
                }
            }
            previous[key] = frame.TimestampNanoseconds;
        }

        if (unorderedKeys.Count > 0)
        {
            incidents.RemoveAll(item => unorderedKeys.Contains((item.SourceIndex,
                item.Incident.Channel, item.Incident.Identifier, item.Incident.IsExtended)));
            var indicesByKey = new Dictionary<(int Source, int Channel, uint Id, bool Extended), List<int>>();
            for (var index = 0; index < frames.Count; index++)
            {
                if ((index & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                var frame = frames[index];
                var source = sourceAt(index);
                if (source < 0) throw new ArgumentOutOfRangeException(nameof(sourceAt));
                var key = (source, frame.Channel, frame.Identifier, frame.IsExtended);
                if (!unorderedKeys.Contains(key)) continue;
                if (!indicesByKey.TryGetValue(key, out var indices))
                    indicesByKey.Add(key, indices = []);
                indices.Add(index);
            }
            foreach (var (key, indices) in indicesByKey)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SortFrameIndicesByTime(indices, frames);
                var averageMs = averages[key];
                for (var i = 1; i < indices.Count; i++)
                {
                    if ((i & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                    var index = indices[i];
                    var frame = frames[index];
                    var gapMs = GapMilliseconds(frame.TimestampNanoseconds,
                        frames[indices[i - 1]].TimestampNanoseconds);
                    if (gapMs / averageMs >= ratioThreshold)
                        incidents.Add(new SourceTimingIncident(key.Source,
                            new TimingIncident(frame.Channel, frame.Identifier,
                                frame.IsExtended, frame.TimestampNanoseconds,
                                index, gapMs, averageMs, gapMs / averageMs)));
                }
            }
        }
        return incidents.OrderBy(item => item.Incident.TimestampNanoseconds)
            .ThenBy(item => item.SourceIndex)
            .ThenBy(item => item.Incident.FrameIndex).ToArray();
    }

    /// <summary>
    /// Uses chronological per-ID frame indices to flag every gap between consecutive frames of
    /// the same identifier that is at least <paramref name="ratioThreshold"/>
    /// times that identifier's own average period (computed from <paramref name="statistics"/>).
    /// Returned in timestamp order so incidents across every ID interleave by when they actually
    /// happened, not grouped by which ID they belong to.
    /// </summary>
    public static IReadOnlyList<TimingIncident> FindTimingIncidents(
        IReadOnlyList<CanFrame> frames, IReadOnlyList<MessageStatisticsRow> statistics, double ratioThreshold = 2.5)
    {
        var averageByKey = new Dictionary<(int Channel, uint Identifier, bool IsExtended), double>();
        foreach (var row in statistics)
        {
            if (row.FrameCount >= 3 && row.AveragePeriodMilliseconds > 0)
            {
                averageByKey[(row.Channel, row.Identifier, row.IsExtended)] = row.AveragePeriodMilliseconds;
            }
        }

        var previous = new Dictionary<(int Channel, uint Identifier, bool IsExtended), long>();
        var unorderedKeys = new HashSet<(int Channel, uint Identifier, bool IsExtended)>();
        var incidents = new List<TimingIncident>();
        for (var index = 0; index < frames.Count; index++)
        {
            var frame = frames[index];
            var key = (frame.Channel, frame.Identifier, frame.IsExtended);
            if (!averageByKey.TryGetValue(key, out var averageMs)) continue;
            if (previous.TryGetValue(key, out var last))
            {
                if (frame.TimestampNanoseconds < last)
                    unorderedKeys.Add(key);
                else if (unorderedKeys.Count == 0 || !unorderedKeys.Contains(key))
                {
                    var gapMs = GapMilliseconds(frame.TimestampNanoseconds, last);
                    var ratio = gapMs / averageMs;
                    if (ratio >= ratioThreshold)
                    {
                        incidents.Add(new TimingIncident(
                            frame.Channel, frame.Identifier, frame.IsExtended,
                            frame.TimestampNanoseconds, index, gapMs, averageMs, ratio));
                    }
                }
            }
            previous[key] = frame.TimestampNanoseconds;
        }

        if (unorderedKeys.Count > 0)
        {
            incidents.RemoveAll(item => unorderedKeys.Contains((item.Channel,
                item.Identifier, item.IsExtended)));
            var indicesByKey = new Dictionary<(int Channel, uint Identifier, bool IsExtended), List<int>>();
            for (var index = 0; index < frames.Count; index++)
            {
                var frame = frames[index];
                var key = (frame.Channel, frame.Identifier, frame.IsExtended);
                if (!unorderedKeys.Contains(key)) continue;
                if (!indicesByKey.TryGetValue(key, out var indices))
                    indicesByKey.Add(key, indices = []);
                indices.Add(index);
            }
            foreach (var (key, indices) in indicesByKey)
            {
                SortFrameIndicesByTime(indices, frames);
                var averageMs = averageByKey[key];
                for (var i = 1; i < indices.Count; i++)
                {
                    var index = indices[i];
                    var frame = frames[index];
                    var gapMs = GapMilliseconds(frame.TimestampNanoseconds,
                        frames[indices[i - 1]].TimestampNanoseconds);
                    var ratio = gapMs / averageMs;
                    if (ratio >= ratioThreshold)
                    {
                        incidents.Add(new TimingIncident(
                            frame.Channel, frame.Identifier, frame.IsExtended,
                            frame.TimestampNanoseconds, index, gapMs, averageMs, ratio));
                    }
                }
            }
        }

        return incidents.OrderBy(incident => incident.TimestampNanoseconds).ToArray();
    }

    private struct Accumulator
    {
        private long _count;
        private long _first;
        private long _last;
        private double _minPeriodMs;
        private double _maxPeriodMs;
        private double _periodSumMs;
        private double _periodSumSquaresMs;
        private bool _chronological;
        private List<int>? _frameIndices;
        private int _minLength;
        private int _maxLength;

        public readonly bool IsChronological => _chronological;

        public void Add(in CanFrame frame)
        {
            if (_count == 0)
            {
                _chronological = true;
                _first = frame.TimestampNanoseconds;
                _minPeriodMs = double.MaxValue;
                _minLength = frame.DataLength;
                _maxLength = frame.DataLength;
            }
            else
            {
                var inTimeOrder = frame.TimestampNanoseconds >= _last;
                if (!inTimeOrder)
                    _chronological = false;
                var periodMs = inTimeOrder
                    ? GapMilliseconds(frame.TimestampNanoseconds, _last)
                    : 0;
                _minPeriodMs = Math.Min(_minPeriodMs, periodMs);
                _maxPeriodMs = Math.Max(_maxPeriodMs, periodMs);
                _periodSumMs += periodMs;
                _periodSumSquaresMs += periodMs * periodMs;
                _minLength = Math.Min(_minLength, frame.DataLength);
                _maxLength = Math.Max(_maxLength, frame.DataLength);
            }

            _last = frame.TimestampNanoseconds;
            _count++;
        }

        public void SetFrameIndices(List<int> indices) => _frameIndices = indices;
        public readonly List<int>? FrameIndices => _frameIndices;

        public readonly MessageStatisticsRow ToRow(
            IReadOnlyList<CanFrame> frames, int channel, uint identifier, bool isExtended,
            CancellationToken cancellationToken = default)
        {
            var first = _first;
            var last = _last;
            var minPeriodMs = _minPeriodMs;
            var maxPeriodMs = _maxPeriodMs;
            var periodSumMs = _periodSumMs;
            var periodSumSquaresMs = _periodSumSquaresMs;
            var count = _count;

            if (_frameIndices is { } indices)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SortFrameIndicesByTime(indices, frames);
                first = frames[indices[0]].TimestampNanoseconds;
                last = frames[indices[^1]].TimestampNanoseconds;
                minPeriodMs = double.MaxValue;
                maxPeriodMs = periodSumMs = 0;
                periodSumSquaresMs = 0;
                for (var i = 1; i < indices.Count; i++)
                {
                    if ((i & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                    var periodMs = GapMilliseconds(frames[indices[i]].TimestampNanoseconds,
                        frames[indices[i - 1]].TimestampNanoseconds);
                    minPeriodMs = Math.Min(minPeriodMs, periodMs);
                    maxPeriodMs = Math.Max(maxPeriodMs, periodMs);
                    periodSumMs += periodMs;
                    periodSumSquaresMs += periodMs * periodMs;
                }
            }

            var periodCount = count - 1;
            var averageMs = periodCount > 0 ? periodSumMs / periodCount : 0;
            var variance = periodCount > 0
                ? Math.Max(0, periodSumSquaresMs / periodCount - averageMs * averageMs)
                : 0;

            return new MessageStatisticsRow(
                channel,
                identifier,
                isExtended,
                count,
                first,
                last,
                averageMs,
                count > 1 ? minPeriodMs : 0,
                count > 1 ? maxPeriodMs : 0,
                _minLength,
                _maxLength,
                Math.Sqrt(variance),
                0);
        }
    }

    /// <summary>Converts an ordered signed-timestamp difference through unsigned arithmetic so
    /// the valid distance from <see cref="long.MinValue"/> to <see cref="long.MaxValue"/> does not
    /// overflow a signed 64-bit intermediate.</summary>
    private static double GapMilliseconds(long later, long earlier)
    {
        if (earlier >= 0 || later < 0)
            return (later - earlier) / 1_000_000d;

        var nanoseconds = unchecked((ulong)later - (ulong)earlier);
        return nanoseconds / 1_000_000d;
    }

    private static void SortFrameIndicesByTime(List<int> indices, IReadOnlyList<CanFrame> frames)
    {
        indices.Sort((left, right) =>
        {
            var timestamp = frames[left].TimestampNanoseconds.CompareTo(
                frames[right].TimestampNanoseconds);
            return timestamp != 0 ? timestamp : left.CompareTo(right);
        });
    }
}
