using System.Globalization;
using RbgCanInsight.Dbc;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis.Events;

/// <summary>
/// T1: cycle-time violations per message and channel: late, early (burst), timeout (missing) and reappearance after
/// a timeout with the outage duration. The nominal cycle comes from the DBC (<c>GenMsgCycleTime</c>, optional
/// <c>GenMsgTimeout</c>) or, when enabled, is learned from the first frames of the message (inferred). A message with
/// no cycle (event-triggered) never produces an event. A dead message yields ONE timeout event and, if it comes back,
/// one reappearance event. Optional inputs: <see cref="VehicleEventDatabases"/>, <see cref="CycleTimingSettings"/>.
/// </summary>
[VehicleEventDetector(VehicleEventSlots.CycleTiming)]
public sealed class CycleTimeDetector : IVehicleEventDetector
{
    public const string LateKind = "timing.late";
    public const string EarlyKind = "timing.early-burst";
    public const string TimeoutKind = "timing.timeout";
    public const string ReappearKind = "timing.reappeared";

    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Analyze(context, cancellationToken).Events;
    }

    /// <summary>The events plus per-message counters.</summary>
    public static CycleTimingReport Analyze(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var settings = context.Services.Get<CycleTimingSettings>() ?? new CycleTimingSettings();
        if (!settings.Enabled || !settings.IsValid || context.Frames.Count == 0) return CycleTimingReport.Empty;
        var databases = context.Services.Get<VehicleEventDatabases>()?.Databases ?? [];
        if (databases.Count == 0 && !settings.LearnPeriods) return CycleTimingReport.Empty;
        return Run(context.Frames, databases, settings, cancellationToken);
    }

    /// <summary>Learned period (nanoseconds) of an interval list, or null when it is not periodic enough.
    /// Shared with tests; uses the median so one outlier does not move the period.</summary>
    public static long? LearnPeriod(IReadOnlyList<long> intervals, double maxCoefficientOfVariation)
    {
        if (intervals.Count == 0 || intervals.Any(i => i <= 0)) return null;
        var mean = intervals.Average(i => (double)i);
        var variance = intervals.Sum(i => (i - mean) * (i - mean)) / intervals.Count;
        if (Math.Sqrt(variance) / mean > maxCoefficientOfVariation) return null;
        var sorted = intervals.Order().ToArray();
        return sorted[sorted.Length / 2];
    }

    private readonly record struct Key(int Channel, uint Identifier, bool Extended);

    private sealed class State
    {
        public string Name = "";
        public long CycleNs;          // 0 while undecided (learning) or non-periodic
        public long TimeoutNs;
        public bool Learned;
        public bool Decided;          // false: still collecting learning intervals
        public bool NonPeriodic;
        public List<long>? Learning;
        public long PreviousTime = long.MinValue;
        public int PreviousIndex = -1;
        public bool TimedOut;
        public int EarlyRun;
        public int EarlyRunStart = -1;
        public bool EarlyReported;
        public long Frames;
        public int Late, EarlyBursts, Timeouts, Suppressed, Emitted;
        public long LongestOutage;
    }

    private static CycleTimingReport Run(IReadOnlyList<CanFrame> frames, IReadOnlyList<DbcDatabase> databases,
        CycleTimingSettings settings, CancellationToken cancellationToken)
    {
        var decoders = settings.UseDbcCycleTimes ? databases.Select(d => new DbcDecoder(d)).ToArray() : [];
        var states = new Dictionary<Key, State>();
        var channelEnd = new Dictionary<int, long>();
        var events = new List<VehicleEvent>();

        for (var i = 0; i < frames.Count; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            var frame = frames[i];
            if (frame.IsError || frame.Flags.HasFlag(CanFrameFlags.Remote)) continue;
            channelEnd[frame.Channel] = channelEnd.TryGetValue(frame.Channel, out var end)
                ? Math.Max(end, frame.TimestampNanoseconds) : frame.TimestampNanoseconds;

            var key = new Key(frame.Channel, frame.Identifier, frame.IsExtended);
            if (!states.TryGetValue(key, out var state))
            {
                state = Resolve(key, decoders, settings);
                states[key] = state;
            }
            if (state.NonPeriodic) continue;
            state.Frames++;
            Step(state, key, i, frame.TimestampNanoseconds, settings, events);
        }

        foreach (var (key, state) in states.OrderBy(p => p.Key.Channel).ThenBy(p => p.Key.Identifier).ThenBy(p => p.Key.Extended))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (state.NonPeriodic || state.CycleNs <= 0 || state.TimedOut || state.PreviousIndex < 0) continue;
            var silence = channelEnd[key.Channel] - state.PreviousTime;
            if (silence < state.TimeoutNs) continue;
            // The last frame of this message is followed by traffic on the channel but never by this message again.
            state.Timeouts++;
            state.LongestOutage = Math.Max(state.LongestOutage, silence);
            Emit(state, events, new VehicleEvent(state.PreviousTime + state.TimeoutNs, TimeoutKind,
                VehicleEventCategory.BusState, VehicleEventSeverity.Error,
                $"Message {Label(key, state)} timed out: no frame for {Ms(silence)} until the end of the channel's data " +
                $"(timeout {Ms(state.TimeoutNs)}, cycle {Ms(state.CycleNs)}{LearnedNote(state)}); it never reappeared in this trace",
                [state.PreviousIndex], Source(key), Confidence(state)), settings);
        }

        var counters = states.Where(p => !p.Value.NonPeriodic && p.Value.CycleNs > 0)
            .OrderBy(p => p.Key.Channel).ThenBy(p => p.Key.Identifier).ThenBy(p => p.Key.Extended)
            .Select(p => new CycleTimingCounters(p.Key.Channel, p.Key.Identifier, p.Key.Extended, p.Value.Name,
                p.Value.CycleNs / 1e6, p.Value.Learned, p.Value.Frames, p.Value.Late, p.Value.EarlyBursts,
                p.Value.Timeouts, p.Value.LongestOutage / 1e6, p.Value.Suppressed)).ToArray();
        return new CycleTimingReport(events, counters);
    }

    private static State Resolve(Key key, DbcDecoder[] decoders, CycleTimingSettings settings)
    {
        var state = new State();
        var matches = new List<DbcMessage>(2);
        foreach (var decoder in decoders)
            if (decoder.TryGetMessage(key.Channel, key.Identifier, key.Extended, out var message)) matches.Add(message);

        // Several databases claiming the same identifier have no unique timing identity: stay silent.
        if (matches.Count > 1) { state.NonPeriodic = true; return state; }
        if (matches.Count == 1)
        {
            state.Name = matches[0].Name;
            if (matches[0].NominalCycleTimeMilliseconds is > 0 and var cycleMs)
            {
                state.CycleNs = (long)cycleMs * 1_000_000L;
                state.TimeoutNs = TimeoutOf(state.CycleNs, matches[0], settings);
                state.Decided = true;
                return state;
            }
        }
        if (settings.LearnPeriods) state.Learning = new List<long>(settings.LearnIntervalCount);
        else state.NonPeriodic = true;
        return state;
    }

    private static long TimeoutOf(long cycleNs, DbcMessage? message, CycleTimingSettings settings)
    {
        var byFactor = (long)Math.Ceiling(cycleNs * settings.TimeoutFactor);
        var declared = message?.SourceAttributes.FirstOrDefault(a => a.Name == "GenMsgTimeout")?.RawValue;
        if (declared is not null && double.TryParse(declared.Trim('"', ' '), NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) &&
            double.IsFinite(ms) && ms > 0)
            byFactor = (long)Math.Ceiling(ms * 1_000_000d);
        // A timeout can never be shorter than the late limit, or every late frame would also be a timeout.
        return Math.Max(byFactor, (long)Math.Ceiling(cycleNs * (1 + settings.Tolerance)) + 1);
    }

    private static void Step(State s, Key key, int index, long time, CycleTimingSettings settings, List<VehicleEvent> events)
    {
        if (s.PreviousIndex < 0 || time < s.PreviousTime)
        {
            // First frame, or a timestamp that goes backwards: restart the local timing without guessing a gap.
            s.PreviousTime = time;
            s.PreviousIndex = index;
            return;
        }
        var interval = time - s.PreviousTime;
        var prevIndex = s.PreviousIndex;
        s.PreviousTime = time;
        s.PreviousIndex = index;

        if (!s.Decided)
        {
            s.Learning!.Add(interval);
            if (s.Learning.Count < settings.LearnIntervalCount) return;
            var period = LearnPeriod(s.Learning, settings.LearnMaxCoefficientOfVariation);
            s.Learning = null;
            if (period is not > 0) { s.NonPeriodic = true; return; }
            s.Decided = true;
            s.Learned = true;
            s.CycleNs = period.Value;
            s.TimeoutNs = TimeoutOf(s.CycleNs, null, settings);
            return;
        }

        if (interval >= s.TimeoutNs)
        {
            s.Timeouts++;
            s.LongestOutage = Math.Max(s.LongestOutage, interval);
            s.EarlyRun = 0; s.EarlyReported = false;
            Emit(s, events, new VehicleEvent(time - interval + s.TimeoutNs, TimeoutKind, VehicleEventCategory.BusState,
                VehicleEventSeverity.Error,
                $"Message {Label(key, s)} timed out: no frame for {Ms(s.TimeoutNs)} (cycle {Ms(s.CycleNs)}{LearnedNote(s)})",
                [prevIndex], Source(key), Confidence(s)), settings);
            Emit(s, events, new VehicleEvent(time, ReappearKind, VehicleEventCategory.BusState, VehicleEventSeverity.Info,
                $"Message {Label(key, s)} reappeared after {Ms(interval)} without a frame (cycle {Ms(s.CycleNs)}{LearnedNote(s)})",
                [index, prevIndex], Source(key), Confidence(s)), settings);
            return;
        }

        var late = s.CycleNs * (1 + settings.Tolerance);
        var early = s.CycleNs * (1 - settings.Tolerance);
        if (interval > late)
        {
            s.Late++;
            s.EarlyRun = 0; s.EarlyReported = false;
            Emit(s, events, new VehicleEvent(time, LateKind, VehicleEventCategory.BusState, VehicleEventSeverity.Warning,
                $"Message {Label(key, s)} late: {Ms(interval)} since the previous frame, cycle {Ms(s.CycleNs)}{LearnedNote(s)} " +
                $"({interval / (double)s.CycleNs:F2} x cycle)",
                [index, prevIndex], Source(key), Confidence(s)), settings);
        }
        else if (interval < early && settings.ReportEarly)
        {
            if (s.EarlyRun == 0) s.EarlyRunStart = prevIndex;
            s.EarlyRun++;
            if (s.EarlyRun >= settings.EarlyBurstMinIntervals && !s.EarlyReported)
            {
                s.EarlyReported = true;
                s.EarlyBursts++;
                Emit(s, events, new VehicleEvent(time, EarlyKind, VehicleEventCategory.BusState, VehicleEventSeverity.Info,
                    $"Message {Label(key, s)} sent early: {s.EarlyRun} consecutive intervals shorter than {Ms((long)early)} " +
                    $"(cycle {Ms(s.CycleNs)}{LearnedNote(s)}); may be legitimate event-triggered traffic",
                    [index, s.EarlyRunStart], Source(key), Confidence(s)), settings);
            }
        }
        else
        {
            s.EarlyRun = 0; s.EarlyReported = false;
        }
    }

    private static void Emit(State s, List<VehicleEvent> events, VehicleEvent e, CycleTimingSettings settings)
    {
        if (s.Emitted >= settings.MaxEventsPerMessage) { s.Suppressed++; return; }
        events.Add(e);
        s.Emitted++;
    }

    private static VehicleEventConfidence Confidence(State s) =>
        s.Learned ? VehicleEventConfidence.Inferred : VehicleEventConfidence.Observed;

    private static string LearnedNote(State s) => s.Learned ? ", period inferred from the first frames, not from a DBC" : "";

    private static string Source(Key key) => string.Create(CultureInfo.InvariantCulture, $"CAN {key.Channel + 1} ID 0x{key.Identifier:X}");

    private static string Label(Key key, State s) => string.IsNullOrEmpty(s.Name)
        ? string.Create(CultureInfo.InvariantCulture, $"0x{key.Identifier:X} on CAN {key.Channel + 1}")
        : string.Create(CultureInfo.InvariantCulture, $"{s.Name} (0x{key.Identifier:X}) on CAN {key.Channel + 1}");

    private static string Ms(long nanoseconds) => string.Create(CultureInfo.InvariantCulture, $"{nanoseconds / 1e6:0.###} ms");
}
