using System.Globalization;

namespace RbgCanInsight.Diagnostics;

public enum SecurityAttemptOutcome
{
    /// <summary>sendKey was answered positively (level unlocked).</summary>
    Unlocked,
    InvalidKey,
    ExceededAttempts,
    DelayNotExpired,
    SequenceError,
    OtherNegative,
    NoResponse,
    /// <summary>A seed was requested but no key followed in the trace.</summary>
    SeedOnly,
    /// <summary>The seed request itself was refused.</summary>
    SeedRefused
}

public sealed record SecurityRule(string Id, string Title, DiagnosticTimingSeverity DefaultSeverity, string Description);

public sealed record SecurityFinding(
    SecurityRule Rule, DiagnosticTimingSeverity Severity, string Ecu, int? Level, string Message,
    long TimestampNanoseconds, IReadOnlyList<int> FrameIndices)
{
    public string RuleId => Rule.Id;
}

/// <summary>One seed request, optionally followed by one key. Seeds and keys are never stored: only their length and
/// whether the seed was all zeros are kept.</summary>
public sealed record SecurityAttempt(
    string Ecu,
    int Level,
    long SeedTimestampNanoseconds,
    int SeedLength,
    bool SeedAllZero,
    long? KeyTimestampNanoseconds,
    int? KeyLength,
    SecurityAttemptOutcome Outcome,
    byte? Nrc,
    double? SeedToKeyMilliseconds,
    double? VerifyMilliseconds,
    int ConsecutiveFailures,
    IReadOnlyList<int> FrameIndices);

public sealed record SecurityLevelSummary(
    string Ecu, int Level, int SeedRequests, int KeyAttempts, int Unlocks, int InvalidKeys, int Lockouts,
    int DelayRefusals, int MaxConsecutiveFailures, double? ObservedDelayMilliseconds);

public sealed record SecurityAccessReport(
    IReadOnlyList<SecurityAttempt> Attempts,
    IReadOnlyList<SecurityLevelSummary> Summaries,
    IReadOnlyList<SecurityFinding> Findings);

/// <summary>
/// Analyses SecurityAccess (0x27) traffic: seed/key pairing per level, outcomes, consecutive failures, NRC 0x35 /
/// 0x36 / 0x37 handling and the observed delay after a lockout. It reads timing, sequence and outcome only: it never
/// stores or prints seeds or keys, never judges the key algorithm, and never claims that a key was valid beyond the
/// positive response the ECU actually sent.
/// </summary>
public static class SecurityAccessAnalyzer
{
    public static readonly SecurityRule InvalidKey = new("SEC-001", "Key rejected (NRC 0x35)",
        DiagnosticTimingSeverity.Warning, "The ECU answered sendKey with invalidKey.");
    public static readonly SecurityRule ExceededAttempts = new("SEC-002", "Number of attempts exceeded (NRC 0x36)",
        DiagnosticTimingSeverity.Error, "The ECU locked the level after too many failed keys.");
    public static readonly SecurityRule DelayNotExpired = new("SEC-003", "Required time delay not expired (NRC 0x37)",
        DiagnosticTimingSeverity.Warning, "A seed was requested before the ECU's lockout delay had elapsed.");
    public static readonly SecurityRule ZeroSeed = new("SEC-004", "All-zero seed",
        DiagnosticTimingSeverity.Information, "A seed of zeros means the level is already unlocked (ISO 14229-1).");
    public static readonly SecurityRule RepeatedSeed = new("SEC-005", "Identical seed returned again",
        DiagnosticTimingSeverity.Warning, "Two seed requests for the same level returned the same non-zero seed value.");
    public static readonly SecurityRule KeyWithoutSeed = new("SEC-006", "sendKey without a matching seed request",
        DiagnosticTimingSeverity.Warning, "No unused seed request for this level precedes the key in the trace.");
    public static readonly SecurityRule LevelMismatch = new("SEC-007", "Key level does not match the seed request",
        DiagnosticTimingSeverity.Warning, "sendKey must use the requestSeed sub-function + 1.");
    public static readonly SecurityRule DelayObserved = new("SEC-008", "Lockout recovery observed",
        DiagnosticTimingSeverity.Information, "A seed was accepted again after a lockout or delay refusal; the elapsed time is reported.");
    public static readonly SecurityRule RequestSequenceError = new("SEC-009", "Request sequence error (NRC 0x24)",
        DiagnosticTimingSeverity.Warning, "The ECU rejected a key because no valid seed was outstanding.");

    public static readonly IReadOnlyList<SecurityRule> Rules =
    [
        InvalidKey, ExceededAttempts, DelayNotExpired, ZeroSeed, RepeatedSeed, KeyWithoutSeed, LevelMismatch,
        DelayObserved, RequestSequenceError
    ];

    private sealed class Pending
    {
        public int Level;
        public int SeedLength;
        public bool Zero;
        public long Time, End;
        public IReadOnlyList<int> Frames = [];
        public int Failures;
    }

    private sealed class LevelState
    {
        public int Seeds, Keys, Unlocks, Invalid, Lockouts, Delays, Failures, MaxFailures;
        public long? LockTime;
        public double? Delay;
        public HashSet<string> SeedValues = [];
        public bool RepeatReported;
    }

    public static SecurityAccessReport Analyze(
        IReadOnlyList<DiagnosticTransaction> transactions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        var attempts = new List<SecurityAttempt>();
        var findings = new List<SecurityFinding>();
        var levels = new Dictionary<(string Ecu, int Level), LevelState>();
        var pending = new Dictionary<string, Pending>(StringComparer.Ordinal);
        var firstSeen = new HashSet<string>(StringComparer.Ordinal);

        LevelState State(string ecu, int level)
        {
            if (!levels.TryGetValue((ecu, level), out var s)) levels[(ecu, level)] = s = new LevelState();
            return s;
        }

        var n = 0;
        foreach (var t in transactions.Where(t => t.Request is { Payload.Length: >= 2 } && t.Request.Payload[0] == 0x27)
                     .OrderBy(t => t.StartTimestampNanoseconds).ThenBy(t => t.Sequence))
        {
            if ((n++ & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var req = t.Request!.Payload;
            var ecu = t.Endpoint.Ecu;
            var sub = req[1] & 0x7F;
            if (sub == 0) continue;
            var final = FinalResponse(t);
            var positive = t.Outcome == DiagnosticOutcome.Positive && final is { Length: >= 2 } p && p[0] == 0x67;
            var nrc = final is { Length: >= 3 } nf && nf[0] == 0x7F ? nf[2] : (byte?)null;
            var time = t.StartTimestampNanoseconds;
            var frames = t.FrameIndices;
            var firstForEcu = firstSeen.Add(ecu);

            if (sub % 2 == 1)
            {
                var level = sub;
                var st = State(ecu, level);
                if (pending.Remove(ecu, out var unanswered))
                    attempts.Add(Attempt(ecu, unanswered, null, null, SecurityAttemptOutcome.SeedOnly, null, null, null));
                st.Seeds++;
                if (!positive)
                {
                    if (nrc == 0x37)
                    {
                        st.Delays++;
                        findings.Add(Find(DelayNotExpired, ecu, level,
                            Fmt($"Seed request for level 0x{level:X2} refused: required time delay not expired{SinceLock(st, time)}."), time, frames));
                    }
                    else if (nrc == 0x36)
                    {
                        st.Lockouts++;
                        st.LockTime ??= time;
                        findings.Add(Find(ExceededAttempts, ecu, level,
                            Fmt($"Seed request for level 0x{level:X2} refused: number of attempts exceeded."), time, frames));
                    }
                    attempts.Add(new SecurityAttempt(ecu, level, time, 0, false, null, null, SecurityAttemptOutcome.SeedRefused,
                        nrc, null, null, st.Failures, frames));
                    if (nrc == 0x37) st.LockTime ??= time;
                    continue;
                }

                var seed = final!.AsSpan(2);
                var zero = seed.Length > 0 && !seed.ContainsAnyExcept((byte)0);
                if (st.LockTime is { } lockTime)
                {
                    st.Delay = DiagnosticTimestampMath.ElapsedMilliseconds(time, lockTime);
                    findings.Add(Find(DelayObserved, ecu, level,
                        Fmt($"Level 0x{level:X2} seed accepted again {st.Delay.Value / 1000.0:F1} s after the first lockout/delay refusal."), time, frames));
                    st.LockTime = null;
                    st.Failures = 0;
                }
                if (zero)
                    findings.Add(Find(ZeroSeed, ecu, level,
                        Fmt($"Seed for level 0x{level:X2} is all zeros ({seed.Length} byte(s)): the ECU reports the level as already unlocked."), time, frames));
                else if (seed.Length >= 2)
                {
                    var key = Convert.ToHexString(seed);
                    if (!st.SeedValues.Add(key) && !st.RepeatReported)
                    {
                        st.RepeatReported = true;
                        findings.Add(Find(RepeatedSeed, ecu, level,
                            Fmt($"Seed for level 0x{level:X2} ({seed.Length} byte(s)) is identical to an earlier seed request; the seed may be constant."), time, frames));
                    }
                }
                pending[ecu] = new Pending
                {
                    Level = level, SeedLength = seed.Length, Zero = zero, Time = time, End = t.EndTimestampNanoseconds,
                    Frames = frames, Failures = st.Failures
                };
                continue;
            }

            // sendKey (even sub-function)
            var keyLevel = sub - 1;
            var ks = State(ecu, keyLevel);
            ks.Keys++;
            pending.TryGetValue(ecu, out var seedInfo);
            var keyLength = Math.Max(0, req.Length - 2);
            if (seedInfo is null)
            {
                findings.Add(new SecurityFinding(KeyWithoutSeed, firstForEcu ? DiagnosticTimingSeverity.Information : KeyWithoutSeed.DefaultSeverity,
                    ecu, keyLevel, Fmt($"sendKey for level 0x{keyLevel:X2} without a preceding seed request{(firstForEcu ? " (trace may start mid-sequence)" : "")}."),
                    time, frames));
            }
            else
            {
                pending.Remove(ecu);
                if (seedInfo.Level != keyLevel)
                    findings.Add(Find(LevelMismatch, ecu, keyLevel,
                        Fmt($"Key for level 0x{keyLevel:X2} follows a seed request for level 0x{seedInfo.Level:X2}."), time, frames));
            }

            SecurityAttemptOutcome outcome;
            if (positive)
            {
                outcome = SecurityAttemptOutcome.Unlocked;
                ks.Unlocks++;
                ks.Failures = 0;
            }
            else if (nrc is null)
                outcome = SecurityAttemptOutcome.NoResponse;
            else
            {
                switch (nrc)
                {
                    case 0x35:
                        outcome = SecurityAttemptOutcome.InvalidKey;
                        ks.Invalid++;
                        ks.Failures++;
                        findings.Add(Find(InvalidKey, ecu, keyLevel,
                            Fmt($"Key for level 0x{keyLevel:X2} rejected; consecutive failures: {ks.Failures}."), time, frames));
                        break;
                    case 0x36:
                        outcome = SecurityAttemptOutcome.ExceededAttempts;
                        ks.Lockouts++;
                        ks.Failures++;
                        ks.LockTime = t.EndTimestampNanoseconds;
                        findings.Add(Find(ExceededAttempts, ecu, keyLevel,
                            Fmt($"Level 0x{keyLevel:X2} locked: number of attempts exceeded after {ks.Failures} consecutive failure(s)."), time, frames));
                        break;
                    case 0x37:
                        outcome = SecurityAttemptOutcome.DelayNotExpired;
                        ks.Delays++;
                        ks.LockTime ??= t.EndTimestampNanoseconds;
                        findings.Add(Find(DelayNotExpired, ecu, keyLevel,
                            Fmt($"Key for level 0x{keyLevel:X2} refused: required time delay not expired{SinceLock(ks, time)}."), time, frames));
                        break;
                    case 0x24:
                        outcome = SecurityAttemptOutcome.SequenceError;
                        findings.Add(Find(RequestSequenceError, ecu, keyLevel,
                            Fmt($"Key for level 0x{keyLevel:X2} rejected as a request sequence error."), time, frames));
                        break;
                    default:
                        outcome = SecurityAttemptOutcome.OtherNegative;
                        break;
                }
            }
            ks.MaxFailures = Math.Max(ks.MaxFailures, ks.Failures);
            attempts.Add(seedInfo is null
                ? new SecurityAttempt(ecu, keyLevel, time, 0, false, time, keyLength, outcome, nrc, null,
                    t.ResponseTimeMilliseconds, ks.Failures, frames)
                : Attempt(ecu, seedInfo, time, keyLength, outcome, nrc,
                    DiagnosticTimestampMath.ElapsedMilliseconds(time, seedInfo.End), t.ResponseTimeMilliseconds, ks.Failures, frames));
        }

        foreach (var open in pending.OrderBy(p => p.Value.Time))
            attempts.Add(Attempt(open.Key, open.Value, null, null, SecurityAttemptOutcome.SeedOnly, null, null, null));

        var summaries = levels.OrderBy(k => k.Key.Ecu, StringComparer.Ordinal).ThenBy(k => k.Key.Level)
            .Select(k => new SecurityLevelSummary(k.Key.Ecu, k.Key.Level, k.Value.Seeds, k.Value.Keys, k.Value.Unlocks,
                k.Value.Invalid, k.Value.Lockouts, k.Value.Delays, k.Value.MaxFailures, k.Value.Delay)).ToArray();
        return new SecurityAccessReport(
            attempts.OrderBy(a => a.SeedTimestampNanoseconds).ToArray(), summaries,
            findings.OrderBy(f => f.TimestampNanoseconds).ThenBy(f => f.RuleId, StringComparer.Ordinal).ToArray());
    }

    private static SecurityAttempt Attempt(string ecu, Pending seed, long? keyTime, int? keyLength,
        SecurityAttemptOutcome outcome, byte? nrc, double? seedToKey, double? verify, int failures = 0,
        IReadOnlyList<int>? keyFrames = null) =>
        new(ecu, seed.Level, seed.Time, seed.SeedLength, seed.Zero, keyTime, keyLength, outcome, nrc, seedToKey, verify,
            failures == 0 ? seed.Failures : failures,
            keyFrames is null ? seed.Frames : seed.Frames.Concat(keyFrames).Distinct().ToArray());

    private static string SinceLock(LevelState s, long time) =>
        s.LockTime is { } l && time > l
            ? Fmt($" ({DiagnosticTimestampMath.ElapsedMilliseconds(time, l) / 1000.0:F1} s after the lockout started)")
            : "";

    private static SecurityFinding Find(SecurityRule rule, string ecu, int? level, string message, long time,
        IReadOnlyList<int> frames) => new(rule, rule.DefaultSeverity, ecu, level, message, time, frames);

    private static byte[]? FinalResponse(DiagnosticTransaction t)
    {
        for (var i = t.Responses.Count - 1; i >= 0; i--)
        {
            var p = t.Responses[i].Payload;
            if (p.Length >= 3 && p[0] == 0x7F && p[2] == 0x78) continue;
            return p;
        }
        return null;
    }

    private static string Fmt(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
