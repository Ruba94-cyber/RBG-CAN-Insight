using System.Globalization;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis.FaultTests;

public enum TraceVerdict
{
    Pass,
    Fail,
    /// <summary>The recording covers the test, but the evidence does not allow a verdict.</summary>
    Inconclusive,
    /// <summary>The recording, the databases or the report do not contain what is needed.</summary>
    NotVerifiable
}

public enum VerdictComparison
{
    Same,
    Different,
    NotComparable
}

public sealed record FaultReactionResult(
    FaultTestRun Run, TraceVerdict Verdict, double? ReactionMs, double? RecoveryMs, int? FaultFrame, int? ReactionFrame, string Remark)
{
    public VerdictComparison Comparison =>
        Verdict is TraceVerdict.Pass or TraceVerdict.Fail && Run.BenchVerdict is "PASS" or "FAIL"
            ? (Verdict == TraceVerdict.Pass) == (Run.BenchVerdict == "PASS") ? VerdictComparison.Same : VerdictComparison.Different
            : VerdictComparison.NotComparable;
}

/// <summary>
/// Looks for the expected reaction of every test again, in the recorded frames instead of the panel of the test bench.
/// The report supplies only the times of the fault and the definition of the reaction; its verdict is never used as evidence.
/// </summary>
public sealed class FaultReactionVerifier
{
    /// <summary>The report has whole milliseconds, so a reaction this close to the limit cannot be judged.</summary>
    private const double ResolutionMs = 1;
    private const long Ms = 1_000_000;

    private readonly IReadOnlyList<CanFrame> _frames;
    private readonly IReadOnlyList<SignalTimeline> _timelines;
    private readonly (long Time, int Frame)[] _order;
    private readonly Lazy<List<Observation>> _dm1;
    private readonly Lazy<List<DtcAnswer>> _dtcs;

    private readonly record struct Observation(long Time, int Frame, (int Channel, byte Source) Ecu, IReadOnlyList<J1939Dtc> Dtcs);
    private readonly record struct DtcAnswer(long Asked, long Answered, int Frame, (int Channel, uint Id, bool Extended) Ecu, bool Kwp, IReadOnlyList<(int Code, byte Status)> Dtcs);
    private readonly record struct Outcome(TraceVerdict Verdict, double? ReactionMs, double? RecoveryMs, int? Frame, string Remark);
    /// <summary>The times of one test on the time base of the recording.</summary>
    private readonly record struct Window(long Start, long Fault, long Removed, FaultReactionDefinition What)
    {
        public long LimitEnd => Fault + What.LimitMs * Ms;
        public long SearchEnd => Math.Max(LimitEnd, Removed);
    }

    public FaultReactionVerifier(IReadOnlyList<CanFrame> frames, IReadOnlyList<SignalTimeline> timelines,
        Func<IReadOnlyList<DiagnosticTransaction>> transactions, CancellationToken cancellationToken = default)
    {
        _frames = frames;
        _timelines = timelines;
        _order = new (long, int)[frames.Count];
        var sorted = true;
        for (var i = 0; i < _order.Length; i++)
        {
            if ((i & 65535) == 0) cancellationToken.ThrowIfCancellationRequested();
            _order[i] = (frames[i].TimestampNanoseconds, i);
            sorted &= i == 0 || _order[i - 1].Time <= _order[i].Time;
        }
        if (!sorted) Array.Sort(_order);
        _dm1 = new(ReadDm1);
        _dtcs = new(() => ReadDtcs(transactions()));
    }

    /// <param name="offsetMs">Added to the times of the report when the recording does not count from the start of the measurement.</param>
    public IReadOnlyList<FaultReactionResult> Verify(FaultTestReport report, double offsetMs = 0, CancellationToken cancellationToken = default)
    {
        var results = new List<FaultReactionResult>(report.Runs.Count);
        foreach (var run in report.Runs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(Verify(run, (long)(offsetMs * Ms)));
        }
        return results;
    }

    private FaultReactionResult Verify(FaultTestRun run, long offset)
    {
        FaultReactionResult No(string why, int? frame = null) => new(run, TraceVerdict.NotVerifiable, null, null, frame, null, why);
        if (run.Definition is not { } what)
            return No("The report has no times. Use the RBG CANalyzer Suite 1.0.0-rc.5 or later.");
        if (run.FaultMs <= 0) return No("No frame was changed on the bench, so there is no fault to look at.");
        if (run.BenchVerdict == "ABORTED") return No("The test was aborted on the bench.");
        var w = new Window(run.StartMs * Ms + offset, run.FaultMs * Ms + offset, run.RemovedMs * Ms + offset, what);
        if (_order.Length == 0) return No("Open the recording of the test run first.");
        if (w.Fault < _order[0].Time || w.LimitEnd > _order[^1].Time && w.Removed > _order[^1].Time)
            return No("The recording does not cover this test. Check the recording and the time offset.");
        var faultFrame = _order[Math.Min(FirstAt(w.Fault), _order.Length - 1)].Frame;

        var o = what.Kind switch
        {
            FaultReactionKind.Signal => Signal(w),
            FaultReactionKind.MessageMissing => Missing(w),
            FaultReactionKind.Dm1 => Dm1(w),
            _ => Dtc(w)
        };
        // A missing reaction proves nothing when the recording stops before the limit.
        if (o is { Verdict: TraceVerdict.Fail, ReactionMs: null } && _order[^1].Time < w.LimitEnd)
            o = Open("The recording ends before the limit.");
        return new FaultReactionResult(run, o.Verdict, o.ReactionMs, o.RecoveryMs, faultFrame, o.Frame, o.Remark);
    }

    private int FirstAt(long time)
    {
        int low = 0, high = _order.Length;
        while (low < high)
        {
            var mid = (low + high) / 2;
            if (_order[mid].Time < time) low = mid + 1; else high = mid;
        }
        return low;
    }

    // ---- verdicts ----

    private static Outcome No(string why) => new(TraceVerdict.NotVerifiable, null, null, null, why);
    private static Outcome Open(string why, double? ms = null, int? frame = null) => new(TraceVerdict.Inconclusive, ms, null, frame, why);
    private static double Elapsed(long from, long to) => (to - from) / (double)Ms;

    /// <summary>Judges a reaction found at <paramref name="time"/>, then the recovery when the test asks for it.</summary>
    private Outcome Judge(Window w, long time, int frame, Func<(long Time, bool Observable)?> recovery)
    {
        var ms = Math.Max(0, Elapsed(w.Fault, time));
        if (ms > w.What.LimitMs + ResolutionMs) return new(TraceVerdict.Fail, ms, null, frame, "Reaction later than the limit.");
        if (ms > w.What.LimitMs) return Open("The reaction is within 1 ms of the limit; the report has whole milliseconds.", ms, frame);
        if (w.What.RecoveryLimitMs <= 0) return new(TraceVerdict.Pass, ms, null, frame, "Reaction within the limit.");
        var end = w.Removed + w.What.RecoveryLimitMs * Ms;
        if (recovery() is { } back)
        {
            if (!back.Observable) return Open("Reaction within the limit, but the recovery cannot be observed.", ms, frame);
            var heal = Math.Max(0, Elapsed(w.Removed, back.Time));
            return heal <= w.What.RecoveryLimitMs
                ? new(TraceVerdict.Pass, ms, heal, frame, "Reaction and recovery within the limits.")
                : heal <= w.What.RecoveryLimitMs + ResolutionMs
                    ? Open("The recovery is within 1 ms of the limit; the report has whole milliseconds.", ms, frame)
                    : new(TraceVerdict.Fail, ms, heal, frame, "Recovery later than the limit.");
        }
        return end > _order[^1].Time
            ? Open("Reaction within the limit; the recording ends before the recovery can be judged.", ms, frame)
            : new(TraceVerdict.Fail, ms, null, frame, "No recovery after the fault.");
    }

    /// <summary>One verdict for a reaction seen on several channels, for example through a bridge.</summary>
    private static Outcome Combine(List<Outcome> all)
    {
        var judged = all.Where(o => o.Verdict != TraceVerdict.NotVerifiable).ToArray();
        if (judged.Length == 0) return all[0];
        if (judged.Select(o => o.Verdict).Distinct().Count() > 1)
            return Open("The expected value differs between the channels or senders of the recording.");
        return judged.MinBy(o => o.ReactionMs ?? double.MaxValue);
    }

    // ---- signal value and missing message ----

    private List<SignalSample[]> Samples(Window w, bool wholeMessage = false)
    {
        // The suite stores at most 47 characters of a name.
        static bool Same(string stored, string name) =>
            string.Equals(stored, name, StringComparison.Ordinal) || stored.Length == 47 && name.StartsWith(stored, StringComparison.Ordinal);
        var end = Math.Max(w.SearchEnd, w.Removed + w.What.RecoveryLimitMs * Ms) + (w.What.GapMs + 1000) * Ms;
        var found = _timelines
            .Where(t => Same(w.What.Message, t.Message.Name) && (wholeMessage || Same(w.What.Signal, t.Signal.Name)))
            .Select(t => (Key: (t.Channel, t.SourceIdentifier), Samples: t.Samples.SkipWhile(s => s.TimestampNanoseconds < w.Start - (w.What.GapMs + 1000) * Ms)
                .TakeWhile(s => s.TimestampNanoseconds <= end).ToArray()))
            .Where(t => t.Samples.Length > 0)
            // A multiplexed signal is not in every frame, so a missing message is judged by all its signals.
            .GroupBy(t => t.Key).SelectMany(g => wholeMessage
                ? [g.SelectMany(t => t.Samples).DistinctBy(x => x.FrameIndex).OrderBy(x => x.TimestampNanoseconds).ToArray()]
                : g.Select(t => t.Samples)).ToList();
        // Frames sent by CANalyzer itself (bridge, simulation) are no reaction of the ECU when received ones exist.
        var received = found.Select(s => s.Where(x => !_frames[x.FrameIndex].Flags.HasFlag(CanFrameFlags.Transmit)).ToArray())
            .Where(s => s.Length > 0).ToList();
        return received.Count > 0 ? received : found;
    }

    private Outcome NoSamples(Window w) => _timelines.Any(t => t.Message.Name.StartsWith(w.What.Message, StringComparison.Ordinal))
        ? No($"{w.What.Message}.{w.What.Signal} was not recorded during this test.")
        : No($"{w.What.Message}.{w.What.Signal} is not decoded: load the DBC of the test.");

    private Outcome Signal(Window w)
    {
        if (!double.TryParse(w.What.Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var want))
            return No($"The expected value '{w.What.Value}' is not a number.");
        var groups = Samples(w);
        if (groups.Count == 0) return NoSamples(w);
        // Half a raw step of tolerance, as on the bench.
        var half = Math.Abs(_timelines.First(t => t.Signal.Name.StartsWith(w.What.Signal, StringComparison.Ordinal)
            && t.Message.Name.StartsWith(w.What.Message, StringComparison.Ordinal)).Signal.Factor) / 2 + 1e-9;
        bool Present(double v) => w.What.Operator switch
        {
            1 => Math.Abs(v - want) > half,
            2 => v > want + half,
            3 => v < want - half,
            _ => Math.Abs(v - want) <= half
        };
        return Combine(groups.ConvertAll(samples => SignalOf(w, samples, Present)));
    }

    private Outcome SignalOf(Window w, SignalSample[] samples, Func<double, bool> present)
    {
        var before = samples.Where(s => s.TimestampNanoseconds < w.Fault).ToArray();
        if (before.Length == 0) return No("The signal was not recorded before the fault.");
        if (present(before[^1].Value)) return Open("The reaction was already there before the fault.");
        var during = samples.Where(s => s.TimestampNanoseconds >= w.Fault && s.TimestampNanoseconds <= w.SearchEnd).ToArray();
        foreach (var s in during)
        {
            if (!present(s.Value)) continue;
            return Judge(w, s.TimestampNanoseconds, s.FrameIndex, () =>
            {
                var after = samples.Where(x => x.TimestampNanoseconds >= w.Removed).ToArray();
                foreach (var x in after) if (!present(x.Value)) return (x.TimestampNanoseconds, true);
                // Still present counts only when the signal was sent until the recovery limit.
                return after.Length == 0 || after[^1].TimestampNanoseconds < w.Removed + w.What.RecoveryLimitMs * Ms ? (0, false) : null;
            });
        }
        // No reaction: only a verdict when the signal kept arriving until the limit.
        var all = before.Concat(during).Select(s => s.TimestampNanoseconds).ToArray();
        var steps = all.Zip(all.Skip(1), (a, b) => b - a).Order().ToArray();
        var pause = Math.Max(200 * Ms, steps.Length == 0 ? 0 : steps[steps.Length / 2] * 3);
        if (during.Length == 0 || w.LimitEnd - during[^1].TimestampNanoseconds > pause)
            return Open("The signal stopped arriving before the limit.");
        return new(TraceVerdict.Fail, null, null, null, "No reaction within the limit.");
    }

    private Outcome Missing(Window w)
    {
        var groups = Samples(w, wholeMessage: true);
        if (groups.Count == 0) return NoSamples(w);
        return Combine(groups.ConvertAll(samples => MissingOf(w, samples)));
    }

    private Outcome MissingOf(Window w, SignalSample[] samples)
    {
        var gap = w.What.GapMs * Ms;
        var last = Array.FindLastIndex(samples, s => s.TimestampNanoseconds <= w.Fault);
        if (last < 0) return No("The message was not recorded before the fault.");
        if (w.Fault - samples[last].TimestampNanoseconds > gap) return Open("The message was already missing before the fault.");
        for (var i = last; i < samples.Length; i++)
        {
            var silent = samples[i].TimestampNanoseconds + gap;
            if (silent > w.SearchEnd) break;
            if (i + 1 < samples.Length ? samples[i + 1].TimestampNanoseconds <= silent : _order[^1].Time <= silent) continue;
            return Judge(w, silent, samples[i].FrameIndex, () =>
            {
                foreach (var s in samples) if (s.TimestampNanoseconds >= Math.Max(w.Removed, silent)) return (s.TimestampNanoseconds, true);
                return null;
            });
        }
        return new(TraceVerdict.Fail, null, null, null, "The message did not disappear within the limit.");
    }

    // ---- fault codes ----

    private List<Observation> ReadDm1()
    {
        const uint dm1 = 0xFECA;
        var list = new List<Observation>();
        for (var i = 0; i < _frames.Count; i++)
        {
            var f = _frames[i];
            if (!f.IsExtended || f.IsError || f.Flags.HasFlag(CanFrameFlags.Remote) || f.Flags.HasFlag(CanFrameFlags.Transmit)) continue;
            if (((f.Identifier >> 8) & 0x3FFFF) != dm1) continue;
            if (J1939DiagnosticDecoder.TryDecodeDm1(f.GetPayload(), out var m) && m is not null)
                list.Add(new(f.TimestampNanoseconds, i, (f.Channel, (byte)f.Identifier), m.Dtcs));
        }
        foreach (var t in J1939TransportAnalyzer.Reassemble(_frames))
        {
            if (t.Pgn != dm1 || t.Payload is null || _frames[t.FrameIndices[0]].Flags.HasFlag(CanFrameFlags.Transmit)) continue;
            if (J1939DiagnosticDecoder.TryDecodeDm1(t.Payload, out var m) && m is not null)
                list.Add(new(t.EndTimestampNanoseconds, t.FrameIndices[^1], (t.Channel, t.SourceAddress), m.Dtcs));
        }
        list.Sort((a, b) => a.Time.CompareTo(b.Time));
        return list;
    }

    private Outcome Dm1(Window w)
    {
        bool Has(Observation o) => w.What.Spn != 0 && o.Dtcs.Any(d => d.Spn == w.What.Spn && (w.What.Fmi > 31 || d.Fmi == w.What.Fmi));
        var seen = _dm1.Value;
        if (seen.Any(o => o.Time >= w.Start && o.Time < w.Fault && Has(o))) return Open("The fault code was already there before the fault.");
        var hit = seen.FindIndex(o => o.Time >= w.Fault && o.Time <= w.SearchEnd && Has(o));
        if (hit < 0) return new(TraceVerdict.Fail, null, null, null, seen.Any(o => o.Time >= w.Fault && o.Time <= w.LimitEnd)
            ? "DM1 was sent without the expected fault code." : "No DM1 was sent within the limit.");
        var first = seen[hit];
        return Judge(w, first.Time, first.Frame, () =>
        {
            var after = seen.Where(o => o.Ecu == first.Ecu && o.Time >= w.Removed).ToArray();
            if (after.Length == 0) return (0, false);
            foreach (var o in after) if (!Has(o)) return (o.Time, true);
            return null;
        });
    }

    private static List<DtcAnswer> ReadDtcs(IReadOnlyList<DiagnosticTransaction> transactions)
    {
        var list = new List<DtcAnswer>();
        foreach (var t in transactions)
        {
            if (t.Request?.Payload is not { Length: > 1 } request) continue;
            var kwp = request[0] == 0x18;
            if (!kwp && !(request[0] == 0x19 && (request[1] & 0x7F) == 0x02)) continue;
            // Read from the bytes, as the bench does: the decoder lists no DTCs for KWP2000.
            var response = t.Responses.LastOrDefault(r => r.IsComplete && r.Payload.Length >= (kwp ? 2 : 3) && r.Payload[0] == (kwp ? 0x58 : 0x59));
            if (response is null) continue;
            var dtcs = new List<(int, byte)>();
            var p = response.Payload;
            if (kwp) for (var i = 2; i + 2 < p.Length; i += 3) dtcs.Add((p[i] << 8 | p[i + 1], p[i + 2]));
            else for (var i = 3; i + 3 < p.Length; i += 4) dtcs.Add((p[i] << 16 | p[i + 1] << 8 | p[i + 2], p[i + 3]));
            list.Add(new(t.StartTimestampNanoseconds, response.EndTimestampNanoseconds, response.FrameIndices[^1], (response.Channel, response.Identifier, response.IsExtended), kwp, dtcs));
        }
        list.Sort((a, b) => a.Asked.CompareTo(b.Asked));
        return list;
    }

    private Outcome Dtc(Window w)
    {
        var digits = string.Concat(w.What.Dtc.Where(Uri.IsHexDigit));
        if (!int.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var want)) return No($"The expected DTC '{w.What.Dtc}' is not a number.");
        bool Has(DtcAnswer a) => a.Dtcs.Any(d => (d.Code == want || want <= 0xFFFF && !a.Kwp && d.Code >> 8 == want) &&
                                                 (a.Kwp || (d.Status & 1) != 0));
        // Each ECU on its own: the answer of another ECU says nothing about this DTC.
        var all = _dtcs.Value.GroupBy(a => a.Ecu).Select(g => DtcOf(w, g.ToArray(), Has)).ToList();
        if (all.Count == 0) return No("No DTC reading was recorded or recognised. For KWP2000 load the diagnostic description.");
        var seen = all.Where(o => o.Frame is not null).ToList();
        return Combine(seen.Count > 0 ? seen : all);
    }

    private Outcome DtcOf(Window w, DtcAnswer[] answers, Func<DtcAnswer, bool> Has)
    {
        var before = answers.LastOrDefault(a => a.Answered >= w.Start && a.Answered < w.Fault);
        if (before.Dtcs is null) return No("No DTC reading before the fault was recorded or recognised.");
        if (answers.Any(a => a.Answered >= w.Start && a.Answered < w.Fault && Has(a))) return Open("The DTC was already active before the fault.");
        // The DTC becomes active between the last reading without it and the first reading with it.
        var absent = before.Asked;
        foreach (var a in answers.Where(a => a.Answered >= w.Fault && a.Asked <= w.SearchEnd + 2000 * Ms))
        {
            if (Has(a))
            {
                var ms = Elapsed(w.Fault, a.Answered);
                if (ms > w.What.LimitMs && absent < w.LimitEnd)
                    return Open("The DTC was read too late to judge the limit.", ms, a.Frame);
                return Judge(w, a.Answered, a.Frame, () =>
                {
                    var after = answers.Where(x => x.Asked >= w.Removed).ToArray();
                    if (after.Length == 0) return (0, false);
                    foreach (var x in after) if (!Has(x)) return (x.Answered, true);
                    return null;
                });
            }
            if (a.Asked >= w.Fault) absent = a.Asked;
            if (absent >= w.LimitEnd) break;
        }
        return absent >= w.LimitEnd
            ? new(TraceVerdict.Fail, null, null, null, "The DTC did not become active within the limit.")
            : Open("There is no DTC reading after the limit.");
    }
}
