using System.Globalization;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis;

public enum J1939DmEventKind
{
    /// <summary>A DTC appeared in a DM1 broadcast.</summary>
    Activated,
    /// <summary>A DTC became active again after an earlier deactivation.</summary>
    Reactivated,
    /// <summary>The occurrence counter of a still-active DTC went up.</summary>
    OccurrenceIncreased,
    /// <summary>A DTC that was listed in the previous DM1 of the same source is no longer listed.</summary>
    Deactivated,
    /// <summary>A lamp (MIL, red stop, amber warning, protect) changed state.</summary>
    LampChanged,
    /// <summary>A DTC appeared in a DM2 (previously active) response.</summary>
    StoredReported,
    /// <summary>A DM2 response no longer lists a DTC that an earlier DM2 listed.</summary>
    StoredDisappeared,
    /// <summary>A DM3 or DM11 request was sent.</summary>
    ClearRequested,
    /// <summary>An ACK for a DM3 or DM11 request was received.</summary>
    ClearAcknowledged,
    /// <summary>A NACK, access-denied or cannot-respond for a DM3 or DM11 request.</summary>
    ClearRejected,
    /// <summary>A DM3 or DM11 request addressed to one ECU got no answer within the window.</summary>
    ClearUnanswered,
    /// <summary>A multi-packet DM message was aborted or never completed.</summary>
    TransportFailed,
    /// <summary>A DM13 stop/start broadcast frame.</summary>
    StopStartBroadcast,
    /// <summary>A DM4 freeze frame was reported for an SPN/FMI (appended last: values are persisted).</summary>
    FreezeFrameStored
}

public sealed record J1939DmEvent(
    J1939DmEventKind Kind,
    long TimestampNanoseconds,
    int Channel,
    byte SourceAddress,
    int? Spn,
    int? Fmi,
    int Occurrence,
    string Description,
    IReadOnlyList<int> FrameIndices,
    byte? TargetAddress = null,
    string DmLabel = "")
{
    public string SourceText => string.Create(CultureInfo.InvariantCulture, $"SA 0x{SourceAddress:X2}");
}

/// <summary>Lifecycle of one SPN/FMI of one source address, from the DM1 broadcasts.</summary>
public sealed record J1939DtcLifecycle(
    int Channel,
    byte SourceAddress,
    int Spn,
    int Fmi,
    long FirstSeenNanoseconds,
    long LastSeenNanoseconds,
    int Activations,
    int MaxOccurrence,
    bool ActiveAtEnd,
    IReadOnlyList<J1939DmEvent> History,
    string DmLabel = "DM1");

public sealed record J1939DmLifecycleResult(
    IReadOnlyList<J1939DmEvent> Events,
    IReadOnlyList<J1939DtcLifecycle> Dtcs,
    IReadOnlyList<DtcObservation> Observations)
{
    public static J1939DmLifecycleResult Empty { get; } = new([], [], []);
}

/// <summary>Tracks J1939 diagnostic messages over time: DM1 DTC activation, deactivation, reactivation and lamp
/// changes per source address; DM2 stored DTCs; DM3 / DM11 clear requests with their acknowledgments; DM13
/// stop/start frames; aborted multi-packet DM transfers. Multi-packet (BAM and RTS/CTS) DM1/DM2 messages are
/// reassembled with <see cref="J1939TransportAnalyzer"/>. Everything is observed evidence; a DM1 that stops
/// listing a DTC is reported as "no longer listed", never as proof that the fault is fixed.</summary>
public static class J1939DmLifecycle
{
    /// <summary>How long after a directed DM3/DM11 request an ACK/NACK is still accepted (J1939-21 allows 1.25 s).</summary>
    public const long AckWindowNanoseconds = 1_250_000_000L;

    private const int MaxEvidenceFrames = 16;

    private sealed record Message(
        long Time, int FirstFrame, int Channel, byte Sa, uint Pgn, byte[] Payload, IReadOnlyList<int> Frames);

    private sealed class SourceState
    {
        public Dictionary<(int Spn, int Fmi), int> Active = [];
        public HashSet<(int Spn, int Fmi)> EverActive = [];
        public HashSet<(int Spn, int Fmi)> Stored = [];
        public HashSet<(int Spn, int Fmi)> StoredEmission = [];
        public J1939LampStatus? Lamps;
        public long LastClearAckTime = long.MinValue;
        public string LastClearAckLabel = "";
        /// <summary>Freeze frames already reported, with the time they were reported.</summary>
        public Dictionary<string, long> FreezeFrames = [];
    }

    private sealed record PendingRequest(
        long Time, int Frame, int Channel, byte Requester, byte Target, uint Pgn, bool Answered);

    public static J1939DmLifecycleResult Analyze(
        IReadOnlyList<CanFrame> frames, Func<int, int>? sourceAt = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frames);
        var events = new List<J1939DmEvent>();
        var messages = new List<Message>();
        var transportFrames = new HashSet<int>();

        foreach (var transport in J1939TransportAnalyzer.Reassemble(frames, sourceAt))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (J1939DiagnosticDecoder.DmLabel(transport.Pgn) is not { } label) continue;
            foreach (var index in transport.FrameIndices) transportFrames.Add(index);
            var evidence = Cap(transport.FrameIndices);
            if (transport.IsComplete && transport.Payload is not null)
            {
                messages.Add(new Message(transport.StartTimestampNanoseconds,
                    transport.FrameIndices.Count > 0 ? transport.FrameIndices[0] : 0, transport.Channel,
                    transport.SourceAddress, J1939Catalog.Normalize(transport.Pgn), transport.Payload, evidence));
            }
            else if (evidence.Count > 0)
            {
                var why = transport.Status == J1939TransportStatus.Aborted
                    ? string.Create(CultureInfo.InvariantCulture, $"aborted (reason {transport.AbortReason?.ToString(CultureInfo.InvariantCulture) ?? "n/a"})")
                    : transport.Status == J1939TransportStatus.TimedOut ? "timed out" : "incomplete";
                events.Add(new J1939DmEvent(J1939DmEventKind.TransportFailed, transport.StartTimestampNanoseconds,
                    transport.Channel, transport.SourceAddress, null, null, 0,
                    $"{label} multi-packet transfer from SA 0x{transport.SourceAddress:X2} {why}", evidence,
                    TargetByte(transport.DestinationAddress), label));
            }
        }

        var requests = new List<PendingRequest>();
        var acks = new List<(long Time, int Frame, int Channel, byte From, byte To, J1939Acknowledgment Ack)>();

        for (var i = 0; i < frames.Count; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            var f = frames[i];
            if (!f.IsExtended || f.IsError || f.Flags.HasFlag(CanFrameFlags.Remote) || transportFrames.Contains(i)) continue;
            var pgn = RbgCanInsight.Dbc.J1939.ExtractPgn(f.Identifier);
            var sa = (byte)(f.Identifier & 0xFF);
            var ps = (byte)((f.Identifier >> 8) & 0xFF);
            switch (pgn)
            {
                case J1939DiagnosticDecoder.Dm1Pgn or J1939DiagnosticDecoder.Dm2Pgn or J1939DiagnosticDecoder.Dm23Pgn
                    or J1939DiagnosticDecoder.Dm12Pgn or J1939DiagnosticDecoder.Dm4Pgn:
                    messages.Add(new Message(f.TimestampNanoseconds, i, f.Channel, sa, pgn, f.GetPayload(), [i]));
                    break;
                case J1939DiagnosticDecoder.RequestPgn:
                    if (J1939DiagnosticDecoder.TryDecodeRequest(f.GetPayload(), out var wanted) &&
                        wanted is J1939DiagnosticDecoder.Dm3Pgn or J1939DiagnosticDecoder.Dm11Pgn)
                        requests.Add(new PendingRequest(f.TimestampNanoseconds, i, f.Channel, sa, ps, wanted, false));
                    break;
                case J1939DiagnosticDecoder.AcknowledgmentPgn:
                    if (J1939DiagnosticDecoder.TryDecodeAck(f.GetPayload(), out var ack) && ack is not null &&
                        ack.Pgn is J1939DiagnosticDecoder.Dm3Pgn or J1939DiagnosticDecoder.Dm11Pgn)
                        acks.Add((f.TimestampNanoseconds, i, f.Channel, sa, ps, ack));
                    break;
                case J1939DiagnosticDecoder.Dm13Pgn:
                    var raw = Convert.ToHexString(f.GetPayload());
                    events.Add(new J1939DmEvent(J1939DmEventKind.StopStartBroadcast, f.TimestampNanoseconds, f.Channel, sa,
                        null, null, 0,
                        $"DM13 stop/start broadcast from SA 0x{sa:X2} (command bytes {raw}; fields not interpreted)",
                        [i], ps, "DM13"));
                    break;
            }
        }

        AddClearEvents(events, requests, acks);

        // Messages in time order; same-instant frames keep trace order.
        var ordered = messages.OrderBy(m => m.Time).ThenBy(m => m.FirstFrame).ToArray();
        var states = new Dictionary<(int Channel, byte Sa, string Dm), SourceState>();
        var lifecycles = new Dictionary<(int Channel, byte Sa, int Spn, int Fmi, string Dm), List<J1939DmEvent>>();
        var firstLast = new Dictionary<(int Channel, byte Sa, int Spn, int Fmi, string Dm), (long First, long Last, int Activations, int MaxOcc)>();
        var observations = new List<DtcObservation>();
        var clearAckTimes = events.Where(e => e.Kind == J1939DmEventKind.ClearAcknowledged)
            .Select(e => (e.Channel, e.SourceAddress, e.TimestampNanoseconds, e.DmLabel)).ToList();

        foreach (var message in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stateLabel = message.Pgn == J1939DiagnosticDecoder.Dm12Pgn ? "DM12" : "DM1";
            if (message.Pgn == J1939DiagnosticDecoder.Dm4Pgn)
            {
                if (!states.TryGetValue((message.Channel, message.Sa, "DM1"), out var freezeState))
                {
                    freezeState = new SourceState();
                    states[(message.Channel, message.Sa, "DM1")] = freezeState;
                }
                ApplyDm4(message, freezeState, events, lifecycles, observations);
                continue;
            }
            if (!J1939DiagnosticDecoder.TryDecode(message.Pgn, message.Payload, out var decoded) || decoded is null) continue;
            if (!states.TryGetValue((message.Channel, message.Sa, stateLabel), out var state))
            {
                state = new SourceState();
                states[(message.Channel, message.Sa, stateLabel)] = state;
            }
            if (message.Pgn is J1939DiagnosticDecoder.Dm1Pgn or J1939DiagnosticDecoder.Dm12Pgn)
                ApplyDm1(message, decoded, state, events, lifecycles, firstLast, observations, clearAckTimes, stateLabel);
            else if (message.Pgn == J1939DiagnosticDecoder.Dm23Pgn)
                ApplyStored(message, decoded, state.StoredEmission, "DM23", "previously active (emission related)", events, observations);
            else
                ApplyDm2(message, decoded, state, events, observations);
        }

        // Clear acknowledgments become observations (by DM3 / DM11 target, scoped by source address).
        foreach (var e in events.Where(e => e.Kind is J1939DmEventKind.ClearAcknowledged or J1939DmEventKind.ClearRejected
                     or J1939DmEventKind.ClearUnanswered))
        {
            var kind = e.Kind switch
            {
                J1939DmEventKind.ClearAcknowledged => DtcObservationKind.ClearAcknowledged,
                J1939DmEventKind.ClearRejected => DtcObservationKind.ClearRejected,
                _ => DtcObservationKind.ClearUnanswered
            };
            // ACK comes from the ECU whose DTCs were cleared; an unanswered request names its target.
            var ecu = e.Kind == J1939DmEventKind.ClearUnanswered
                ? e.TargetAddress is { } t and not 0xFF ? EcuLabel(t) : string.Empty
                : EcuLabel(e.SourceAddress);
            observations.Add(new DtcObservation(e.TimestampNanoseconds, DtcProtocol.J1939, ecu, kind, -1, "all", null,
                e.Description, e.FrameIndices));
        }

        events.Sort((a, b) =>
        {
            var c = a.TimestampNanoseconds.CompareTo(b.TimestampNanoseconds);
            return c != 0 ? c : (a.FrameIndices.FirstOrDefault()).CompareTo(b.FrameIndices.FirstOrDefault());
        });

        var dtcs = lifecycles
            .Select(pair =>
            {
                var (first, last, activations, maxOcc) = firstLast[pair.Key];
                var state = states[(pair.Key.Channel, pair.Key.Sa, pair.Key.Dm)];
                return new J1939DtcLifecycle(pair.Key.Channel, pair.Key.Sa, pair.Key.Spn, pair.Key.Fmi, first, last,
                    activations, maxOcc, state.Active.ContainsKey((pair.Key.Spn, pair.Key.Fmi)), pair.Value, pair.Key.Dm);
            })
            .OrderBy(d => d.FirstSeenNanoseconds).ThenBy(d => d.Channel).ThenBy(d => d.SourceAddress)
            .ThenBy(d => d.Spn).ThenBy(d => d.Fmi).ThenBy(d => d.DmLabel, StringComparer.Ordinal).ToArray();
        return new J1939DmLifecycleResult(events, dtcs, observations);
    }

    public static string EcuLabel(byte sourceAddress) =>
        string.Create(CultureInfo.InvariantCulture, $"SA 0x{sourceAddress:X2}");

    private static byte? TargetByte(byte destination) => destination;

    private static IReadOnlyList<int> Cap(IReadOnlyList<int> frames) =>
        frames.Count <= MaxEvidenceFrames ? frames : frames.Take(MaxEvidenceFrames).ToArray();

    private static string DtcText(int spn, int fmi) =>
        string.Create(CultureInfo.InvariantCulture, $"SPN {spn} FMI {fmi}");

    private static void ApplyDm1(Message m, J1939DiagnosticMessage decoded, SourceState state,
        List<J1939DmEvent> events,
        Dictionary<(int, byte, int, int, string), List<J1939DmEvent>> lifecycles,
        Dictionary<(int, byte, int, int, string), (long, long, int, int)> firstLast,
        List<DtcObservation> observations,
        List<(int Channel, byte Sa, long Time, string Label)> clearAcks, string dm)
    {
        var current = decoded.Dtcs.GroupBy(d => (d.Spn, d.Fmi)).ToDictionary(g => g.Key, g => g.Last().OccurrenceCount);

        foreach (var (key, occurrence) in current)
        {
            var lifeKey = (m.Channel, m.Sa, key.Spn, key.Fmi, dm);
            if (!lifecycles.TryGetValue(lifeKey, out var history))
            {
                history = [];
                lifecycles[lifeKey] = history;
                firstLast[lifeKey] = (m.Time, m.Time, 0, 0);
            }
            var (first, _, activations, maxOcc) = firstLast[lifeKey];
            J1939DmEvent? created = null;
            if (!state.Active.TryGetValue(key, out var previousOccurrence))
            {
                var kind = state.EverActive.Contains(key) ? J1939DmEventKind.Reactivated : J1939DmEventKind.Activated;
                var verb = kind == J1939DmEventKind.Reactivated ? "became active again" : "became active";
                created = new J1939DmEvent(kind, m.Time, m.Channel, m.Sa, key.Spn, key.Fmi, occurrence,
                    $"{dm} {DtcText(key.Spn, key.Fmi)} {verb} on SA 0x{m.Sa:X2} (occurrence count {occurrence}){LampSuffix(decoded)}",
                    m.Frames, null, dm);
                activations++;
                state.EverActive.Add(key);
                observations.Add(new DtcObservation(m.Time, DtcProtocol.J1939, EcuLabel(m.Sa), DtcObservationKind.Active,
                    (key.Spn << 5) | key.Fmi, DtcText(key.Spn, key.Fmi), null,
                    $"{dm} active, occurrence count {occurrence}", m.Frames) { Memory = dm });
            }
            else if (occurrence > previousOccurrence)
            {
                created = new J1939DmEvent(J1939DmEventKind.OccurrenceIncreased, m.Time, m.Channel, m.Sa, key.Spn, key.Fmi,
                    occurrence,
                    $"{dm} {DtcText(key.Spn, key.Fmi)} occurrence count rose {previousOccurrence} -> {occurrence} on SA 0x{m.Sa:X2}",
                    m.Frames, null, dm);
                observations.Add(new DtcObservation(m.Time, DtcProtocol.J1939, EcuLabel(m.Sa), DtcObservationKind.Active,
                    (key.Spn << 5) | key.Fmi, DtcText(key.Spn, key.Fmi), null,
                    $"{dm} occurrence count {previousOccurrence} -> {occurrence}", m.Frames) { Memory = dm });
            }
            state.Active[key] = occurrence;
            if (created is not null)
            {
                events.Add(created);
                history.Add(created);
            }
            firstLast[lifeKey] = (first, m.Time, activations, Math.Max(maxOcc, occurrence));
        }

        foreach (var key in state.Active.Keys.Where(k => !current.ContainsKey(k)).OrderBy(k => k.Spn).ThenBy(k => k.Fmi).ToArray())
        {
            var lifeKey = (m.Channel, m.Sa, key.Spn, key.Fmi, dm);
            var cause = clearAcks.Any(a => a.Channel == m.Channel && a.Sa == m.Sa && a.Time <= m.Time &&
                                          m.Time - a.Time <= 5_000_000_000L)
                ? " after a clear acknowledgment from this ECU"
                : string.Empty;
            var ev = new J1939DmEvent(J1939DmEventKind.Deactivated, m.Time, m.Channel, m.Sa, key.Spn, key.Fmi,
                state.Active[key],
                $"{dm} {DtcText(key.Spn, key.Fmi)} is no longer listed by SA 0x{m.Sa:X2}{cause}", m.Frames, null, dm);
            events.Add(ev);
            lifecycles[lifeKey].Add(ev);
            var (first, _, activations, maxOcc) = firstLast[lifeKey];
            firstLast[lifeKey] = (first, m.Time, activations, maxOcc);
            observations.Add(new DtcObservation(m.Time, DtcProtocol.J1939, EcuLabel(m.Sa), DtcObservationKind.Inactive,
                (key.Spn << 5) | key.Fmi, DtcText(key.Spn, key.Fmi), null, $"{dm} no longer lists the DTC", m.Frames)
            { Memory = dm });
            state.Active.Remove(key);
        }

        AddLampEvents(m, decoded, state, events, dm);
    }

    /// <summary>True when a DM3 or DM11 request to this ECU (or to all) was sent after <paramref name="since"/> and the
    /// ECU did not reject it. An unanswered request counts: ECUs need not answer a global one.</summary>
    private static bool ClearedSince(IReadOnlyList<J1939DmEvent> events, int channel, byte sa, long since, long until) =>
        events.Any(request => request.Kind == J1939DmEventKind.ClearRequested && request.Channel == channel &&
            (request.TargetAddress == 0xFF || request.TargetAddress == sa) &&
            request.TimestampNanoseconds > since && request.TimestampNanoseconds <= until &&
            !events.Any(answer => answer.Kind == J1939DmEventKind.ClearRejected && answer.Channel == channel &&
                answer.SourceAddress == sa && answer.DmLabel == request.DmLabel &&
                answer.TimestampNanoseconds - request.TimestampNanoseconds is >= 0 and <= AckWindowNanoseconds));

    /// <summary>DM4 freeze frame: reported once per distinct SPN/FMI + data per source, and again when it is stored
    /// after a DM3 / DM11 clear. It joins the history of the
    /// DM1 lifecycle of the same SPN/FMI when that exists; otherwise the event says there was no DM1 evidence.</summary>
    private static void ApplyDm4(Message m, SourceState state, List<J1939DmEvent> events,
        Dictionary<(int, byte, int, int, string), List<J1939DmEvent>> lifecycles, List<DtcObservation> observations)
    {
        if (!J1939DmDecoders.TryDecodeDm4(m.Payload, out var frame) || frame is null) return;
        var dtc = frame.Dtc;
        if (dtc.Spn == 0 && dtc.Fmi == 0 && dtc.OccurrenceCount == 0) return; // "no freeze frame" answer
        var identity = string.Create(CultureInfo.InvariantCulture,
            $"{dtc.Spn}/{dtc.Fmi}/{Convert.ToHexString(frame.Data)}");
        if (state.FreezeFrames.TryGetValue(identity, out var reported) &&
            !ClearedSince(events, m.Channel, m.Sa, reported, m.Time)) return;
        state.FreezeFrames[identity] = m.Time;
        var linked = lifecycles.TryGetValue((m.Channel, m.Sa, dtc.Spn, dtc.Fmi, "DM1"), out var history);
        var ev = new J1939DmEvent(J1939DmEventKind.FreezeFrameStored, m.Time, m.Channel, m.Sa, dtc.Spn, dtc.Fmi,
            dtc.OccurrenceCount,
            $"DM4 freeze frame stored for {DtcText(dtc.Spn, dtc.Fmi)} on SA 0x{m.Sa:X2} ({frame.Data.Length} data byte(s), not interpreted)" +
            (linked ? " - linked to the DM1 lifecycle of this DTC" : " - no matching DM1 lifecycle observed"),
            m.Frames, null, "DM4");
        events.Add(ev);
        if (linked) history!.Add(ev);
        observations.Add(new DtcObservation(m.Time, DtcProtocol.J1939, EcuLabel(m.Sa), DtcObservationKind.Reported,
            (dtc.Spn << 5) | dtc.Fmi, DtcText(dtc.Spn, dtc.Fmi), null, "DM4 freeze frame", m.Frames) { Memory = "DM4" });
    }

    private static string LampSuffix(J1939DiagnosticMessage d)
    {
        var lamps = new List<string>();
        if (d.Lamps.MalfunctionIndicator == J1939LampState.On) lamps.Add("MIL on");
        if (d.Lamps.RedStop == J1939LampState.On) lamps.Add("red stop lamp on");
        if (d.Lamps.AmberWarning == J1939LampState.On) lamps.Add("amber warning lamp on");
        if (d.Lamps.Protect == J1939LampState.On) lamps.Add("protect lamp on");
        return lamps.Count == 0 ? string.Empty : " · " + string.Join(", ", lamps);
    }

    private static void AddLampEvents(Message m, J1939DiagnosticMessage decoded, SourceState state, List<J1939DmEvent> events, string dm)
    {
        var now = decoded.Lamps;
        if (state.Lamps is { } was)
        {
            void Check(string name, J1939LampState before, J1939LampState after)
            {
                if (before == after) return;
                events.Add(new J1939DmEvent(J1939DmEventKind.LampChanged, m.Time, m.Channel, m.Sa, null, null, 0,
                    $"{dm} {name} lamp of SA 0x{m.Sa:X2}: {before} -> {after}", m.Frames, null, dm));
            }
            Check("malfunction indicator", was.MalfunctionIndicator, now.MalfunctionIndicator);
            Check("red stop", was.RedStop, now.RedStop);
            Check("amber warning", was.AmberWarning, now.AmberWarning);
            Check("protect", was.Protect, now.Protect);
        }
        state.Lamps = now;
    }

    private static void ApplyDm2(Message m, J1939DiagnosticMessage decoded, SourceState state,
        List<J1939DmEvent> events, List<DtcObservation> observations) =>
        ApplyStored(m, decoded, state.Stored, "DM2", "previously active", events, observations);

    /// <summary>Shared stored-DTC tracking for DM2 and DM23: reports DTCs that appear in the list and DTCs that
    /// an earlier list of the same source no longer contains.</summary>
    private static void ApplyStored(Message m, J1939DiagnosticMessage decoded, HashSet<(int Spn, int Fmi)> stored,
        string label, string meaning, List<J1939DmEvent> events, List<DtcObservation> observations)
    {
        var current = decoded.Dtcs.Select(d => (d.Spn, d.Fmi)).ToHashSet();
        foreach (var key in current.OrderBy(k => k.Spn).ThenBy(k => k.Fmi))
        {
            if (!stored.Add(key)) continue;
            events.Add(new J1939DmEvent(J1939DmEventKind.StoredReported, m.Time, m.Channel, m.Sa, key.Spn, key.Fmi,
                decoded.Dtcs.First(d => (d.Spn, d.Fmi) == key).OccurrenceCount,
                $"{label} lists {DtcText(key.Spn, key.Fmi)} as {meaning} on SA 0x{m.Sa:X2}", m.Frames, null, label));
            observations.Add(new DtcObservation(m.Time, DtcProtocol.J1939, EcuLabel(m.Sa), DtcObservationKind.Reported,
                (key.Spn << 5) | key.Fmi, DtcText(key.Spn, key.Fmi), null, $"{label} {meaning}", m.Frames)
            { Memory = label });
        }
        foreach (var key in stored.Where(k => !current.Contains(k)).OrderBy(k => k.Spn).ThenBy(k => k.Fmi).ToArray())
        {
            events.Add(new J1939DmEvent(J1939DmEventKind.StoredDisappeared, m.Time, m.Channel, m.Sa, key.Spn, key.Fmi, 0,
                $"{label} of SA 0x{m.Sa:X2} no longer lists {DtcText(key.Spn, key.Fmi)}", m.Frames, null, label));
            stored.Remove(key);
        }
    }

    /// <summary>J1939-21 sends ACK/NACK to the global address and names the acknowledged node in byte 5, so an answer
    /// counts when it is addressed to the requester or is global and names the requester.</summary>
    private static bool AcknowledgesRequester(
        (long Time, int Frame, int Channel, byte From, byte To, J1939Acknowledgment Ack) a, byte requester) =>
        a.To == requester || (a.To == 0xFF && a.Ack.AddressAcknowledged == requester);

    private static void AddClearEvents(List<J1939DmEvent> events, List<PendingRequest> requests,
        List<(long Time, int Frame, int Channel, byte From, byte To, J1939Acknowledgment Ack)> acks)
    {
        var used = new HashSet<int>();
        foreach (var request in requests.OrderBy(r => r.Time).ThenBy(r => r.Frame))
        {
            var label = request.Pgn == J1939DiagnosticDecoder.Dm3Pgn ? "DM3" : "DM11";
            var meaning = request.Pgn == J1939DiagnosticDecoder.Dm3Pgn
                ? "clear previously active DTCs" : "clear active DTCs";
            var global = request.Target == 0xFF;
            var to = global ? "all nodes" : $"SA 0x{request.Target:X2}";
            events.Add(new J1939DmEvent(J1939DmEventKind.ClearRequested, request.Time, request.Channel, request.Requester,
                null, null, 0, $"{label} request ({meaning}) from SA 0x{request.Requester:X2} to {to}",
                [request.Frame], request.Target, label));

            var matches = acks.Where(a => a.Channel == request.Channel && a.Frame > request.Frame &&
                                          a.Time - request.Time is >= 0 and <= AckWindowNanoseconds &&
                                          a.Ack.Pgn == request.Pgn && AcknowledgesRequester(a, request.Requester) &&
                                          (global || a.From == request.Target)).ToArray();
            foreach (var a in matches)
            {
                used.Add(a.Frame);
                var positive = a.Ack.IsPositive;
                var kind = positive ? J1939DmEventKind.ClearAcknowledged : J1939DmEventKind.ClearRejected;
                var outcome = positive ? "acknowledged (ACK)" : a.Ack.Control switch
                {
                    J1939AckControl.Negative => "rejected (NACK)",
                    J1939AckControl.AccessDenied => "rejected (access denied)",
                    J1939AckControl.CannotRespond => "not performed (cannot respond)",
                    _ => "answered with an unknown control byte"
                };
                events.Add(new J1939DmEvent(kind, a.Time, request.Channel, a.From, null, null, 0,
                    $"{label} request {outcome} by SA 0x{a.From:X2}", [a.Frame, request.Frame], request.Requester, label));
            }
            // A directed request must be answered; ECUs are not required to answer a global one, so there the
            // result is just unknown.
            if (matches.Length == 0)
            {
                var text = global
                    ? $"{label} global request got no ACK/NACK; ECUs need not answer, so the result is unknown"
                    : $"{label} request to SA 0x{request.Target:X2} got no ACK/NACK within {AckWindowNanoseconds / 1_000_000} ms; result unknown";
                events.Add(new J1939DmEvent(J1939DmEventKind.ClearUnanswered, request.Time, request.Channel, request.Requester,
                    null, null, 0, text, [request.Frame], request.Target, label));
            }
        }
    }
}
