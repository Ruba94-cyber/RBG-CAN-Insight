using System.Globalization;

namespace RbgCanInsight.Diagnostics;

public enum DiagnosticStateChangeKind
{
    SessionChanged,
    SecurityUnlocked,
    SecurityLockedByReset,
    SecurityLockedBySession,
    EcuReset,
    // Members below were added later; keep them at the end.
    /// <summary>0x28 CommunicationControl confirmed; <see cref="DiagnosticStateChange.Value"/> is the control type.</summary>
    CommunicationControlChanged,
    /// <summary>0x85 ControlDTCSetting confirmed; Value 1 = on, 2 = off.</summary>
    DtcSettingChanged,
    /// <summary>0x86 ResponseOnEvent confirmed; Value is the event type sub-function.</summary>
    ResponseOnEventChanged,
    /// <summary>Normal communication restored by an ECU reset or a transition to the default session.</summary>
    CommunicationRestored,
    /// <summary>DTC setting switched on again by an ECU reset or a transition to the default session.</summary>
    DtcSettingRestored,
    /// <summary>The ECU possibly fell back to the default session because no request arrived within S3server. Inferred.</summary>
    SessionFallbackInferred,
    /// <summary>0x29 Authentication state as reported by the ECU (or reset by a recorded session change / ECU reset);
    /// <see cref="DiagnosticStateChange.Value"/> is an <see cref="AuthenticationState"/>.</summary>
    AuthenticationChanged
}

/// <summary>A state change proven by a positive response recorded in the trace, or (when
/// <see cref="Inferred"/>) derived from stated assumptions such as the S3 timer.</summary>
public sealed record DiagnosticStateChange(
    string Ecu,
    DiagnosticStateChangeKind Kind,
    long TimestampNanoseconds,
    int? Value,
    IReadOnlyList<int> FrameIndices,
    string Description,
    bool Inferred = false);

/// <summary>Recorded state of one ECU at a point in time. Null means "not observed yet" — the
/// tracker never assumes a default session before the trace shows one.</summary>
/// <param name="CommunicationControl">Last confirmed 0x28 control type (0 = normal communication restored or
/// enabled), or null when none was observed.</param>
/// <param name="DtcSettingOn">False after a confirmed 0x85 off, true after on or restore, null when never observed.</param>
public sealed record DiagnosticEcuState(
    int? Session, int? SecurityLevel, bool Known, int? CommunicationControl = null, bool? DtcSettingOn = null,
    AuthenticationState? Authentication = null);

/// <summary>Options of <see cref="DiagnosticSessionStateTracker.Reconstruct(IReadOnlyList{DiagnosticTransaction}, DiagnosticStateOptions)"/>.</summary>
public sealed record DiagnosticStateOptions
{
    /// <summary>Add inferred fall-backs to the default session when no request reached the ECU for S3server while a
    /// non-default session was recorded. Off by default: the timing analyzer judges that gap itself.</summary>
    public bool InferS3Expiry { get; init; }

    public double S3ServerMilliseconds { get; init; } = UdsTimingReferences.S3ServerMilliseconds;

    /// <summary>End of the recording (ns); lets the tracker infer an S3 expiry after the last request.</summary>
    public long? TraceEndNanoseconds { get; init; }
}

/// <summary>Reconstructs diagnostic session (0x10), reset (0x11), security-access (0x27), communication-control
/// (0x28), DTC-setting (0x85) and response-on-event (0x86) state from positive responses only. Negative or
/// missing responses never change state, and state before the first observation is reported as unknown rather
/// than guessed. With <see cref="DiagnosticStateOptions.InferS3Expiry"/> the S3 session timeout is added as an
/// explicitly inferred change.</summary>
public sealed class DiagnosticSessionStateTracker
{
    private readonly Dictionary<string, List<(long Time, DiagnosticStateChange Change)>> _byEcu;

    private DiagnosticSessionStateTracker(
        IReadOnlyList<DiagnosticStateChange> changes,
        Dictionary<string, List<(long, DiagnosticStateChange)>> byEcu)
    {
        Changes = changes;
        _byEcu = byEcu;
    }

    public IReadOnlyList<DiagnosticStateChange> Changes { get; }

    /// <summary>ECUs that have at least one recorded change.</summary>
    public IEnumerable<string> Ecus => _byEcu.Keys.OrderBy(k => k, StringComparer.Ordinal);

    public static DiagnosticSessionStateTracker Reconstruct(IReadOnlyList<DiagnosticTransaction> transactions) =>
        Reconstruct(transactions, new DiagnosticStateOptions());

    public static DiagnosticSessionStateTracker Reconstruct(
        IReadOnlyList<DiagnosticTransaction> transactions, DiagnosticStateOptions options)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        ArgumentNullException.ThrowIfNull(options);
        var changes = new List<DiagnosticStateChange>();
        // Communication / DTC-setting state per ECU, only to know when a restore is a real change.
        var commOff = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dtcOff = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Restore(string ecu, long time, IReadOnlyList<int> frames, string why)
        {
            if (commOff.Remove(ecu))
                changes.Add(new(ecu, DiagnosticStateChangeKind.CommunicationRestored, time, 0, frames,
                    $"Normal communication restored ({why})."));
            if (dtcOff.Remove(ecu))
                changes.Add(new(ecu, DiagnosticStateChangeKind.DtcSettingRestored, time, 1, frames,
                    $"DTC setting switched on again ({why})."));
        }

        foreach (var transaction in transactions.OrderBy(item => item.EndTimestampNanoseconds))
        {
            if (transaction.Outcome != DiagnosticOutcome.Positive ||
                transaction.Request?.Payload is not { Length: >= 2 } request)
                continue;
            var ecu = transaction.Endpoint.Ecu;
            var time = transaction.EndTimestampNanoseconds;
            var sub = request[1] & 0x7F;
            switch (transaction.Decoded.ServiceId)
            {
                case 0x10:
                    changes.Add(new(ecu, DiagnosticStateChangeKind.SessionChanged, time, sub,
                        transaction.FrameIndices, $"Diagnostic session 0x{sub:X2} confirmed by positive response."));
                    changes.Add(new(ecu, DiagnosticStateChangeKind.SecurityLockedBySession, time, null,
                        transaction.FrameIndices, "Security access re-locks when the session is (re)started."));
                    if (sub == 0x01) Restore(ecu, time, transaction.FrameIndices, "transition to the default session, ISO 14229-1");
                    break;
                // enableRapidPowerShutDown (0x04) / disableRapidPowerShutDown (0x05) do not reset the ECU.
                case 0x11 when sub is not (0x04 or 0x05):
                    changes.Add(new(ecu, DiagnosticStateChangeKind.EcuReset, time, sub,
                        transaction.FrameIndices, $"ECU reset type 0x{sub:X2} confirmed."));
                    changes.Add(new(ecu, DiagnosticStateChangeKind.SecurityLockedByReset, time, null,
                        transaction.FrameIndices, "Security access is locked after an ECU reset."));
                    Restore(ecu, time, transaction.FrameIndices, "ECU reset");
                    break;
                case 0x27 when sub > 0 && sub % 2 == 0:
                    // Even sub-function = sendKey for requestSeed level (sub - 1).
                    changes.Add(new(ecu, DiagnosticStateChangeKind.SecurityUnlocked, time, sub - 1,
                        transaction.FrameIndices,
                        $"Security level 0x{sub - 1:X2} unlocked (sendKey 0x{sub:X2} accepted)."));
                    break;
                case 0x28:
                {
                    var type = request.Length > 2 ? request[2] : 0;
                    changes.Add(new(ecu, DiagnosticStateChangeKind.CommunicationControlChanged, time, sub,
                        transaction.FrameIndices,
                        string.Create(CultureInfo.InvariantCulture,
                            $"Communication control {CommunicationName(sub)} (communicationType 0x{type:X2}) confirmed.")));
                    // 0x05 = enableRxAndTxWithEnhancedAddressInformation: communication is enabled again.
                    if (sub is 0x00 or 0x05) commOff.Remove(ecu); else commOff.Add(ecu);
                    break;
                }
                case 0x85 when sub is 0x01 or 0x02:
                    changes.Add(new(ecu, DiagnosticStateChangeKind.DtcSettingChanged, time, sub,
                        transaction.FrameIndices, $"DTC setting {(sub == 0x01 ? "on" : "off")} confirmed."));
                    if (sub == 0x01) dtcOff.Remove(ecu); else dtcOff.Add(ecu);
                    break;
                case 0x86:
                {
                    var eventType = sub & 0x3F;
                    changes.Add(new(ecu, DiagnosticStateChangeKind.ResponseOnEventChanged, time, eventType,
                        transaction.FrameIndices, $"ResponseOnEvent sub-function 0x{eventType:X2} confirmed."));
                    break;
                }
            }
        }

        changes.AddRange(AuthenticationAnalyzer.Analyze(transactions).StateChanges);
        if (options.InferS3Expiry) changes.AddRange(InferS3(transactions, changes, options));
        var ordered = changes.OrderBy(change => change.TimestampNanoseconds).ToList();
        var byEcu = ordered.GroupBy(change => change.Ecu, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key,
                group => group.Select(change => (change.TimestampNanoseconds, change)).ToList(),
                StringComparer.OrdinalIgnoreCase);
        return new DiagnosticSessionStateTracker(ordered, byEcu);
    }

    private static string CommunicationName(int sub) => sub switch
    {
        0x00 => "enableRxAndTx",
        0x01 => "enableRxAndDisableTx",
        0x02 => "disableRxAndEnableTx",
        0x03 => "disableRxAndTx",
        0x04 => "enableRxAndDisableTxWithEnhancedAddressInformation",
        0x05 => "enableRxAndTxWithEnhancedAddressInformation",
        _ => $"sub-function 0x{sub:X2}"
    };

    /// <summary>S3server fall-back: a request (or any activity) must reach the ECU within S3 while a non-default
    /// session is active. A functional request (0x7DF or 29-bit functional) reaches every ECU.</summary>
    private static List<DiagnosticStateChange> InferS3(
        IReadOnlyList<DiagnosticTransaction> transactions,
        List<DiagnosticStateChange> provenChanges,
        DiagnosticStateOptions options)
    {
        var inferred = new List<DiagnosticStateChange>();
        var s3 = (long)(Math.Max(0, options.S3ServerMilliseconds) * 1e6);
        var s3Span = (ulong)s3;
        var requests = transactions.Where(t => t.Request is not null).OrderBy(t => t.Request!.StartTimestampNanoseconds).ToArray();
        var functional = requests.Where(t => IsFunctional(t.Request!)).ToArray();
        foreach (var group in provenChanges.GroupBy(c => c.Ecu, StringComparer.OrdinalIgnoreCase))
        {
            var ecu = group.Key;
            var sessionChanges = group.Where(c => c.Kind is DiagnosticStateChangeKind.SessionChanged or DiagnosticStateChangeKind.EcuReset)
                .OrderBy(c => c.TimestampNanoseconds).ToArray();
            var activity = requests.Where(t => string.Equals(t.Endpoint.Ecu, ecu, StringComparison.OrdinalIgnoreCase) && !IsFunctional(t.Request!))
                .Concat(functional).OrderBy(t => t.Request!.StartTimestampNanoseconds).ThenBy(t => t.Sequence).ToArray();

            var nonDefault = false;
            var hasLastActivity = false;
            long lastActivity = 0;
            IReadOnlyList<int> lastFrames = [];
            var si = 0;
            // Merge the proven changes and the activity in time order.
            foreach (var item in activity)
            {
                var start = item.Request!.StartTimestampNanoseconds;
                while (si < sessionChanges.Length && sessionChanges[si].TimestampNanoseconds <= start)
                {
                    var c = sessionChanges[si++];
                    nonDefault = c.Kind == DiagnosticStateChangeKind.SessionChanged && c.Value != 0x01;
                    if (nonDefault)
                    {
                        lastActivity = hasLastActivity ? Math.Max(lastActivity, c.TimestampNanoseconds) : c.TimestampNanoseconds;
                        hasLastActivity = true;
                        lastFrames = c.FrameIndices;
                    }
                }
                if (nonDefault && DiagnosticTimestampMath.TryElapsed(start, lastActivity, out var silence) && silence > s3Span)
                {
                    var fallbackTime = s3 > 0 && lastActivity > long.MaxValue - s3 ? long.MaxValue : lastActivity + s3;
                    inferred.AddRange(Fallback(ecu, fallbackTime, lastFrames, options.S3ServerMilliseconds, silence));
                    nonDefault = false;
                }
                if (nonDefault)
                {
                    lastActivity = hasLastActivity ? Math.Max(lastActivity, item.EndTimestampNanoseconds) : item.EndTimestampNanoseconds;
                    hasLastActivity = true;
                    lastFrames = item.FrameIndices;
                }
            }
            while (si < sessionChanges.Length)
            {
                var c = sessionChanges[si++];
                nonDefault = c.Kind == DiagnosticStateChangeKind.SessionChanged && c.Value != 0x01;
                if (nonDefault)
                {
                    lastActivity = hasLastActivity ? Math.Max(lastActivity, c.TimestampNanoseconds) : c.TimestampNanoseconds;
                    hasLastActivity = true;
                    lastFrames = c.FrameIndices;
                }
            }
            if (nonDefault && options.TraceEndNanoseconds is { } end &&
                DiagnosticTimestampMath.TryElapsed(end, lastActivity, out var endSilence) && endSilence > s3Span)
            {
                var fallbackTime = s3 > 0 && lastActivity > long.MaxValue - s3 ? long.MaxValue : lastActivity + s3;
                inferred.AddRange(Fallback(ecu, fallbackTime, lastFrames, options.S3ServerMilliseconds, endSilence));
            }
        }
        return inferred;
    }

    private static IEnumerable<DiagnosticStateChange> Fallback(
        string ecu, long time, IReadOnlyList<int> frames, double s3Ms, ulong silenceNs)
    {
        yield return new DiagnosticStateChange(ecu, DiagnosticStateChangeKind.SessionFallbackInferred, time, 0x01, frames,
            string.Create(CultureInfo.InvariantCulture,
                $"Possible fall-back to the default session: no request for {silenceNs / 1e6:F0} ms (S3server {s3Ms:F0} ms); inferred, not observed."),
            Inferred: true);
        yield return new DiagnosticStateChange(ecu, DiagnosticStateChangeKind.SecurityLockedBySession, time, null, frames,
            "Security access would be locked by the possible session fall-back (inferred).", Inferred: true);
    }

    private static bool IsFunctional(IsoTpMessage request) =>
        request.IsExtended ? DiagnosticIdClassifier.IsFunctional29Bit(request.Identifier) : request.Identifier == 0x7DF;

    /// <summary>State of the ECU strictly after all changes at or before <paramref name="timestampNanoseconds"/>.</summary>
    public DiagnosticEcuState StateAt(string ecu, long timestampNanoseconds)
    {
        if (!_byEcu.TryGetValue(ecu, out var list)) return new DiagnosticEcuState(null, null, false);
        int? session = null;
        int? security = null;
        int? comm = null;
        bool? dtc = null;
        AuthenticationState? auth = null;
        var known = false;
        foreach (var (time, change) in list)
        {
            if (time > timestampNanoseconds) break;
            known = true;
            switch (change.Kind)
            {
                case DiagnosticStateChangeKind.SessionChanged: session = change.Value; break;
                case DiagnosticStateChangeKind.SecurityUnlocked: security = change.Value; break;
                case DiagnosticStateChangeKind.SecurityLockedByReset:
                case DiagnosticStateChangeKind.SecurityLockedBySession: security = 0; break;
                case DiagnosticStateChangeKind.EcuReset: session = 0x01; break;
                case DiagnosticStateChangeKind.SessionFallbackInferred: session = 0x01; break;
                case DiagnosticStateChangeKind.CommunicationControlChanged: comm = change.Value; break;
                case DiagnosticStateChangeKind.CommunicationRestored: comm = 0; break;
                case DiagnosticStateChangeKind.DtcSettingChanged: dtc = change.Value == 0x01; break;
                case DiagnosticStateChangeKind.DtcSettingRestored: dtc = true; break;
                case DiagnosticStateChangeKind.AuthenticationChanged: auth = (AuthenticationState?)change.Value; break;
            }
        }
        // Security 0 = observed locked. A session never observed stays unknown.
        return new DiagnosticEcuState(session, security, known, comm, dtc, auth);
    }
}
