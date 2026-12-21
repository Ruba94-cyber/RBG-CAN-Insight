using System.Globalization;

namespace RbgCanInsight.Diagnostics;

public enum RoeSetupState { Configured, Active, Stopped, Cleared }

/// <summary>One 0x86 event configured by a positive setup response. <see cref="ServiceToRespondTo"/> is the first byte of
/// the serviceToRespondToRecord (a request SID) or null when none was sent.</summary>
public sealed record RoeSetup(
    int Id, string Ecu, byte EventType, string EventTypeName, long SetupTimestampNanoseconds, byte? EventWindowTime,
    int EventTypeRecordBytes, byte? ServiceToRespondTo, RoeSetupState State, long? StartedNanoseconds, long? EndedNanoseconds,
    int LinkedEvents, IReadOnlyList<int> FrameIndices);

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
    string Description, IReadOnlyList<int> FrameIndices);

public sealed record RoeReport(IReadOnlyList<RoeSetup> Setups, IReadOnlyList<RoeEvent> Events);

/// <summary>Links ISO 14229-1 0x86 ResponseOnEvent setups to the spontaneous responses that follow them.
/// A response is attributed only when its service id equals serviceToRespondTo + 0x40 of a recorded setup on the
/// same ECU (or the setup named no service). eventWindowTime is reported but not evaluated: its time base is
/// ECU/event specific, so no event is declared expired.</summary>
public static class ResponseOnEventTracker
{
    private static readonly IReadOnlyDictionary<byte, string> EventNames = new Dictionary<byte, string>
    {
        [0x01] = "onDTCStatusChange", [0x02] = "onTimerInterrupt", [0x03] = "onChangeOfDataIdentifier",
        [0x07] = "onComparisonOfValues"
    };

    public static RoeReport Analyze(IReadOnlyList<DiagnosticTransaction> transactions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transactions);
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
                events.Add(Link(ecu, t, payload[0], setups));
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
                    setups.Add(new RoeSetup(setups.Count, ecu, type, EventNames[type], time, window,
                        Math.Max(0, Math.Min(recordLength, req.Length - 3)), service, RoeSetupState.Configured, null, null, 0,
                        t.FrameIndices));
                    break;
                }
                case 0x05:
                    for (var i = 0; i < setups.Count; i++)
                        if (Same(setups[i].Ecu, ecu) && setups[i].State == RoeSetupState.Configured)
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
        return new RoeReport(setups, events);
    }

    private static RoeEvent Link(string ecu, DiagnosticTransaction t, byte responseSid, List<RoeSetup> setups)
    {
        var requestSid = (byte)(responseSid - 0x40);
        var time = t.StartTimestampNanoseconds;
        bool Matches(RoeSetup s) => Same(s.Ecu, ecu) && s.SetupTimestampNanoseconds <= time &&
                                    (s.ServiceToRespondTo is null || s.ServiceToRespondTo == requestSid);
        RoeSetup? live = null;
        for (var i = setups.Count - 1; i >= 0; i--)
            if (Matches(setups[i]) && setups[i].State is RoeSetupState.Active or RoeSetupState.Configured)
            { live = setups[i]; break; }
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
