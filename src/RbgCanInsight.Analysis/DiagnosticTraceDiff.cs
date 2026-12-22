using System.Globalization;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis;

public enum DiagnosticDiffKind
{
    RequestOnlyInBaseline,
    RequestOnlyInCandidate,
    CountChanged,
    OutcomeChanged,
    NewNegativeResponse,
    NegativeResponseGone,
    MissingResponses,
    ResponseValueChanged,
    TimingChanged,
    StartTimeShifted
}

/// <summary>One aligned difference between two traces for the same diagnostic request.</summary>
public sealed record DiagnosticDiffFinding(
    DiagnosticDiffKind Kind,
    RegressionSeverity Severity,
    string Ecu,
    string Request,
    string Summary,
    string Baseline,
    string Candidate,
    IReadOnlyList<int> BaselineFrames,
    IReadOnlyList<int> CandidateFrames);

public sealed record DiagnosticDiffOptions(
    double TimingToleranceRatio = 0.25,
    double MinTimingDeltaMilliseconds = 5,
    int MaxFramesPerFinding = 10,
    TraceAlignmentResult? Alignment = null,
    double MinStartShiftMilliseconds = 100);

/// <summary>
/// X4: aligns the diagnostic conversations of a baseline and a candidate trace by ECU and request (service plus
/// identifier) and reports what changed: requests that appeared or vanished, new or vanished NRCs, answers that went
/// missing, DID values that changed (symbolically, through <see cref="DiagnosticSymbolicDecoder"/>) and response-time
/// shifts. Describes differences only; never claims a cause. Pure and deterministic.
/// </summary>
public static class DiagnosticTraceDiff
{
    public static IReadOnlyList<DiagnosticDiffFinding> Compare(
        IReadOnlyList<DiagnosticTransaction> baseline,
        IReadOnlyList<DiagnosticTransaction> candidate,
        IReadOnlyList<DidCatalog>? catalogs = null,
        DiagnosticDiffOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(candidate);
        options ??= new DiagnosticDiffOptions();
        catalogs ??= [];
        var left = Group(baseline);
        var right = Group(candidate);
        var findings = new List<DiagnosticDiffFinding>();

        foreach (var key in left.Keys.Union(right.Keys).OrderBy(k => k.Ecu, StringComparer.Ordinal)
                     .ThenBy(k => k.Request, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var hasLeft = left.TryGetValue(key, out var a);
            var hasRight = right.TryGetValue(key, out var b);
            if (hasLeft && !hasRight)
            {
                findings.Add(new(DiagnosticDiffKind.RequestOnlyInBaseline, RegressionSeverity.Warning, key.Ecu, key.Request,
                    "Request is missing from the candidate trace", Times(a!.Count), "0 requests", Frames(a, options), []));
                continue;
            }
            if (!hasLeft)
            {
                findings.Add(new(DiagnosticDiffKind.RequestOnlyInCandidate, RegressionSeverity.Warning, key.Ecu, key.Request,
                    "Request appears only in the candidate trace", "0 requests", Times(b!.Count), [], Frames(b, options)));
                continue;
            }
            CompareGroup(key, a!, b!, catalogs, options, findings);
        }
        return findings.OrderByDescending(f => f.Severity).ThenBy(f => f.Ecu, StringComparer.Ordinal)
            .ThenBy(f => f.Request, StringComparer.Ordinal).ThenBy(f => f.Kind).ToArray();
    }

    /// <summary>Maps diagnostic differences to the generic regression finding shape.</summary>
    public static IReadOnlyList<RegressionFinding> ToRegressionFindings(IEnumerable<DiagnosticDiffFinding> findings) =>
        findings.Select(f => new RegressionFinding(f.Severity, "Diagnostics", $"{f.Ecu} {f.Request}", f.Summary, f.Baseline, f.Candidate))
            .ToArray();

    private static void CompareGroup(
        (string Ecu, string Request) key, List<DiagnosticTransaction> a, List<DiagnosticTransaction> b,
        IReadOnlyList<DidCatalog> catalogs, DiagnosticDiffOptions options, List<DiagnosticDiffFinding> findings)
    {
        var fa = Frames(a, options);
        var fb = Frames(b, options);
        void Add(DiagnosticDiffKind kind, RegressionSeverity severity, string summary, string left, string right) =>
            findings.Add(new(kind, severity, key.Ecu, key.Request, summary, left, right, fa, fb));

        if (a.Count != b.Count)
            Add(DiagnosticDiffKind.CountChanged, RegressionSeverity.Info, "Number of requests changed", Times(a.Count), Times(b.Count));

        var nrcA = NrcCounts(a);
        var nrcB = NrcCounts(b);
        foreach (var nrc in nrcB.Keys.Where(n => !nrcA.ContainsKey(n)).Order())
            Add(DiagnosticDiffKind.NewNegativeResponse, RegressionSeverity.Warning,
                $"New negative response {Nrc(nrc)}", "none", $"{Nrc(nrc)} x{nrcB[nrc]}");
        foreach (var nrc in nrcA.Keys.Where(n => !nrcB.ContainsKey(n)).Order())
            Add(DiagnosticDiffKind.NegativeResponseGone, RegressionSeverity.Info,
                $"Negative response {Nrc(nrc)} no longer occurs", $"{Nrc(nrc)} x{nrcA[nrc]}", "none");

        var missA = a.Count(t => t.Outcome == DiagnosticOutcome.NoResponse);
        var missB = b.Count(t => t.Outcome == DiagnosticOutcome.NoResponse);
        if (missB > missA)
            Add(DiagnosticDiffKind.MissingResponses, RegressionSeverity.Warning, "More requests without a response",
                $"{missA} unanswered", $"{missB} unanswered");

        var posA = a.Count(t => t.Outcome == DiagnosticOutcome.Positive);
        var posB = b.Count(t => t.Outcome == DiagnosticOutcome.Positive);
        if (posA > 0 && posB == 0 && missB == 0 && nrcB.Count == 0)
            Add(DiagnosticDiffKind.OutcomeChanged, RegressionSeverity.Warning, "Positive responses are gone",
                $"{posA} positive", $"0 positive ({string.Join(", ", b.Select(t => t.Outcome).Distinct().Order())})");
        else if (posA == 0 && posB > 0)
            Add(DiagnosticDiffKind.OutcomeChanged, RegressionSeverity.Info, "Request is now answered positively",
                "0 positive", $"{posB} positive");

        var valuesA = DistinctResponses(a, catalogs);
        var valuesB = DistinctResponses(b, catalogs);
        var onlyA = valuesA.Keys.Where(v => !valuesB.ContainsKey(v)).Order(StringComparer.Ordinal).ToArray();
        var onlyB = valuesB.Keys.Where(v => !valuesA.ContainsKey(v)).Order(StringComparer.Ordinal).ToArray();
        if (onlyA.Length > 0 && onlyB.Length > 0 || (valuesA.Count > 0 && valuesB.Count > 0 && (onlyA.Length > 0 || onlyB.Length > 0)))
            Add(DiagnosticDiffKind.ResponseValueChanged, RegressionSeverity.Warning, "Response content changed",
                Join(onlyA, valuesA.Count), Join(onlyB, valuesB.Count));

        var drift = options.Alignment;
        var ta = MedianMs(a);
        var tb = MedianMs(b);
        if (drift is not null && tb is { } rawB) tb = drift.ScaleDuration(rawB);

        if (drift is not null && a.Count > 0 && b.Count > 0)
        {
            var shift = (drift.ToBaseline(b[0].StartTimestampNanoseconds) - a[0].StartTimestampNanoseconds) / 1e6;
            if (Math.Abs(shift) >= options.MinStartShiftMilliseconds)
                Add(DiagnosticDiffKind.StartTimeShifted, drift.LowConfidence ? RegressionSeverity.Info : RegressionSeverity.Warning,
                    $"First request occurs {Math.Abs(shift).ToString("F1", CultureInfo.InvariantCulture)} ms {(shift > 0 ? "later" : "earlier")} on the aligned time axis",
                    "t0", $"{(shift > 0 ? "+" : "-")}{Math.Abs(shift).ToString("F1", CultureInfo.InvariantCulture)} ms");
        }
        if (ta is { } ma && tb is { } mb)
        {
            var delta = mb - ma;
            if (Math.Abs(delta) >= options.MinTimingDeltaMilliseconds &&
                Math.Abs(delta) > ma * options.TimingToleranceRatio)
                Add(DiagnosticDiffKind.TimingChanged, RegressionSeverity.Warning,
                    $"Median response time {(delta > 0 ? "increased" : "decreased")} by {Math.Abs(delta).ToString("F1", CultureInfo.InvariantCulture)} ms",
                    Ms(ma), Ms(mb));
        }
    }

    private static string Join(string[] values, int total) =>
        values.Length == 0 ? $"unchanged ({total} distinct)" : string.Join(" | ", values.Take(3)) + (values.Length > 3 ? $" (+{values.Length - 3})" : "");

    private static Dictionary<string, int> DistinctResponses(List<DiagnosticTransaction> items, IReadOnlyList<DidCatalog> catalogs)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var t in items.Where(t => t.Outcome == DiagnosticOutcome.Positive))
        {
            var message = DiagnosticSymbolicDecoder.Decode(t, catalogs);
            var payload = t.Responses.LastOrDefault(r => r.Payload.Length > 0 && r.Payload[0] != 0x7F)?.Payload ?? [];
            var text = message.Parameters.Count > 0
                ? string.Join("; ", message.Parameters.Select(p => p.Text))
                : string.IsNullOrWhiteSpace(message.Response) ? Convert.ToHexString(payload) : message.Response;
            map[text] = map.GetValueOrDefault(text) + 1;
        }
        return map;
    }

    private static double? MedianMs(List<DiagnosticTransaction> items)
    {
        var times = items.Where(t => t.Outcome == DiagnosticOutcome.Positive && t.ResponseTimeMilliseconds is not null)
            .Select(t => t.ResponseTimeMilliseconds!.Value).Order().ToArray();
        if (times.Length == 0) return null;
        return times.Length % 2 == 1 ? times[times.Length / 2] : (times[times.Length / 2 - 1] + times[times.Length / 2]) / 2;
    }

    private static Dictionary<byte, int> NrcCounts(List<DiagnosticTransaction> items)
    {
        var map = new Dictionary<byte, int>();
        foreach (var t in items.Where(t => t.Outcome == DiagnosticOutcome.Negative && t.Decoded.NegativeResponseCode is not null))
            map[t.Decoded.NegativeResponseCode!.Value] = map.GetValueOrDefault(t.Decoded.NegativeResponseCode.Value) + 1;
        return map;
    }

    private static string Nrc(byte nrc) => $"0x{nrc:X2} ({UdsServiceDecoder.NrcName(nrc)})";
    private static string Times(int n) => n == 1 ? "1 request" : $"{n} requests";
    private static string Ms(double v) => v.ToString("F1", CultureInfo.InvariantCulture) + " ms";

    private static IReadOnlyList<int> Frames(List<DiagnosticTransaction> items, DiagnosticDiffOptions options) =>
        items.SelectMany(t => t.FrameIndices).Distinct().Order().Take(options.MaxFramesPerFinding).ToArray();

    private static Dictionary<(string Ecu, string Request), List<DiagnosticTransaction>> Group(IReadOnlyList<DiagnosticTransaction> items)
    {
        var map = new Dictionary<(string, string), List<DiagnosticTransaction>>();
        foreach (var t in items.OrderBy(t => t.StartTimestampNanoseconds).ThenBy(t => t.Sequence))
        {
            if (t.Request is not { Payload.Length: > 0 } request) continue;
            var key = (t.Endpoint.Ecu, RequestKey(request.Payload));
            if (!map.TryGetValue(key, out var list)) map[key] = list = [];
            list.Add(t);
        }
        return map;
    }

    /// <summary>Request identity: service plus identifier (DID list, routine id) or sub-function.</summary>
    public static string RequestKey(byte[] payload)
    {
        var sid = payload[0];
        string Hex(int from, int count) => Convert.ToHexString(payload.AsSpan(from, Math.Min(count, Math.Max(0, payload.Length - from))));
        return sid switch
        {
            0x22 => $"22 {Hex(1, payload.Length)}",
            0x2E or 0x2F => $"{sid:X2} {Hex(1, 2)}",
            0x31 => $"31 {Hex(1, 3)}",
            0x10 or 0x11 or 0x19 or 0x27 or 0x28 or 0x3E or 0x85 => $"{sid:X2} {Hex(1, 1)}".TrimEnd(),
            _ => $"{sid:X2}"
        };
    }
}
