using System.Globalization;

namespace RbgCanInsight.Diagnostics;

/// <summary>ISO 14229-2 / 15765-2 default timing references used as documentation values by the UDS analyzers.
/// Measured judgement of response times stays in <see cref="DiagnosticTimingAnalyzer"/> (TIM-0xx).</summary>
public static class UdsTimingReferences
{
    public const double P2ServerMaxMilliseconds = 50;
    public const double P2StarServerMaxMilliseconds = 5000;
    public const double S3ServerMilliseconds = 5000;
    public const double NBsMilliseconds = 1000;
    public const double NCrMilliseconds = 1000;
}

/// <summary>Documented conformance rule. IDs are stable (CNF-0xx) so reports and CI can reference them.</summary>
public sealed record UdsConformanceRule(
    string Id, string Title, DiagnosticTimingSeverity DefaultSeverity, string Description);

/// <summary>One conformance observation. Every finding names the frames that prove it.</summary>
public sealed record UdsConformanceFinding(
    UdsConformanceRule Rule,
    DiagnosticTimingSeverity Severity,
    string Ecu,
    byte ServiceId,
    string Message,
    long TimestampNanoseconds,
    IReadOnlyList<int> FrameIndices,
    int? TransactionSequence)
{
    public string RuleId => Rule.Id;
}

/// <summary>
/// Checks request/response pairs against the structural rules of ISO 14229-1: which NRC may answer which service,
/// SID and sub-function echo, plausible lengths, concurrent requests while a response is pending, and the address
/// of answers to functional requests. Only what the recorded bytes show is judged; a missing answer is never a
/// conformance finding here (see the timing analyzer for that).
/// </summary>
public static class UdsConformanceChecker
{
    public static readonly UdsConformanceRule NrcNotAllowed = new("CNF-001", "NRC not allowed for this service",
        DiagnosticTimingSeverity.Warning,
        "The negative response code is defined by ISO 14229-1 but is not listed for the requested service.");
    public static readonly UdsConformanceRule NrcReserved = new("CNF-002", "Reserved NRC",
        DiagnosticTimingSeverity.Warning,
        "The negative response code has no meaning assigned by ISO 14229-1 (reserved range).");
    public static readonly UdsConformanceRule SidMismatch = new("CNF-003", "Response SID does not match the request",
        DiagnosticTimingSeverity.Error,
        "A positive response must carry request SID + 0x40; a negative response must name the requested SID.");
    public static readonly UdsConformanceRule SubFunctionMismatch = new("CNF-004", "Sub-function echo mismatch",
        DiagnosticTimingSeverity.Error,
        "The positive response must echo the request sub-function (bit 7, suppressPosRspMsgIndication, excluded).");
    public static readonly UdsConformanceRule ResponseLength = new("CNF-005", "Impossible positive response length",
        DiagnosticTimingSeverity.Warning,
        "The positive response is shorter (or longer) than the service format allows.");
    public static readonly UdsConformanceRule NegativeLength = new("CNF-006", "Negative response length is not 3",
        DiagnosticTimingSeverity.Warning,
        "A negative response consists of exactly 0x7F, the service id and the NRC.");
    public static readonly UdsConformanceRule MalformedRequestAccepted = new("CNF-007",
        "Malformed request answered positively", DiagnosticTimingSeverity.Warning,
        "The request length violates the service format, yet the ECU answered positively instead of NRC 0x13.");
    public static readonly UdsConformanceRule RequestWhilePending = new("CNF-008",
        "Request sent while a response was pending", DiagnosticTimingSeverity.Warning,
        "The tester sent a new request to the same ECU after NRC 0x78 and before the final response.");
    public static readonly UdsConformanceRule FunctionalAnswerAddress = new("CNF-009",
        "Functional request answered on a wrong identifier", DiagnosticTimingSeverity.Warning,
        "Answers to a functional request must come from the ECU's own response identifier, not from the request identifier.");
    public static readonly UdsConformanceRule ResponseBeforeRequest = new("CNF-010",
        "Response timestamp precedes the request", DiagnosticTimingSeverity.Information,
        "A response was logged before its request finished; logger timestamps or pairing may be unreliable.");

    public static readonly IReadOnlyList<UdsConformanceRule> Rules =
    [
        NrcNotAllowed, NrcReserved, SidMismatch, SubFunctionMismatch, ResponseLength, NegativeLength,
        MalformedRequestAccepted, RequestWhilePending, FunctionalAnswerAddress, ResponseBeforeRequest
    ];

    public static IReadOnlyList<UdsConformanceFinding> Check(
        IReadOnlyList<DiagnosticTransaction> transactions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        var findings = new List<UdsConformanceFinding>();
        var index = 0;
        foreach (var transaction in transactions)
        {
            if ((index++ & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (transaction.Request is not { Payload.Length: > 0 } request || transaction.Responses.Count == 0)
                continue;
            CheckPair(transaction, request, findings);
        }
        CheckRequestWhilePending(transactions, findings, cancellationToken);
        return findings
            .OrderBy(f => f.TimestampNanoseconds).ThenBy(f => f.RuleId, StringComparer.Ordinal)
            .ThenBy(f => f.TransactionSequence ?? 0).ToArray();
    }

    private static void CheckPair(DiagnosticTransaction t, IsoTpMessage request, List<UdsConformanceFinding> findings)
    {
        var req = request.Payload;
        var sid = req[0];
        var ecu = t.Endpoint.Ecu;
        void Add(UdsConformanceRule rule, string message, long time) =>
            findings.Add(new UdsConformanceFinding(rule, rule.DefaultSeverity, ecu, sid, message, time,
                t.FrameIndices, t.Sequence));

        var anyPositive = false;
        foreach (var response in t.Responses)
        {
            var resp = response.Payload;
            if (resp.Length == 0) continue;
            var time = response.EndTimestampNanoseconds;
            if (response.StartTimestampNanoseconds < request.EndTimestampNanoseconds)
                Add(ResponseBeforeRequest, Fmt($"Response to {Sid(sid)} starts before the request ends."),
                    response.StartTimestampNanoseconds);

            if (resp[0] == 0x7F)
            {
                if (resp.Length != 3)
                    Add(NegativeLength, Fmt($"Negative response to {Sid(sid)} has {resp.Length} byte(s), expected 3."), time);
                if (resp.Length >= 2 && resp[1] != sid)
                {
                    Add(SidMismatch, Fmt($"Negative response names service 0x{resp[1]:X2} but the request was {Sid(sid)}."), time);
                    continue;
                }
                if (resp.Length < 3) continue;
                var nrc = resp[2];
                switch (UdsNrcRules.Judge(sid, nrc))
                {
                    case UdsNrcVerdict.NotAllowedForService:
                        Add(NrcNotAllowed, Fmt($"NRC 0x{nrc:X2} ({UdsServiceDecoder.NrcName(nrc)}) is not listed for {Sid(sid)}."), time);
                        break;
                    case UdsNrcVerdict.ReservedByIso:
                        Add(NrcReserved, Fmt($"NRC 0x{nrc:X2} is reserved by ISO 14229-1 (answer to {Sid(sid)})."), time);
                        break;
                }
                continue;
            }

            anyPositive = true;
            if (resp[0] != (byte)(sid + 0x40))
            {
                Add(SidMismatch, Fmt($"Response SID 0x{resp[0]:X2} does not match request {Sid(sid)} (expected 0x{(byte)(sid + 0x40):X2})."), time);
                continue;
            }
            if (UdsNrcRules.HasSubFunction(sid) && req.Length >= 2 && resp.Length >= 2 && resp[1] != (req[1] & 0x7F))
                Add(SubFunctionMismatch,
                    Fmt($"{Sid(sid)} sub-function 0x{req[1] & 0x7F:X2} answered with 0x{resp[1]:X2}."), time);
            if (LengthProblem(sid, req, resp) is { } problem)
                Add(ResponseLength, Fmt($"{Sid(sid)} positive response has {resp.Length} byte(s): {problem}."), time);
        }

        if (anyPositive && RequestLengthProblem(sid, req) is { } requestProblem)
            Add(MalformedRequestAccepted, Fmt($"{Sid(sid)} request has {req.Length} byte(s) ({requestProblem}) but was accepted."),
                t.EndTimestampNanoseconds);
        CheckFunctionalAnswer(t, request, findings);
    }

    private static void CheckFunctionalAnswer(DiagnosticTransaction t, IsoTpMessage request, List<UdsConformanceFinding> findings)
    {
        var functional = request.IsExtended
            ? DiagnosticIdClassifier.IsFunctional29Bit(request.Identifier)
            : request.Identifier == 0x7DF;
        if (!functional) return;
        foreach (var response in t.Responses.Where(r => r.Payload.Length > 0))
        {
            var wrong = response.Identifier == request.Identifier || response.IsExtended != request.IsExtended;
            if (!wrong) continue;
            findings.Add(new UdsConformanceFinding(FunctionalAnswerAddress, FunctionalAnswerAddress.DefaultSeverity,
                t.Endpoint.Ecu, request.Payload[0],
                Fmt($"Functional request 0x{request.Identifier:X} was answered on identifier 0x{response.Identifier:X}."),
                response.EndTimestampNanoseconds, t.FrameIndices, t.Sequence));
            return;
        }
    }

    private static void CheckRequestWhilePending(IReadOnlyList<DiagnosticTransaction> transactions,
        List<UdsConformanceFinding> findings, CancellationToken cancellationToken)
    {
        var pendingWindows = new List<(DiagnosticTransaction T, long From, long To)>();
        foreach (var t in transactions)
        {
            if (t.Request is null) continue;
            var firstPending = t.Responses.FirstOrDefault(IsPending);
            if (firstPending is null) continue;
            pendingWindows.Add((t, firstPending.StartTimestampNanoseconds, t.EndTimestampNanoseconds));
        }
        if (pendingWindows.Count == 0) return;
        // Per channel, request addressing and ECU, so a long flash trace is not scanned windows x transactions
        // and overlapping requests on different channels do not bleed into one another.
        var windowsByKey = pendingWindows.ToLookup(w => (
            w.T.Request!.Channel, w.T.Request.Identifier, w.T.Request.IsExtended, w.T.Endpoint.Ecu));
        foreach (var other in transactions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (other.Request is not { Payload.Length: > 0 } req || req.Payload[0] == 0x3E) continue;
            var key = (req.Channel, req.Identifier, req.IsExtended, other.Endpoint.Ecu);
            foreach (var (t, from, to) in windowsByKey[key])
            {
                if (ReferenceEquals(t, other)) continue;
                if (req.StartTimestampNanoseconds <= from || req.StartTimestampNanoseconds >= to) continue;
                findings.Add(new UdsConformanceFinding(RequestWhilePending, RequestWhilePending.DefaultSeverity,
                    other.Endpoint.Ecu, req.Payload[0],
                    Fmt($"{Sid(req.Payload[0])} was sent while {Sid(t.Request!.Payload[0])} (transaction {t.Sequence}) was still pending."),
                    req.StartTimestampNanoseconds,
                    other.FrameIndices.Take(1).Concat(t.FrameIndices.Take(1)).Distinct().ToArray(), other.Sequence));
                break;
            }
        }
    }

    private static bool IsPending(IsoTpMessage m) =>
        m.Payload.Length >= 3 && m.Payload[0] == 0x7F && m.Payload[2] == 0x78;

    /// <summary>Null when the positive response length is plausible, otherwise a short reason.</summary>
    internal static string? LengthProblem(byte sid, byte[] req, byte[] resp)
    {
        int? exact = null;
        int min = 1;
        switch (sid)
        {
            case 0x10: exact = 6; break;
            case 0x11: min = 2; if (req.Length >= 2 && (req[1] & 0x7F) != 0x04) exact = 2; break;
            case 0x14: exact = 1; break;
            case 0x19: min = 2; break;
            case 0x22: min = 3; break;
            case 0x27:
                min = 2;
                if (req.Length >= 2 && (req[1] & 0x7F) % 2 == 0) exact = 2;
                break;
            case 0x28: exact = 2; break;
            case 0x2E: exact = 3; break;
            case 0x2F: min = 4; break;
            case 0x31: min = 4; break;
            case 0x34 or 0x35: min = 2; break;
            case 0x36: min = 2; break;
            case 0x37: min = 1; break;
            case 0x3E: exact = 2; break;
            case 0x85: exact = 2; break;
            default: return null;
        }
        if (exact is { } e) return resp.Length == e ? null : $"expected exactly {e}";
        return resp.Length >= min ? null : $"expected at least {min}";
    }

    internal static string? RequestLengthProblem(byte sid, byte[] req) => sid switch
    {
        0x10 or 0x11 or 0x3E => req.Length == 2 ? null : "expected 2",
        0x14 => req.Length is 4 or 5 ? null : "expected 4 or 5",
        0x22 => req.Length >= 3 && req.Length % 2 == 1 ? null : "expected 1 + 2n with n >= 1",
        0x27 or 0x85 or 0x36 => req.Length >= 2 ? null : "expected at least 2",
        0x28 or 0x2E or 0x31 => req.Length >= (sid == 0x28 ? 3 : 4) ? null : $"expected at least {(sid == 0x28 ? 3 : 4)}",
        0x34 => req.Length >= 5 ? null : "expected at least 5",
        _ => null
    };

    private static string Sid(byte sid) => string.Create(CultureInfo.InvariantCulture, $"service 0x{sid:X2}");
    private static string Fmt(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
