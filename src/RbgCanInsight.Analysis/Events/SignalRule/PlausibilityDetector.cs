using System.Globalization;
using System.Text.RegularExpressions;
using RbgCanInsight.Dbc;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis.Events;

/// <summary>
/// T4: signals that look implausible without any user-written rule: outside the DBC range or value table, J1939 error
/// or not-available state, frozen while the rest of the message changes, steps that are far outside the signal's own
/// rate statistics, sudden dropouts to zero / all ones and counters that never change. Decodes the loaded DBC
/// signals in one streaming pass (nothing is kept per sample), debounces every finding and caps events per signal.
/// Findings are screening hints about the data, never a diagnosis of the sensor. Required input:
/// <see cref="VehicleEventDatabases"/>; optional: <see cref="PlausibilitySettings"/>.
/// </summary>
[VehicleEventDetector(VehicleEventSlots.SignalPlausibility)]
public sealed partial class PlausibilityDetector : IVehicleEventDetector
{
    public const string OutOfRangeKind = "plausibility.out-of-range";
    public const string NotInTableKind = "plausibility.not-in-table";
    public const string J1939ErrorKind = "plausibility.j1939-error";
    public const string J1939NotAvailableKind = "plausibility.j1939-not-available";
    public const string StuckKind = "plausibility.frozen";
    public const string RateKind = "plausibility.rate-of-change";
    public const string DropoutKind = "plausibility.dropout";
    public const string StaticCounterKind = "plausibility.static-counter";

    [GeneratedRegex(@"counter|alive|rolling|msgcnt|_cnt$|cnt$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CounterName();

    private sealed class MessageState { public long Changes; }

    private sealed class SignalState
    {
        public DbcSignal Signal = null!;
        public string Message = "";
        public int Channel;
        public uint Id;
        public string Source = "";
        public MessageState Msg = null!;
        public bool Included;
        public bool IsCounter;
        public long Frames;
        public bool HasPrevious;
        public double Previous, PreviousRaw;
        public long PreviousTime;
        public int PreviousFrame;
        public bool EverChanged;
        public long Changes;
        public long LastChangeTime;
        public int LastChangeFrame;
        public long SiblingBaseline;
        public bool StuckReported;
        public bool OutActive;
        public long OutStartTime;
        public int OutStartFrame, OutLastFrame, OutCount;
        public double OutWorst;
        public J1939State J1939 = J1939State.Unknown;
        public HashSet<long>? TableMisses;
        public double Min = double.MaxValue, Max = double.MinValue;
        public readonly List<double> Rates = [];
        public int RateStride = 1, RateSeen, RateSinceStats, Refractory;
        public double RateMedian, RateScale = double.NaN;
        public int Emitted;
    }

    private enum J1939State { Unknown, Valid, NotAvailable, Error, Other }

    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var settings = context.Services.Get<PlausibilitySettings>() ?? new PlausibilitySettings();
        var databases = context.Services.Get<VehicleEventDatabases>()?.Databases ?? [];
        if (!settings.Enabled || !settings.IsValid || databases.Count == 0 || context.Frames.Count == 0) return [];

        var decoders = databases.Select(d => new DbcDecoder(d)).ToArray();
        var frames = context.Frames;
        var events = new List<VehicleEvent>();
        var signals = new Dictionary<(int, uint, bool, string), SignalState>();
        var messages = new Dictionary<(int, uint, bool), (DbcDecoder? Decoder, MessageState State)>();
        var total = 0;

        bool Add(SignalState s, VehicleEvent e)
        {
            if (s.Emitted >= settings.MaxEventsPerSignal || total >= settings.MaxEventsTotal) return false;
            s.Emitted++;
            total++;
            events.Add(e);
            return true;
        }

        for (var i = 0; i < frames.Count; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var f = frames[i];
            if (f.IsError || f.Flags.HasFlag(CanFrameFlags.Remote)) continue;
            var mkey = (f.Channel, f.Identifier, f.IsExtended);
            if (!messages.TryGetValue(mkey, out var entry))
            {
                var matches = decoders.Where(d => d.TryGetMessage(f.Channel, f.Identifier, f.IsExtended, out _)).Take(2).ToArray();
                entry = (matches.Length == 1 ? matches[0] : null, new MessageState());
                messages[mkey] = entry;
            }
            if (entry.Decoder is null) continue;
            var values = entry.Decoder.Decode(f);
            if (values.Count == 0 || !entry.Decoder.TryGetMessage(f, out var message)) continue;

            var changedHere = 0;
            foreach (var v in values)
            {
                var skey = (f.Channel, f.Identifier, f.IsExtended, v.Signal);
                if (!signals.TryGetValue(skey, out var s))
                {
                    var def = message.Signals.FirstOrDefault(x => x.Name == v.Signal);
                    if (def is null) continue;
                    s = new SignalState
                    {
                        Signal = def, Message = message.Name, Channel = f.Channel, Id = f.Identifier, Msg = entry.State,
                        Source = string.Create(CultureInfo.InvariantCulture, $"CAN {f.Channel + 1} ID 0x{f.Identifier:X} {message.Name}.{def.Name}"),
                        Included = settings.Includes(message.Name, def.Name), IsCounter = CounterName().IsMatch(def.Name)
                    };
                    signals[skey] = s;
                }
                if (!s.Included || !double.IsFinite(v.PhysicalValue)) continue;
                var changed = Step(s, v, i, f, settings, Add);
                if (changed) changedHere++;
            }
            entry.State.Changes += changedHere;
        }

        foreach (var s in signals.Values.OrderBy(x => x.Channel).ThenBy(x => x.Id).ThenBy(x => x.Signal.Name, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            FlushRange(s, settings, Add);
            if (settings.CheckStaticCounters && s.Included && s.IsCounter && s.Frames >= settings.StaticCounterMinFrames && !s.EverChanged)
                Add(s, new VehicleEvent(s.PreviousTime, StaticCounterKind, VehicleEventCategory.Plausibility, VehicleEventSeverity.Warning,
                    $"Counter-like signal {s.Message}.{s.Signal.Name} never changed in {s.Frames} frames (always {Num(s.Previous)}); the counter may be stuck or not running",
                    [s.PreviousFrame], s.Source));
        }
        return events;
    }

    // Returns true when the physical value changed against the previous sample of this signal.
    private static bool Step(SignalState s, SignalValue v, int index, CanFrame f, PlausibilitySettings settings,
        Func<SignalState, VehicleEvent, bool> add)
    {
        var t = f.TimestampNanoseconds;
        var value = v.PhysicalValue;
        s.Frames++;
        // A step from the highest to the lowest value seen so far is a counter / sawtooth wrap, not a fault.
        var wrapStep = s.HasPrevious && s.Previous >= s.Max && Math.Abs(value - s.Min) <= 1e-9;
        s.Min = Math.Min(s.Min, value);
        s.Max = Math.Max(s.Max, value);

        if (settings.CheckJ1939States && f.IsExtended) CheckJ1939(s, v, index, t, add);
        var j1939Special = f.IsExtended && s.J1939 is J1939State.NotAvailable or J1939State.Error;

        if (settings.CheckDbcRange && !j1939Special) TrackRange(s, value, index, t, settings, add);
        if (settings.CheckValueTable && s.Signal.ValueDescriptions is { Count: >= 2 } table && !j1939Special)
        {
            var raw = (long)Math.Round(v.RawValue);
            if (!table.ContainsKey(raw) && (s.TableMisses ??= []).Add(raw))
                add(s, new VehicleEvent(t, NotInTableKind, VehicleEventCategory.Plausibility, VehicleEventSeverity.Info,
                    string.Create(CultureInfo.InvariantCulture,
                        $"{s.Message}.{s.Signal.Name} has raw value {raw}, which is not in its DBC value table"),
                    [index], s.Source));
        }

        var changed = false;
        if (s.HasPrevious)
        {
            changed = value != s.Previous;
            var dtNs = t - s.PreviousTime;
            if (changed)
            {
                var skipSpecial = wrapStep || s.IsCounter;
                var emittedDropout = settings.CheckDropout && !j1939Special && !skipSpecial && s.Frames >= settings.RateWarmupSamples && CheckDropout(s, v, index, t, settings, add);
                if (settings.CheckRateOfChange && !j1939Special && !skipSpecial && dtNs > 0) CheckRate(s, value, dtNs, index, t, settings, add, emittedDropout);
                s.EverChanged = true;
                s.Changes++;
                s.LastChangeTime = t;
                s.LastChangeFrame = index;
                s.SiblingBaseline = s.Msg.Changes - s.Changes + 1;
                s.StuckReported = false;
            }
            else if (settings.CheckStuck && s.EverChanged && !s.StuckReported && t - s.LastChangeTime >= settings.StuckNanoseconds)
            {
                // Changes of the other signals of this message since this signal last changed.
                var sibling = s.Msg.Changes - s.Changes - s.SiblingBaseline;
                if (sibling >= settings.StuckMinSiblingChanges)
                {
                    s.StuckReported = true;
                    add(s, new VehicleEvent(t, StuckKind, VehicleEventCategory.Plausibility, VehicleEventSeverity.Warning,
                        string.Create(CultureInfo.InvariantCulture,
                            $"{s.Message}.{s.Signal.Name} frozen at {Num(value)} for {(t - s.LastChangeTime) / 1e9:0.#} s while other signals of the message changed {sibling} times"),
                        index == s.LastChangeFrame ? [index] : [index, s.LastChangeFrame], s.Source));
                }
            }
        }
        else
        {
            s.LastChangeTime = t;
            s.LastChangeFrame = index;
        }
        s.HasPrevious = true;
        s.Previous = value;
        s.PreviousRaw = v.RawValue;
        s.PreviousTime = t;
        s.PreviousFrame = index;
        return changed;
    }

    private static void TrackRange(SignalState s, double value, int index, long t, PlausibilitySettings settings,
        Func<SignalState, VehicleEvent, bool> add)
    {
        if (s.Signal.IsOutsideDeclaredRange(value))
        {
            if (!s.OutActive)
            {
                s.OutActive = true;
                s.OutStartTime = t;
                s.OutStartFrame = index;
                s.OutCount = 0;
                s.OutWorst = value;
            }
            s.OutCount++;
            s.OutLastFrame = index;
            if (Math.Abs(value - Mid(s.Signal)) > Math.Abs(s.OutWorst - Mid(s.Signal))) s.OutWorst = value;
        }
        else FlushRange(s, settings, add);
    }

    private static double Mid(DbcSignal d) => (d.Minimum + d.Maximum) / 2;

    private static void FlushRange(SignalState s, PlausibilitySettings settings, Func<SignalState, VehicleEvent, bool> add)
    {
        if (!s.OutActive) return;
        s.OutActive = false;
        add(s, new VehicleEvent(s.OutStartTime, OutOfRangeKind, VehicleEventCategory.Plausibility, VehicleEventSeverity.Warning,
            string.Create(CultureInfo.InvariantCulture,
                $"{s.Message}.{s.Signal.Name} outside the DBC range [{Num(s.Signal.Minimum)}, {Num(s.Signal.Maximum)}] {s.Signal.Unit}: {s.OutCount} sample(s), furthest {Num(s.OutWorst)}"),
            s.OutLastFrame == s.OutStartFrame ? [s.OutStartFrame] : [s.OutStartFrame, s.OutLastFrame], s.Source));
    }

    private static void CheckJ1939(SignalState s, SignalValue v, int index, long t, Func<SignalState, VehicleEvent, bool> add)
    {
        var bits = s.Signal.BitLength;
        if (s.Signal.IsSigned || bits is not (2 or 4 or 8 or 16) || v.RawValue < 0) { s.J1939 = J1939State.Other; return; }
        var state = J1939SignalDecoder.Classify((uint)v.RawValue, bits) switch
        {
            J1939ValueState.Valid => J1939State.Valid,
            J1939ValueState.NotAvailable => J1939State.NotAvailable,
            J1939ValueState.Error => J1939State.Error,
            _ => J1939State.Other
        };
        var previous = s.J1939;
        s.J1939 = state;
        if (state == J1939State.Error && previous != J1939State.Error)
            add(s, new VehicleEvent(t, J1939ErrorKind, VehicleEventCategory.Plausibility, VehicleEventSeverity.Warning,
                $"{s.Message}.{s.Signal.Name} reports the J1939 error indicator (raw 0x{(uint)v.RawValue:X})", [index], s.Source));
        else if (state == J1939State.NotAvailable && previous == J1939State.Valid)
            add(s, new VehicleEvent(t, J1939NotAvailableKind, VehicleEventCategory.Plausibility, VehicleEventSeverity.Info,
                $"{s.Message}.{s.Signal.Name} became not available (J1939 raw 0x{(uint)v.RawValue:X}) after valid values", [index], s.Source));
    }

    private static double RangeOf(SignalState s)
    {
        var declared = s.Signal.Maximum - s.Signal.Minimum;
        if (declared > 0) return declared;
        var observed = s.Max - s.Min;
        return observed > 0 ? observed : 0;
    }

    private static bool CheckDropout(SignalState s, SignalValue v, int index, long t, PlausibilitySettings settings,
        Func<SignalState, VehicleEvent, bool> add)
    {
        var range = RangeOf(s);
        if (range <= 0 || !s.HasPrevious) return false;
        var maxRaw = s.Signal.BitLength >= 53 ? double.MaxValue : Math.Pow(2, s.Signal.BitLength) - 1;
        string? target = null;
        if (v.RawValue == 0 && s.PreviousRaw != 0) target = "zero";
        else if (!s.Signal.IsSigned && v.RawValue == maxRaw && s.PreviousRaw != maxRaw && s.Signal.BitLength > 1) target = "all ones";
        if (target is null) return false;
        if (Math.Abs(v.PhysicalValue - s.Previous) < settings.DropoutMinFraction * range) return false;
        return add(s, new VehicleEvent(t, DropoutKind, VehicleEventCategory.Plausibility, VehicleEventSeverity.Warning,
            $"{s.Message}.{s.Signal.Name} dropped from {Num(s.Previous)} to {target} ({Num(v.PhysicalValue)}) in one step",
            [index, s.PreviousFrame], s.Source));
    }

    private static void CheckRate(SignalState s, double value, long dtNs, int index, long t, PlausibilitySettings settings,
        Func<SignalState, VehicleEvent, bool> add, bool alreadyReported)
    {
        var step = Math.Abs(value - s.Previous);
        var rate = step / (dtNs / 1e9);

        if (alreadyReported) return; // a dropout is reported once and must not shape the statistics
        if (s.Refractory > 0) s.Refractory--;
        else if ( s.Rates.Count >= settings.RateWarmupSamples && !double.IsNaN(s.RateScale) &&
                 rate > s.RateMedian + settings.RateMadFactor * s.RateScale && rate >= 5 * s.RateMedian && step >= settings.RateMinStepFraction * RangeOf(s))
        {
            s.Refractory = 3;
            add(s, new VehicleEvent(t, RateKind, VehicleEventCategory.Plausibility, VehicleEventSeverity.Warning,
                string.Create(CultureInfo.InvariantCulture,
                    $"{s.Message}.{s.Signal.Name} jumped from {Num(s.Previous)} to {Num(value)} {s.Signal.Unit} in {dtNs / 1e6:0.###} ms, far above its usual rate of change"),
                [index, s.PreviousFrame], s.Source));
            return; // an outlier must not shape the statistics
        }

        // Deterministic bounded sample: keep every RateStride-th rate, double the stride when the buffer is full.
        if (s.RateSeen++ % s.RateStride == 0)
        {
            if (s.Rates.Count >= 2048)
            {
                var kept = new List<double>(1024);
                for (var k = 0; k < s.Rates.Count; k += 2) kept.Add(s.Rates[k]);
                s.Rates.Clear();
                s.Rates.AddRange(kept);
                s.RateStride *= 2;
            }
            s.Rates.Add(rate);
        }
        if (s.Rates.Count >= settings.RateWarmupSamples && ++s.RateSinceStats >= 128 || s.Rates.Count == settings.RateWarmupSamples)
        {
            s.RateSinceStats = 0;
            var sorted = s.Rates.Order().ToArray();
            s.RateMedian = sorted[sorted.Length / 2];
            var deviations = sorted.Select(r => Math.Abs(r - s.RateMedian)).Order().ToArray();
            var mad = deviations[deviations.Length / 2] * 1.4826;
            // Quantised signals have a MAD of 0; keep a floor so ordinary steps are not outliers (rates are of changing steps only).
            s.RateScale = Math.Max(mad, Math.Max(0.5 * s.RateMedian, 1e-9));
        }
    }

    private static string Num(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
