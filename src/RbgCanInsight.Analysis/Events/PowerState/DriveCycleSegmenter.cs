using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis.Events;

/// <summary>What a drive cycle was derived from, strongest first.</summary>
public enum DriveCycleBasis
{
    /// <summary>User-confirmed ignition signals (on while a value is at or above the configured minimum).</summary>
    Ignition,
    /// <summary>User-confirmed engine signals (speed / rpm above the running threshold).</summary>
    Engine,
    /// <summary>Neither is available: traffic bursts separated by bus silence (inferred).</summary>
    BusSilence
}

/// <summary>Options of the segmentation. Signal keys are <see cref="SignalTimeline.Key"/> values the user confirmed;
/// they are resolved to timelines when the services are composed.</summary>
public sealed record DriveCycleSettings
{
    public IReadOnlyList<string> IgnitionSignalKeys { get; init; } = [];
    /// <summary>Ignition counts as on at or above this physical value (1 suits 0/1 and 0..3 enumerations alike).</summary>
    public double IgnitionOnMinimum { get; init; } = 1;
    public IReadOnlyList<string> EngineSignalKeys { get; init; } = [];
    /// <summary>The engine counts as running at or above this physical value (rpm or speed of the confirmed signal).</summary>
    public double EngineRunningThreshold { get; init; } = 300;
    /// <summary>Engine-off intervals shorter than this do not split an engine run (stalls, rpm dips).</summary>
    public long EngineMinOffNanoseconds { get; init; } = 2_000_000_000L;
    /// <summary>Silence that separates two cycles when only bus traffic is available.</summary>
    public long BusSilenceNanoseconds { get; init; } = 5_000_000_000L;

    public bool IsValid => double.IsFinite(IgnitionOnMinimum) && double.IsFinite(EngineRunningThreshold) &&
                           EngineMinOffNanoseconds >= 0 && BusSilenceNanoseconds > 0;
}

/// <summary>The resolved ignition / engine timelines, a <see cref="VehicleEventServices"/> item.</summary>
public sealed class DriveCycleInputs(IReadOnlyList<SignalTimeline> ignition, IReadOnlyList<SignalTimeline> engine)
{
    public IReadOnlyList<SignalTimeline> Ignition { get; } = ignition ?? throw new ArgumentNullException(nameof(ignition));
    public IReadOnlyList<SignalTimeline> Engine { get; } = engine ?? throw new ArgumentNullException(nameof(engine));
}

/// <summary>One ignition / engine / bus-activity cycle of the trace. <see cref="Number"/> counts from 1 in time order.</summary>
public sealed record VehicleCycle(
    int Number, DriveCycleBasis Basis, long StartNanoseconds, long EndNanoseconds, int StartFrameIndex, int EndFrameIndex,
    bool StartsBeforeTrace, bool EndsAfterTrace, bool EngineRan, long EngineRunNanoseconds,
    int ConversationCount, int NrcCount, int DtcReported, int ErrorFrameCount)
{
    public long DurationNanoseconds => EndNanoseconds - StartNanoseconds;
    public bool IsInferred => Basis == DriveCycleBasis.BusSilence;
}

/// <summary>Ordered cycles with lookups. Everything is observed from the trace; a cycle that touches the start or end of
/// the recording is flagged because its real extent is unknown.</summary>
public sealed class DriveCycleModel
{
    public static DriveCycleModel Empty { get; } = new([], DriveCycleBasis.BusSilence, []);

    private readonly long[] _starts;
    private readonly IReadOnlyList<CanFrame> _frames;

    internal DriveCycleModel(IReadOnlyList<VehicleCycle> cycles, DriveCycleBasis basis, IReadOnlyList<CanFrame> frames)
    {
        Cycles = cycles;
        Basis = basis;
        _frames = frames;
        _starts = cycles.Select(c => c.StartNanoseconds).ToArray();
    }

    public IReadOnlyList<VehicleCycle> Cycles { get; }
    public DriveCycleBasis Basis { get; }

    /// <summary>Index into <see cref="Cycles"/> of the cycle containing the time, or -1 (between cycles or no cycles).</summary>
    public int CycleIndexAtTime(long timestampNanoseconds)
    {
        var i = Array.BinarySearch(_starts, timestampNanoseconds);
        if (i < 0) i = ~i - 1;
        return i >= 0 && timestampNanoseconds <= Cycles[i].EndNanoseconds ? i : -1;
    }

    /// <summary>Index into <see cref="Cycles"/> of the cycle containing a trace frame, or -1.</summary>
    public int CycleIndexAt(int frameIndex) =>
        frameIndex < 0 || frameIndex >= _frames.Count ? -1 : CycleIndexAtTime(_frames[frameIndex].TimestampNanoseconds);

    /// <summary>1-based cycle number of a frame, or 0 when it lies outside every cycle.</summary>
    public int CycleNumberAt(int frameIndex) => CycleIndexAt(frameIndex) is var i and >= 0 ? Cycles[i].Number : 0;

    /// <summary>Cycles that start after <paramref name="timestampNanoseconds"/>; with <paramref name="engineRanOnly"/>
    /// only those in which the engine ran (a warm-up cycle in the sense of an observed engine start). Observed in
    /// this trace only: a trace says nothing about cycles it did not record.</summary>
    public int CyclesAfter(long timestampNanoseconds, bool engineRanOnly = false) =>
        Cycles.Count(c => c.StartNanoseconds > timestampNanoseconds && (!engineRanOnly || c.EngineRan));
}

/// <summary>Builds the <see cref="DriveCycleModel"/>: ignition on/off, otherwise engine runs, otherwise bus-silence
/// segments. Pure and cancellable.</summary>
public static class DriveCycleSegmenter
{
    public static DriveCycleModel Build(IReadOnlyList<CanFrame> frames, IReadOnlyList<DiagnosticConversation> conversations,
        DriveCycleSettings? settings = null, DriveCycleInputs? inputs = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(conversations);
        settings ??= new DriveCycleSettings();
        if (!settings.IsValid) settings = new DriveCycleSettings();
        if (frames.Count == 0) return DriveCycleModel.Empty;

        var traceStart = frames[0].TimestampNanoseconds;
        var traceEnd = frames[^1].TimestampNanoseconds;
        var engine = inputs is null ? [] : EngineRuns(inputs.Engine, settings, traceEnd, cancellationToken);

        List<(long Start, long End, bool Before, bool After)> intervals;
        DriveCycleBasis basis;
        if (inputs is not null && inputs.Ignition.Any(t => t.Samples.Count > 0))
        {
            basis = DriveCycleBasis.Ignition;
            intervals = OnIntervals(inputs.Ignition, settings.IgnitionOnMinimum, traceStart, traceEnd, cancellationToken);
        }
        else if (engine.Count > 0)
        {
            basis = DriveCycleBasis.Engine;
            intervals = engine.Select(e => (e.Start, e.End, e.Before || e.Start <= traceStart, e.End >= traceEnd)).ToList();
        }
        else
        {
            basis = DriveCycleBasis.BusSilence;
            intervals = SilenceSegments(frames, settings.BusSilenceNanoseconds, cancellationToken);
        }

        var cycles = new List<VehicleCycle>(intervals.Count);
        foreach (var (start, end, before, after) in intervals)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var run = 0L;
            foreach (var e in engine) run += Math.Max(0, Math.Min(end, e.End) - Math.Max(start, e.Start));
            cycles.Add(new VehicleCycle(cycles.Count + 1, basis, start, end, FirstAtOrAfter(frames, start),
                LastAtOrBefore(frames, end), before, after, run > 0, run, 0, 0, 0, 0));
        }
        return new DriveCycleModel(WithCounts(cycles, frames, conversations, cancellationToken), basis, frames);
    }

    private static List<VehicleCycle> WithCounts(List<VehicleCycle> cycles, IReadOnlyList<CanFrame> frames,
        IReadOnlyList<DiagnosticConversation> conversations, CancellationToken cancellationToken)
    {
        if (cycles.Count == 0) return cycles;
        var starts = cycles.Select(c => c.StartNanoseconds).ToArray();
        int Find(long t)
        {
            var i = Array.BinarySearch(starts, t);
            if (i < 0) i = ~i - 1;
            return i >= 0 && t <= cycles[i].EndNanoseconds ? i : -1;
        }
        var conv = new int[cycles.Count];
        var nrc = new int[cycles.Count];
        var dtc = new int[cycles.Count];
        var err = new int[cycles.Count];
        foreach (var c in conversations)
        {
            var i = Find(c.TimestampNanoseconds);
            if (i < 0) continue;
            conv[i]++;
            if (c.OutcomeKind == ConversationOutcomeKind.Negative) nrc[i]++;
            dtc[i] += c.DtcCount;
        }
        for (var k = 0; k < frames.Count; k++)
        {
            if ((k & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (!frames[k].IsError || frames[k].IsDriverReport) continue;
            var i = Find(frames[k].TimestampNanoseconds);
            if (i >= 0) err[i]++;
        }
        return cycles.Select((c, i) => c with { ConversationCount = conv[i], NrcCount = nrc[i], DtcReported = dtc[i], ErrorFrameCount = err[i] }).ToList();
    }

    private static List<(long Start, long End, bool Before, bool After)> OnIntervals(IReadOnlyList<SignalTimeline> timelines,
        double minimum, long traceStart, long traceEnd, CancellationToken cancellationToken)
    {
        var changes = new List<(long Time, int Delta, bool First)>();
        foreach (var timeline in timelines)
        {
            var on = false;
            var n = 0;
            foreach (var sample in timeline.Samples)
            {
                if ((++n & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                if (!double.IsFinite(sample.Value)) continue;
                var now = sample.Value >= minimum;
                if (now != on) changes.Add((sample.TimestampNanoseconds, now ? 1 : -1, n == 1));
                on = now;
            }
        }
        // At equal times an "on" comes first so a glitch-free hand-over from one signal to another stays one cycle.
        changes.Sort((a, b) => a.Time != b.Time ? a.Time.CompareTo(b.Time) : b.Delta.CompareTo(a.Delta));
        var result = new List<(long, long, bool, bool)>();
        var count = 0;
        long start = 0;
        var startedInProgress = false;
        foreach (var (time, delta, first) in changes)
        {
            var before = count;
            count = Math.Max(0, count + delta);
            if (before == 0 && count > 0) { start = time; startedInProgress = first || time <= traceStart; }
            else if (before > 0 && count == 0) result.Add((start, time, startedInProgress, false));
        }
        if (count > 0) result.Add((start, Math.Max(traceEnd, start), startedInProgress, true));
        return result;
    }

    private static List<(long Start, long End, bool Before)> EngineRuns(IReadOnlyList<SignalTimeline> timelines, DriveCycleSettings settings,
        long traceEnd, CancellationToken cancellationToken)
    {
        if (timelines.Count == 0) return [];
        var raw = OnIntervals(timelines, settings.EngineRunningThreshold, long.MinValue, traceEnd, cancellationToken);
        var merged = new List<(long Start, long End, bool Before)>();
        // Before: the engine signal was already "running" at its first sample, so the run began before the trace
        // evidence (not only when the run start is at or before the first CAN frame).
        foreach (var (start, end, before, _) in raw)
        {
            if (merged.Count > 0 && start - merged[^1].End < settings.EngineMinOffNanoseconds)
                merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, end), merged[^1].Before);
            else merged.Add((start, end, before));
        }
        return merged;
    }

    private static List<(long Start, long End, bool Before, bool After)> SilenceSegments(IReadOnlyList<CanFrame> frames,
        long silence, CancellationToken cancellationToken)
    {
        var result = new List<(long, long, bool, bool)>();
        var start = frames[0].TimestampNanoseconds;
        for (var i = 1; i < frames.Count; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (frames[i].TimestampNanoseconds - frames[i - 1].TimestampNanoseconds < silence) continue;
            result.Add((start, frames[i - 1].TimestampNanoseconds, result.Count == 0, false));
            start = frames[i].TimestampNanoseconds;
        }
        result.Add((start, frames[^1].TimestampNanoseconds, result.Count == 0, true));
        return result;
    }

    private static int FirstAtOrAfter(IReadOnlyList<CanFrame> frames, long time)
    {
        int lo = 0, hi = frames.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (frames[mid].TimestampNanoseconds < time) lo = mid + 1; else hi = mid;
        }
        return lo < frames.Count ? lo : -1;
    }

    private static int LastAtOrBefore(IReadOnlyList<CanFrame> frames, long time)
    {
        int lo = 0, hi = frames.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (frames[mid].TimestampNanoseconds <= time) lo = mid + 1; else hi = mid;
        }
        return lo - 1;
    }
}
