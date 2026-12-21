using System.Globalization;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Diagnostics.Obd;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis;

/// <summary>Coarse outcome class of a conversation, for filtering without parsing text.</summary>
public enum ConversationOutcomeKind { Ok, Negative, NoResponse, SuppressedResponse, Malformed, Orphan }

/// <summary>One line of the unified diagnostic list, regardless of protocol (UDS, OBD, J1939 DM1/DM2).</summary>
/// <param name="OutcomeText">"OK", "Negative: &lt;NRC name&gt;", "No response", "Malformed" or an
/// explicit orphan/suppressed text.</param>
/// <param name="DtcCount">Number of DTCs actually decoded from the messages (0 for a ReadDTC that
/// reported none, so <see cref="HasDtc"/> can be true while this is 0).</param>
/// <param name="NegativeResponseCode">The NRC for negative outcomes, taken from the decoded data
/// (never parsed back from <paramref name="OutcomeText"/>).</param>
public sealed record DiagnosticConversation(
    int Sequence,
    long TimestampNanoseconds,
    RecognitionProtocol Protocol,
    string Ecu,
    string Service,
    string Subject,
    string OutcomeText,
    DiagnosticRecognition Recognition,
    IReadOnlyList<int> FrameIndices,
    DiagnosticTransaction? Transaction,
    ConversationOutcomeKind OutcomeKind = ConversationOutcomeKind.Ok,
    byte? NegativeResponseCode = null,
    string? NegativeResponseName = null,
    bool HasDtc = false,
    int DtcCount = 0)
{
    /// <summary>Catalog-sourced interpretation (names, decoded values, NRC meaning, session / security level) with
    /// "[source: CDD|ODX|DTC table|ISO]" tags; empty until <see cref="CatalogConversationAnnotator"/> ran.</summary>
    public string CatalogText { get; init; } = string.Empty;
    /// <summary>Distinct source tags of <see cref="CatalogText"/>, for example "CDD, ISO".</summary>
    public string CatalogSources { get; init; } = string.Empty;
    /// <summary>ECU jobs of a loaded ODX whose declared service sequence equals this conversation's neighbourhood
    /// (observed evidence only, not proof that a tester ran the job).</summary>
    public IReadOnlyList<string> PossibleJobs { get; init; } = [];
    /// <summary>Packet numbers (1-based position in the pcap) of a conversation that came from a DoIP capture.
    /// Such a conversation has no CAN frame, so <see cref="FrameIndices"/> is empty and jump-to-frame is disabled;
    /// the UI shows these as "pcap #N". Empty for CAN conversations.</summary>
    public IReadOnlyList<int> PcapPackets { get; init; } = [];
    /// <summary>True when the conversation was read from an Ethernet / DoIP capture.</summary>
    public bool IsDoip => PcapPackets.Count > 0;
}

public static class DiagnosticConversationBuilder
{
    private const int MaxSubjectDtcs = 6;

    public static IReadOnlyList<DiagnosticConversation> Build(
        IReadOnlyList<CanFrame> frames,
        IReadOnlyList<DiagnosticTransaction> udsTransactions,
        Func<int, int>? sourceAt = null,
        CancellationToken cancellationToken = default,
        IReadOnlyList<ObdTransaction>? obdTransactions = null,
        IReadOnlyList<RbgCanInsight.DiagData.DidCatalog>? catalogs = null)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(udsTransactions);
        cancellationToken.ThrowIfCancellationRequested();

        var list = new List<DiagnosticConversation>();

        // A caller that already decoded the OBD traffic (see DiagnosticPrescan) passes it in: same result, one pass less.
        var obd = obdTransactions ?? ObdDecoder.Decode(frames, cancellationToken: cancellationToken);
        var obdFrames = new HashSet<int>();
        foreach (var transaction in obd)
        {
            foreach (var index in transaction.FrameIndices)
                obdFrames.Add(index);
            list.Add(FromObd(transaction));
        }

        foreach (var transaction in udsTransactions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // The same request/response pair must not appear twice when both decoders read it.
            if (obdFrames.Count > 0 && transaction.FrameIndices.Any(obdFrames.Contains))
                continue;
            list.Add(FromUds(transaction));
        }

        list.AddRange(BuildJ1939(frames, sourceAt, cancellationToken));

        var ordered = list
            .OrderBy(c => c.TimestampNanoseconds)
            .ThenBy(c => c.FrameIndices.Count > 0 ? c.FrameIndices[0] : int.MaxValue)
            .Select((c, i) => c with { Sequence = i + 1 })
            .ToArray();
        // Loaded CDD/ODX files add catalog-sourced names, values, NRC meaning and possible ECU jobs.
        return CatalogConversationAnnotator.Annotate(ordered, catalogs);
    }

    // ------------------------------------------------------------------ UDS

    private static DiagnosticConversation FromUds(DiagnosticTransaction t)
    {
        var decoded = t.Decoded;
        var nrc = NrcOf(t);
        string outcome;
        ConversationOutcomeKind kind;
        string? nrcName = nrc is { } code ? UdsServiceDecoder.NrcName(code) : null;
        switch (t.Outcome)
        {
            case DiagnosticOutcome.Positive:
                (outcome, kind) = ("OK", ConversationOutcomeKind.Ok);
                break;
            case DiagnosticOutcome.Negative:
                (outcome, kind) = (nrcName is null ? "Negative" : $"Negative: {nrcName}", ConversationOutcomeKind.Negative);
                break;
            case DiagnosticOutcome.NoResponse:
                (outcome, kind) = ("No response", ConversationOutcomeKind.NoResponse);
                break;
            case DiagnosticOutcome.SuppressedResponse:
                (outcome, kind) = ("No response expected (suppressed by request)", ConversationOutcomeKind.SuppressedResponse);
                break;
            case DiagnosticOutcome.OrphanResponse:
                (outcome, kind) = (nrcName is null
                    ? "Orphan response (no request seen)"
                    : $"Orphan response (negative: {nrcName}, no request seen)", ConversationOutcomeKind.Orphan);
                break;
            default:
                (outcome, kind) = ("Malformed", ConversationOutcomeKind.Malformed);
                break;
        }

        var subject = decoded.ObjectText;
        if (string.IsNullOrWhiteSpace(subject))
            subject = decoded.RequestSummary ?? string.Empty;
        if (decoded.Dtcs.Count > 0)
        {
            var codes = string.Join(", ", decoded.Dtcs.Take(MaxSubjectDtcs).Select(d => d.CodeText));
            var more = decoded.Dtcs.Count > MaxSubjectDtcs ? $" (+{decoded.Dtcs.Count - MaxSubjectDtcs} more)" : "";
            subject = $"{subject} · {decoded.Dtcs.Count} DTC(s): {codes}{more}";
        }

        var recognition = t.Recognition ?? new DiagnosticRecognition(
            RecognitionConfidence.Hypothetical, RecognitionProtocol.Uds, RecognitionAddressing.Normal,
            RecognitionReasons.PayloadShapeOnly);
        return new DiagnosticConversation(
            0, t.StartTimestampNanoseconds, recognition.Protocol, t.Endpoint.Ecu, decoded.ServiceName,
            subject, outcome, recognition, t.FrameIndices, t,
            kind, nrc, nrcName, HasDtc: decoded.ServiceId == 0x19 || decoded.Dtcs.Count > 0,
            DtcCount: decoded.Dtcs.Count);
    }

    /// <summary>The NRC of a negative transaction, from the decoder or, failing that, from the
    /// last 0x7F response payload (also valid for orphan responses without a request).</summary>
    private static byte? NrcOf(DiagnosticTransaction t)
    {
        if (t.Decoded.NegativeResponseCode is { } decoded)
            return decoded;
        for (var i = t.Responses.Count - 1; i >= 0; i--)
        {
            var p = t.Responses[i].Payload;
            if (p.Length >= 3 && p[0] == 0x7F && p[2] != 0x78)
                return p[2];
        }
        return null;
    }

    // ------------------------------------------------------------------ OBD

    private static DiagnosticConversation FromObd(ObdTransaction t)
    {
        var anchor = t.Request is { } req
            ? (req.Identifier, req.IsExtended)
            : (t.Responses[0].ResponderId, t.Responses[0].IsExtended);
        var final = t.Responses.LastOrDefault(r => !r.IsPending);

        var subject = ObdSubject(t);
        string outcome;
        ConversationOutcomeKind kind;
        byte? nrc = null;
        string? nrcName = null;
        switch (t.Outcome)
        {
            case ObdOutcome.Positive:
                (outcome, kind) = ("OK", ConversationOutcomeKind.Ok);
                break;
            case ObdOutcome.Negative:
                nrc = final?.NegativeResponseCode;
                nrcName = final?.NegativeResponseName;
                (outcome, kind) = (string.IsNullOrEmpty(nrcName) ? "Negative" : $"Negative: {nrcName}",
                    ConversationOutcomeKind.Negative);
                break;
            case ObdOutcome.Orphan:
                var orphan = t.Responses[0];
                if (orphan.IsNegative)
                {
                    nrc = orphan.NegativeResponseCode;
                    nrcName = orphan.NegativeResponseName;
                }
                (outcome, kind) = (string.IsNullOrEmpty(nrcName)
                    ? "Orphan response (no request seen)"
                    : $"Orphan response (negative: {nrcName}, no request seen)", ConversationOutcomeKind.Orphan);
                break;
            default:
                (outcome, kind) = ("No response", ConversationOutcomeKind.NoResponse);
                break;
        }

        var recognition = new DiagnosticRecognition(
            RecognitionConfidence.Confirmed, RecognitionProtocol.Obd,
            anchor.IsExtended ? RecognitionAddressing.NormalFixed : RecognitionAddressing.Normal,
            RecognitionReasons.ObdIdentifier);
        var hasDtc = t.Mode is 0x03 or 0x07 or 0x0A || t.Responses.Any(r => r.Dtcs.Count > 0);
        return new DiagnosticConversation(
            0, t.StartTimestampNanoseconds, RecognitionProtocol.Obd, ObdEcu(t), ObdPidCatalog.ModeName(t.Mode),
            subject, outcome, recognition, t.FrameIndices, null, kind, nrc, nrcName, hasDtc,
            t.Responses.Where(r => !r.IsPending && !r.IsNegative).Sum(r => r.Dtcs.Count));
    }

    private static string ObdEcu(ObdTransaction t)
    {
        var responder = t.Responses.FirstOrDefault(r => !r.IsPending) ?? t.Responses.FirstOrDefault();
        if (responder is not null)
            return responder.IsExtended
                ? $"0x{responder.ResponderAddress:X2}"
                : $"ECU {responder.ResponderAddress:X1}";
        return t.Request is { IsFunctional: true } ? "Functional broadcast" : $"ID 0x{t.Request?.Identifier:X}";
    }

    private static string ObdSubject(ObdTransaction t)
    {
        var response = t.Responses.FirstOrDefault(r => !r.IsPending && !r.IsNegative);
        if (t.Mode is 0x03 or 0x07 or 0x0A)
        {
            var dtcs = response?.Dtcs ?? [];
            return dtcs.Count == 0
                ? (t.Outcome == ObdOutcome.Positive ? "No DTCs" : ObdPidCatalog.ModeName(t.Mode))
                : $"{dtcs.Count} DTC(s): " + string.Join(", ", dtcs.Take(MaxSubjectDtcs).Select(d => d.Code));
        }
        if (t.Mode == 0x04)
            return "Clear DTCs";
        if (t.Pid is not { } pid)
            return ObdPidCatalog.ModeName(t.Mode);
        var value = response?.Values.FirstOrDefault(v => v.Pid == pid);
        if (value is { Test: not null })
            return ObdValueText.Describe(value);
        if (!ObdPidCatalog.TryGet(t.Mode, pid, out var def))
            return $"PID 0x{pid:X2}";
        if (value is { Readiness: not null })
            return ObdValueText.Describe(value);
        return value is { IsKnown: true } && !string.IsNullOrWhiteSpace(value.Text)
            ? $"{def.Name} = {value.Text}"
            : def.Name;
    }

    // ------------------------------------------------------------------ J1939 DM1 / DM2

    private sealed class DmEntry
    {
        public required DiagnosticConversation Conversation;
        public required string Signature;
        public int Repeats = 1;
    }

    private static IEnumerable<DiagnosticConversation> BuildJ1939(
        IReadOnlyList<CanFrame> frames, Func<int, int>? sourceAt, CancellationToken cancellationToken)
    {
        var entries = new List<DmEntry>();
        var lastBySender = new Dictionary<(int Channel, int Source, byte Sa, uint Pgn), DmEntry>();

        void Add(int channel, int physicalSource, byte sa, uint pgn, byte[]? payload, bool complete,
            IReadOnlyList<int> frameIndices, long timestamp, string reason, J1939TransportMessage? transport)
        {
            var signature = payload is null ? "malformed:" + string.Join(",", frameIndices)
                : Convert.ToHexString(payload);
            var key = (channel, physicalSource, sa, pgn);
            // A periodic broadcast that repeats identical content stays one line (with a count).
            if (payload is not null && lastBySender.TryGetValue(key, out var previous) &&
                previous.Signature == signature)
            {
                previous.Repeats++;
                return;
            }
            var conversation = BuildDm(pgn, sa, payload, complete, frameIndices, timestamp, reason);
            var entry = new DmEntry { Conversation = conversation, Signature = signature };
            entries.Add(entry);
            lastBySender[key] = entry;
        }

        // Transport sessions first so their frames are not also treated as single-frame DM1/DM2.
        var transportFrames = new HashSet<int>();
        foreach (var message in J1939TransportAnalyzer.Reassemble(frames, sourceAt))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (message.Pgn is not (J1939DiagnosticDecoder.Dm1Pgn or J1939DiagnosticDecoder.Dm2Pgn))
                continue;
            foreach (var index in message.FrameIndices)
                transportFrames.Add(index);
            var physical = sourceAt?.Invoke(message.FrameIndices.Count > 0 ? message.FrameIndices[0] : 0) ?? 0;
            var reason = message.Kind switch
            {
                J1939TransportKind.Bam => "BAM multi-packet",
                J1939TransportKind.Etp => "ETP multi-packet",
                _ => "RTS/CTS multi-packet"
            };
            Add(message.Channel, physical, message.SourceAddress, message.Pgn,
                message.IsComplete ? message.Payload : null, message.IsComplete,
                message.FrameIndices, message.StartTimestampNanoseconds, reason, message);
        }

        for (var i = 0; i < frames.Count; i++)
        {
            if ((i & 4095) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var f = frames[i];
            if (!f.IsExtended || f.IsError || f.Flags.HasFlag(CanFrameFlags.Remote) || transportFrames.Contains(i))
                continue;
            var pgn = RbgCanInsight.Dbc.J1939.ExtractPgn(f.Identifier);
            if (pgn is not (J1939DiagnosticDecoder.Dm1Pgn or J1939DiagnosticDecoder.Dm2Pgn))
                continue;
            var physical = sourceAt?.Invoke(i) ?? 0;
            var payload = f.GetPayload();
            Add(f.Channel, physical, (byte)(f.Identifier & 0xFF), pgn,
                J1939DiagnosticDecoder.TryDecode(pgn, payload, out _) ? payload : null, true,
                [i], f.TimestampNanoseconds, "single frame", null);
        }

        foreach (var entry in entries)
        {
            var c = entry.Conversation;
            yield return entry.Repeats > 1 ? c with { Subject = $"{c.Subject} \u00b7 repeated {entry.Repeats}\u00d7" } : c;
        }
    }

    private static DiagnosticConversation BuildDm(
        uint pgn, byte sa, byte[]? payload, bool complete, IReadOnlyList<int> frameIndices,
        long timestamp, string how)
    {
        var isDm1 = pgn == J1939DiagnosticDecoder.Dm1Pgn;
        var label = isDm1 ? "DM1" : "DM2";
        var service = isDm1 ? "DM1 (active DTCs)" : "DM2 (previously active DTCs)";
        var recognition = new DiagnosticRecognition(
            RecognitionConfidence.Confirmed, RecognitionProtocol.J1939Dm, RecognitionAddressing.J1939,
            isDm1 ? RecognitionReasons.J1939Dm1 : RecognitionReasons.J1939Dm2);
        var ecu = $"SA 0x{sa:X2}";

        J1939DiagnosticMessage? message = null;
        if (payload is null || !J1939DiagnosticDecoder.TryDecode(pgn, payload, out message) || message is null)
        {
            var why = complete ? "payload could not be decoded" : $"incomplete {how}";
            return new DiagnosticConversation(0, timestamp, RecognitionProtocol.J1939Dm, ecu, service,
                $"{label}: {why}", "Malformed", recognition, frameIndices, null,
                ConversationOutcomeKind.Malformed);
        }

        var noun = isDm1 ? "active" : "previously active";
        string subject;
        if (message.Dtcs.Count == 0)
        {
            subject = isDm1 ? "DM1: No active DTCs" : "DM2: No previously active DTCs";
        }
        else
        {
            var list = string.Join(", ", message.Dtcs.Take(MaxSubjectDtcs).Select(d =>
                string.Create(CultureInfo.InvariantCulture, $"SPN {d.Spn} FMI {d.Fmi}")));
            var more = message.Dtcs.Count > MaxSubjectDtcs ? $" (+{message.Dtcs.Count - MaxSubjectDtcs} more)" : "";
            subject = $"{label}: {message.Dtcs.Count} {noun} DTC(s) \u2014 {list}{more}";
        }
        if (message.Lamps.MalfunctionIndicator == J1939LampState.On)
            subject += " \u00b7 MIL on";
        if (message.Lamps.RedStop == J1939LampState.On)
            subject += " \u00b7 red stop lamp on";

        return new DiagnosticConversation(0, timestamp, RecognitionProtocol.J1939Dm, ecu, service, subject,
            "OK", recognition, frameIndices, null, ConversationOutcomeKind.Ok, HasDtc: message.Dtcs.Count > 0,
            DtcCount: message.Dtcs.Count);
    }
}
