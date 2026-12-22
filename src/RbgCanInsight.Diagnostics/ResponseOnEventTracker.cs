using System.Globalization;

namespace RbgCanInsight.Diagnostics;

public enum RoeSetupState { Configured, Active, Stopped, Cleared }

/// <summary>One 0x86 event configured by a positive setup response. <see cref="ServiceToRespondTo"/> is the first byte of
/// the serviceToRespondToRecord (a request SID) or null when none was sent.</summary>
public sealed record RoeSetup(
    int Id, string Ecu, byte EventType, string EventTypeName, long SetupTimestampNanoseconds, byte? EventWindowTime,
    int EventTypeRecordBytes, byte? ServiceToRespondTo, RoeSetupState State, long? StartedNanoseconds, long? EndedNanoseconds,
    int LinkedEvents, IReadOnlyList<int> FrameIndices)
{
    /// <summary>How the eventWindowTime byte was classified by <see cref="RoeWindow.Classify"/>.</summary>
    public RoeWindowKind WindowKind { get; init; }
    /// <summary>True when a recorded cycle boundary ended the window before the event was stopped or cleared.</summary>
    public bool WindowExpired { get; init; }
    /// <summary>Cycle boundary that ended the window (only when decodable and observed), else null.</summary>
    public long? WindowDeadlineNanoseconds { get; init; }
    /// <summary>Human text: "infinite", "expired at ...", or why the window was not evaluated.</summary>
    public string WindowNote { get; init; } = "window not evaluated";
}

/// <summary>Classification of eventWindowTime. Only values listed in <see cref="RoeWindow"/> carry a meaning; no value is
/// ever turned into seconds.</summary>
public enum RoeWindowKind { NotGiven, Infinite, CurrentCycle, CurrentAndNextCycle, Unknown }

/// <summary>eventWindowTime table of ISO 14229-1 (0x02 infinite, 0x03 current cycle, 0x04 current and following cycle).
/// The values are written from memory of the public standard and are not verified here; every other value is reported as
/// an unknown unit. Self-tests only check internal consistency.</summary>
public static class RoeWindow
{
    public static RoeWindowKind Classify(byte? window) => window switch
    {
        null => RoeWindowKind.NotGiven,
        0x02 => RoeWindowKind.Infinite,
        0x03 => RoeWindowKind.CurrentCycle,
        0x04 => RoeWindowKind.CurrentAndNextCycle,
        _ => RoeWindowKind.Unknown
    };

    /// <summary>Number of cycle boundaries after which the window ends, or null when it never ends or is not decodable.</summary>
    public static int? BoundariesUntilExpiry(RoeWindowKind kind) => kind switch
    {
        RoeWindowKind.CurrentCycle => 1,
        RoeWindowKind.CurrentAndNextCycle => 2,
        _ => null
    };
}

/// <summary>Finding produced by the ROE window evaluation.</summary>
public sealed record RoeWindowFinding(string RuleId, string Ecu, long TimestampNanoseconds, string Message, IReadOnlyList<int> FrameIndices);

public enum RoeLinkStatus
{
    /// <summary>Response matches the serviceToRespondTo of a configured event that was started.</summary>
    Linked,
    /// <summary>Matches a configured event, but no startResponseOnEvent (0x05) was recorded.</summary>
    LinkedStartNotObserved,
    /// <summary>No configured event for the ECU matches: stays an orphan response.</summary>
    Orphan,
    /// <summary>An event was configured earlier but it was stopped or cleared before this response.</summary>
    OrphanAfterStop
}

/// <summary>An unsolicited response (no request in the trace) judged against the recorded ROE setups.</summary>
public sealed record RoeEvent(
    string Ecu, long TimestampNanoseconds, byte ResponseServiceId, int? SetupId, RoeLinkStatus Status,
    string Description, IReadOnlyList<int> FrameIndices)
{
    /// <summary>True when the linked setup's eventWindowTime had expired (decodable window, observed boundary) before this response.</summary>
    public bool AfterWindow { get; init; }
}

public sealed record RoeReport(IReadOnlyList<RoeSetup> Setups, IReadOnlyList<RoeEvent> Events)
{
    public IReadOnlyList<RoeWindowFinding> WindowFindings { get; init; } = [];
}

/// <summary>Links ISO 14229-1 0x86 ResponseOnEvent setups to the spontaneous responses that follow them.
/// A response is attributed only when its service id equals serviceToRespondTo + 0x40 of a recorded setup on the
/// same ECU (or the setup named no service). eventWindowTime is evaluated only for the values of <see cref="RoeWindow"/> and only when the
/// caller supplies power/drive-cycle boundaries; otherwise the window is reported as not evaluated.</summary>
public static class ResponseOnEventTracker
{
    private static readonly IReadOnlyDictionary<byte, string> EventNames = new Dictionary<byte, string>
    {
        [0x01] = "onDTCStatusChange", [0x02] = "onTimerInterrupt", [0x03] = "onChangeOfDataIdentifier",
        [0x07] = "onComparisonOfValues"
    };

    public static RoeReport Analyze(IReadOnlyList<DiagnosticTransaction> transactions, CancellationToken cancellationToken = default) =>
        Analyze(transactions, null, cancellationToken);

    /// <param name="cycleBoundaries">Timestamps (ns) at which a power or drive cycle is known to have ended/started
    /// (shared by all ECUs). Null or empty means no boundary is available.</param>
    public static RoeReport Analyze(IReadOnlyList<DiagnosticTransaction> transactions, IReadOnlyList<long>? cycleBoundaries,
        CancellationToken cancellationToken = default) =>
        AnalyzePerEcu(transactions, _ => cycleBoundaries ?? [], cancellationToken);

    /// <summary>As <see cref="Analyze(IReadOnlyList{DiagnosticTransaction}, IReadOnlyList{long}, CancellationToken)"/>,
    /// for boundaries that differ by ECU (an ECUReset restarts one ECU only).</summary>
    public static RoeReport AnalyzePerEcu(IReadOnlyList<DiagnosticTransaction> transactions,
        Func<string, IReadOnlyList<long>> cycleBoundaries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        ArgumentNullException.ThrowIfNull(cycleBoundaries);
        var boundariesByEcu = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
        long[] BoundariesOf(string name) => boundariesByEcu.TryGetValue(name, out var known)
            ? known
            : boundariesByEcu[name] = cycleBoundaries(name).OrderBy(b => b).ToArray();
        var findings = new List<RoeWindowFinding>();
        var setups = new List<RoeSetup>();
        var events = new List<RoeEvent>();
        var n = 0;
        foreach (var t in transactions.OrderBy(t => t.StartTimestampNanoseconds).ThenBy(t => t.Sequence))
        {
            if ((n++ & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var ecu = t.Endpoint.Ecu;
            if (t.Outcome == DiagnosticOutcome.OrphanResponse && t.Request is null)
            {
                var payload = t.Responses.Count > 0 ? t.Responses[0].Payload : [];
                if (payload.Length == 0 || payload[0] == 0x7F || payload[0] < 0x40) continue;
                events.Add(Link(ecu, t, payload[0], setups, findings));
                continue;
            }
            if (t.Outcome != DiagnosticOutcome.Positive || t.Request is not { Payload: { Length: >= 2 } req } || req[0] != 0x86)
                continue;
            var type = (byte)(req[1] & 0x3F); // bit 6 is storageState, not part of the eventType
            var time = t.EndTimestampNanoseconds;
            switch (type)
            {
                case 0x01 or 0x02 or 0x03 or 0x07:
                {
                    var window = req.Length > 2 ? req[2] : (byte?)null;
                    var recordLength = type switch { 0x01 => 1, 0x02 => 1, 0x03 => 2, _ => 10 };
                    byte? service = req.Length > 3 + recordLength ? req[3 + recordLength] : null;
                    var setup = new RoeSetup(setups.Count, ecu, type, EventNames[type], time, window,
                        Math.Max(0, Math.Min(recordLength, req.Length - 3)), service, RoeSetupState.Configured, null, null, 0,
                        t.FrameIndices);
                    setups.Add(WithWindow(setup, BoundariesOf(ecu)));
                    break;
                }
                case 0x05:
                    for (var i = 0; i < setups.Count; i++)
                        if (Same(setups[i].Ecu, ecu) && setups[i].State is RoeSetupState.Configured or RoeSetupState.Stopped)
                            setups[i] = setups[i] with { State = RoeSetupState.Active, StartedNanoseconds = time };
                    break;
                case 0x00 or 0x06:
                    for (var i = 0; i < setups.Count; i++)
                        if (Same(setups[i].Ecu, ecu) && setups[i].State is RoeSetupState.Configured or RoeSetupState.Active)
                            setups[i] = setups[i] with
                            {
                                State = type == 0x00 ? RoeSetupState.Stopped : RoeSetupState.Cleared, EndedNanoseconds = time
                            };
                    break;
            }
        }
        for (var i = 0; i < setups.Count; i++)
        {
            var s = setups[i];
            // A window that outlived the event (stopped/cleared first) never expired.
            if (s.WindowDeadlineNanoseconds is { } d && s.EndedNanoseconds is { } e && e < d)
                setups[i] = s with { WindowDeadlineNanoseconds = null, WindowExpired = false, WindowNote = "event ended before the window" };
        }
        return new RoeReport(setups, events) { WindowFindings = findings };
    }

    private static RoeSetup WithWindow(RoeSetup s, long[] boundaries)
    {
        var kind = RoeWindow.Classify(s.EventWindowTime);
        s = s with { WindowKind = kind };
        switch (kind)
        {
            case RoeWindowKind.NotGiven: return s with { WindowNote = "window not evaluated (not present)" };
            case RoeWindowKind.Infinite: return s with { WindowNote = "infinite window, never expires" };
            case RoeWindowKind.Unknown:
                return s with { WindowNote = $"window not evaluated (unknown unit 0x{s.EventWindowTime:X2})" };
        }
        var need = RoeWindow.BoundariesUntilExpiry(kind)!.Value;
        var after = boundaries.Where(b => b > s.SetupTimestampNanoseconds).ToArray();
        if (after.Length < need)
            return s with { WindowNote = "window not evaluated (no cycle boundary observed after the setup)" };
        var deadline = after[need - 1];
        return s with
        {
            WindowExpired = true, WindowDeadlineNanoseconds = deadline,
            WindowNote = string.Create(CultureInfo.InvariantCulture, $"window expired at cycle boundary {deadline / 1e9:0.000###} s")
        };
    }

    private static RoeEvent Link(string ecu, DiagnosticTransaction t, byte responseSid, List<RoeSetup> setups,
        List<RoeWindowFinding> findings)
    {
        var requestSid = (byte)(responseSid - 0x40);
        var time = t.StartTimestampNanoseconds;
        bool Matches(RoeSetup s) => Same(s.Ecu, ecu) && s.SetupTimestampNanoseconds <= time &&
                                    (s.ServiceToRespondTo is null || s.ServiceToRespondTo == requestSid);
        RoeSetup? live = null;
        // The latest setup whose window still covers the response wins; only when every window has expired is the
        // latest one reported as answered late.
        for (var i = setups.Count - 1; i >= 0; i--)
        {
            var s = setups[i];
            if (!Matches(s) || s.State is not (RoeSetupState.Active or RoeSetupState.Configured)) continue;
            live ??= s;
            if (s.WindowDeadlineNanoseconds is { } end && time > end) continue;
            live = s;
            break;
        }
        if (live is not null && live.WindowDeadlineNanoseconds is { } deadline && time > deadline)
        {
            setups[live.Id] = live with { LinkedEvents = live.LinkedEvents + 1 };
            var message = $"Response 0x{responseSid:X2} after the eventWindowTime of ResponseOnEvent {live.EventTypeName} (setup #{live.Id}) expired.";
            findings.Add(new RoeWindowFinding("ROE-WINDOW-001", ecu, time, "Response after window: " + message, t.FrameIndices));
            return new RoeEvent(ecu, time, responseSid, live.Id,
                live.State == RoeSetupState.Active ? RoeLinkStatus.Linked : RoeLinkStatus.LinkedStartNotObserved, message, t.FrameIndices)
            { AfterWindow = true };
        }
        if (live is not null)
        {
            var started = live.State == RoeSetupState.Active;
            setups[live.Id] = live with { LinkedEvents = live.LinkedEvents + 1 };
            return new RoeEvent(ecu, time, responseSid, live.Id,
                started ? RoeLinkStatus.Linked : RoeLinkStatus.LinkedStartNotObserved,
                string.Create(CultureInfo.InvariantCulture,
                    $"Response 0x{responseSid:X2} linked to ResponseOnEvent {live.EventTypeName} (setup #{live.Id}){(started ? "" : "; startResponseOnEvent not observed")}."),
                t.FrameIndices);
        }
        var ended = setups.Any(Matches);
        return new RoeEvent(ecu, time, responseSid, null, ended ? RoeLinkStatus.OrphanAfterStop : RoeLinkStatus.Orphan,
            ended
                ? $"Unsolicited response 0x{responseSid:X2}: the matching ResponseOnEvent was stopped or cleared earlier."
                : $"Unsolicited response 0x{responseSid:X2}: no ResponseOnEvent setup recorded for this ECU.",
            t.FrameIndices);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
