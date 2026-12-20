using System.Globalization;

namespace RbgCanInsight.Diagnostics;

/// <summary>The ECU a diagnostic answer came from: the channel and the identifier it responded on.</summary>
public readonly record struct DiagnosticEcuKey(int Channel, uint ResponseIdentifier)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"ECU 0x{ResponseIdentifier:X}{(Channel > 0 ? $" (CAN {Channel})" : string.Empty)}");
}

public enum DynamicDidSourceKind { ByIdentifier, ByMemoryAddress }

/// <summary>One element of a dynamically defined data identifier (service 0x2C).</summary>
public sealed record DynamicDidSource(
    DynamicDidSourceKind Kind,
    int Size,
    /// <summary>Source DID for <see cref="DynamicDidSourceKind.ByIdentifier"/>.</summary>
    int SourceDid = 0,
    /// <summary>1-based start position inside the source DID's data (by identifier).</summary>
    int Position = 0,
    /// <summary>Start address (by memory address).</summary>
    ulong Address = 0,
    int AddressBytes = 0)
{
    public string Text => Kind == DynamicDidSourceKind.ByIdentifier
        ? string.Create(CultureInfo.InvariantCulture, $"DID 0x{SourceDid:X4} byte {Position}, {Size} byte(s)")
        : string.Create(CultureInfo.InvariantCulture, $"memory 0x{Address:X}, {Size} byte(s)");
}

public sealed record DynamicDidDefinition(
    DiagnosticEcuKey Ecu,
    int Did,
    IReadOnlyList<DynamicDidSource> Sources,
    long TimestampNanoseconds,
    int FrameIndex)
{
    public int TotalLength => Sources.Sum(s => s.Size);
}

public enum DynamicDidEventKind { DefinedByIdentifier, DefinedByMemory, Cleared, ClearedAll }

public sealed record DynamicDidEvent(
    DiagnosticEcuKey Ecu, DynamicDidEventKind Kind, int Did, int AddedSources, long TimestampNanoseconds, int FrameIndex);

/// <summary>One slice of the data of a dynamic DID read, attributed to the source it came from.</summary>
public sealed record DynamicDidSlice(DynamicDidSource Source, int Offset, byte[] Data, bool IsTruncated);

/// <summary>A positive 0x22 read of a dynamically defined DID, split into the defined sources.</summary>
public sealed record DynamicDidRead(
    DiagnosticEcuKey Ecu,
    int Did,
    long TimestampNanoseconds,
    int FrameIndex,
    DynamicDidDefinition? Definition,
    byte[] Data,
    IReadOnlyList<DynamicDidSlice> Slices,
    bool IsComplete,
    string Note);

public enum PeriodicRate { Stop = 0x04, Slow = 0x01, Medium = 0x02, Fast = 0x03 }

/// <summary>A service 0x2A schedule change confirmed by a positive response. <see cref="PeriodicDidBytes"/> are the
/// 1-byte identifiers (low byte of 0xF2xx); for a stop request without identifiers the list is empty (all).</summary>
public sealed record PeriodicDidEvent(
    DiagnosticEcuKey Ecu, byte RawRate, IReadOnlyList<byte> PeriodicDidBytes, long TimestampNanoseconds, int FrameIndex)
{
    public bool IsStop => RawRate == (byte)PeriodicRate.Stop;
    public string RateText => RawRate switch
    {
        0x01 => "slow",
        0x02 => "medium",
        0x03 => "fast",
        0x04 => "stop sending",
        _ => $"rate 0x{RawRate:X2}"
    };
}

public sealed record DynamicDidAnalysis(
    IReadOnlyList<DynamicDidEvent> Events,
    IReadOnlyList<DynamicDidRead> Reads,
    IReadOnlyList<PeriodicDidEvent> Periodic,
    IReadOnlyList<string> Issues);

/// <summary>
/// Tracks dynamically defined data identifiers (service 0x2C: define by identifier / by memory address / clear) and
/// periodic data identifier schedules (0x2A) from reassembled messages and decodes later 0x22 reads of a dynamic DID
/// as the concatenation of its sources. Only definitions confirmed by a positive response count; a read of a dynamic
/// DID whose definition was not observed is reported as such and not decoded.
/// </summary>
public static class DynamicDidTracker
{
    private const long MaxRequestAgeNanoseconds = 5_000_000_000L;

    public static DynamicDidAnalysis Analyze(IReadOnlyList<IsoTpMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var events = new List<DynamicDidEvent>();
        var reads = new List<DynamicDidRead>();
        var periodic = new List<PeriodicDidEvent>();
        var issues = new List<string>();
        var definitions = new Dictionary<(DiagnosticEcuKey, int), List<DynamicDidSource>>();
        // Open requests per (channel, SID); a response is paired by ECU addressing (request target <-> response
        // source) as UdsTransactionAnalyzer does, so concurrent requests to two ECUs cannot be crossed.
        var pending = new Dictionary<(int Channel, byte Sid), List<IsoTpMessage>>();
        var learnedRoutes = new Dictionary<(int Channel, uint ResponseId, bool Ext), uint>();

        foreach (var message in messages.Where(m => m.IsComplete && m.Payload.Length >= 1)
                     .OrderBy(m => m.StartTimestampNanoseconds))
        {
            var payload = message.Payload;
            var sid = payload[0];
            if (sid is 0x2C or 0x22 or 0x2A)
            {
                if (!pending.TryGetValue((message.Channel, sid), out var open))
                    pending[(message.Channel, sid)] = open = [];
                // A repeated request on the same identifier supersedes the earlier unanswered one.
                open.RemoveAll(r => r.Identifier == message.Identifier && r.IsExtended == message.IsExtended);
                open.Add(message);
                continue;
            }
            byte requestSid;
            if (sid is 0x6C or 0x62 or 0x6A)
                requestSid = (byte)(sid - 0x40);
            else if (sid == 0x7F && payload.Length >= 3 && payload[1] is 0x2C or 0x22 or 0x2A)
            {
                // NRC 0x78 (responsePending) is not final: the positive response still answers the request.
                if (payload[2] != 0x78) TakeRequest(pending, learnedRoutes, message, payload[1], remember: false);
                continue;
            }
            else
                continue;

            var request = TakeRequest(pending, learnedRoutes, message, requestSid, remember: true);
            if (request is null ||
                request.Identifier == message.Identifier && request.IsExtended == message.IsExtended ||
                message.StartTimestampNanoseconds < request.EndTimestampNanoseconds ||
                message.StartTimestampNanoseconds - request.EndTimestampNanoseconds > MaxRequestAgeNanoseconds)
                continue;

            var ecu = new DiagnosticEcuKey(message.Channel, message.Identifier);
            var frame = message.FrameIndices.Count > 0 ? message.FrameIndices[0] : -1;
            switch (requestSid)
            {
                case 0x2C:
                    ApplyDefinition(ecu, request.Payload, payload, message, frame, definitions, events, issues);
                    break;
                case 0x2A:
                    ApplyPeriodic(ecu, request.Payload, message, frame, periodic);
                    break;
                case 0x22:
                    CollectReads(ecu, request.Payload, payload, message, frame, definitions, reads, issues);
                    break;
            }
        }
        return new DynamicDidAnalysis(events, reads, periodic, issues);
    }

    /// <summary>Removes and returns the open request this response answers: addressing-compatible (request target
    /// matches response source), within the age window, preferring a route already learned for this responder and
    /// otherwise the most recent candidate.</summary>
    private static IsoTpMessage? TakeRequest(Dictionary<(int Channel, byte Sid), List<IsoTpMessage>> pending,
        Dictionary<(int Channel, uint ResponseId, bool Ext), uint> learnedRoutes, IsoTpMessage response, byte sid,
        bool remember)
    {
        if (!pending.TryGetValue((response.Channel, sid), out var open) || open.Count == 0) return null;
        var routeKey = (response.Channel, response.Identifier, response.IsExtended);
        var hasLearned = learnedRoutes.TryGetValue(routeKey, out var learnedRequestId);
        var candidates = open.Where(r =>
            r.Identifier != response.Identifier &&
            UdsTransactionAnalyzer.EndpointsCompatible(r, response, []) &&
            response.StartTimestampNanoseconds >= r.EndTimestampNanoseconds &&
            response.StartTimestampNanoseconds - r.EndTimestampNanoseconds <= MaxRequestAgeNanoseconds).ToList();
        if (hasLearned && candidates.Any(r => r.Identifier == learnedRequestId))
            candidates = candidates.Where(r => r.Identifier == learnedRequestId).ToList();
        else
        {
            // Prefer requests whose identifier is not already known to be answered by a different responder.
            var unclaimed = candidates.Where(r => !learnedRoutes.Any(l =>
                l.Key.Channel == r.Channel && l.Value == r.Identifier && l.Key.Ext == r.IsExtended &&
                l.Key.ResponseId != response.Identifier)).ToList();
            if (unclaimed.Count > 0) candidates = unclaimed;
        }
        if (candidates.Count == 0) return null;
        var chosen = candidates.OrderByDescending(r => r.EndTimestampNanoseconds).First();
        open.Remove(chosen);
        if (remember) learnedRoutes[routeKey] = chosen.Identifier;
        return chosen;
    }

    // ------------------------------------------------------------------------------------------ 0x2C

    /// <summary>Parses the sources of a defineByIdentifier request body (after the DDDID); null when malformed.</summary>
    public static IReadOnlyList<DynamicDidSource>? ParseSourcesById(ReadOnlySpan<byte> body)
    {
        if (body.Length == 0 || body.Length % 4 != 0) return null;
        var sources = new List<DynamicDidSource>();
        for (var i = 0; i < body.Length; i += 4)
        {
            var size = body[i + 3];
            if (size == 0 || body[i + 2] == 0) return null;
            sources.Add(new DynamicDidSource(DynamicDidSourceKind.ByIdentifier, size,
                SourceDid: (body[i] << 8) | body[i + 1], Position: body[i + 2]));
        }
        return sources;
    }

    /// <summary>Parses a defineByMemoryAddress body (address-and-length-format byte followed by address/size pairs).</summary>
    public static IReadOnlyList<DynamicDidSource>? ParseSourcesByMemory(ReadOnlySpan<byte> body)
    {
        if (body.Length < 1) return null;
        var sizeBytes = body[0] >> 4;
        var addressBytes = body[0] & 0x0F;
        if (sizeBytes is < 1 or > 4 || addressBytes is < 1 or > 8) return null;
        var entry = sizeBytes + addressBytes;
        var rest = body[1..];
        if (rest.Length == 0 || rest.Length % entry != 0) return null;
        var sources = new List<DynamicDidSource>();
        for (var i = 0; i < rest.Length; i += entry)
        {
            ulong address = 0;
            for (var a = 0; a < addressBytes; a++) address = (address << 8) | rest[i + a];
            var size = 0;
            for (var s = 0; s < sizeBytes; s++) size = (size << 8) | rest[i + addressBytes + s];
            if (size <= 0) return null;
            sources.Add(new DynamicDidSource(DynamicDidSourceKind.ByMemoryAddress, size,
                Address: address, AddressBytes: addressBytes));
        }
        return sources;
    }

    private static void ApplyDefinition(DiagnosticEcuKey ecu, byte[] request, byte[] response, IsoTpMessage message,
        int frame, Dictionary<(DiagnosticEcuKey, int), List<DynamicDidSource>> definitions,
        List<DynamicDidEvent> events, List<string> issues)
    {
        if (request.Length < 2 || response.Length < 2 || response[1] != request[1]) return;
        var sub = request[1] & 0x7F;
        var ts = message.StartTimestampNanoseconds;
        switch (sub)
        {
            case 0x03:
                if (request.Length >= 4)
                {
                    var did = (request[2] << 8) | request[3];
                    definitions.Remove((ecu, did));
                    events.Add(new DynamicDidEvent(ecu, DynamicDidEventKind.Cleared, did, 0, ts, frame));
                }
                else
                {
                    foreach (var key in definitions.Keys.Where(k => k.Item1 == ecu).ToArray()) definitions.Remove(key);
                    events.Add(new DynamicDidEvent(ecu, DynamicDidEventKind.ClearedAll, 0, 0, ts, frame));
                }
                break;
            case 0x01 or 0x02 when request.Length >= 5:
            {
                var did = (request[2] << 8) | request[3];
                var parsed = sub == 0x01
                    ? ParseSourcesById(request.AsSpan(4))
                    : ParseSourcesByMemory(request.AsSpan(4));
                if (parsed is null)
                {
                    issues.Add($"{ecu}: positive response to a malformed dynamic definition of DID 0x{did:X4}; ignored.");
                    return;
                }
                if (!definitions.TryGetValue((ecu, did), out var list))
                    definitions[(ecu, did)] = list = [];
                list.AddRange(parsed);
                events.Add(new DynamicDidEvent(ecu,
                    sub == 0x01 ? DynamicDidEventKind.DefinedByIdentifier : DynamicDidEventKind.DefinedByMemory,
                    did, parsed.Count, ts, frame));
                break;
            }
        }
    }

    private static void CollectReads(DiagnosticEcuKey ecu, byte[] request, byte[] response, IsoTpMessage message,
        int frame, Dictionary<(DiagnosticEcuKey, int), List<DynamicDidSource>> definitions,
        List<DynamicDidRead> reads, List<string> issues)
    {
        var requested = EcuIdentityBuilder.RequestedDids(request);
        if (requested.Count == 0 || response.Length < 3) return;
        var position = 1;
        for (var i = 0; i < requested.Count && position + 2 <= response.Length; i++)
        {
            var did = (response[position] << 8) | response[position + 1];
            if (did != requested[i]) return;
            var start = position + 2;
            definitions.TryGetValue((ecu, did), out var sources);
            int end;
            if (StandardDidTable.IsDynamicDid(did) && sources is not null)
                end = Math.Min(response.Length, start + sources.Sum(s => s.Size));
            else if (i == requested.Count - 1)
                end = response.Length;
            else
                return; // length of a non-dynamic DID unknown: cannot delimit the next record
            if (StandardDidTable.IsDynamicDid(did))
            {
                var data = response[start..end];
                DynamicDidDefinition? definition = sources is null
                    ? null
                    : new DynamicDidDefinition(ecu, did, sources.ToArray(), message.StartTimestampNanoseconds, frame);
                reads.Add(BuildRead(ecu, did, message.StartTimestampNanoseconds, frame, definition, data, issues));
            }
            position = end;
        }
    }

    private static DynamicDidRead BuildRead(DiagnosticEcuKey ecu, int did, long ts, int frame,
        DynamicDidDefinition? definition, byte[] data, List<string> issues)
    {
        if (definition is null)
        {
            issues.Add($"{ecu}: dynamic DID 0x{did:X4} read without an observed definition; data not split.");
            return new DynamicDidRead(ecu, did, ts, frame, null, data, [], false,
                "Definition not seen in the trace (it may have been made before the recording started).");
        }
        var slices = new List<DynamicDidSlice>();
        var offset = 0;
        foreach (var source in definition.Sources)
        {
            if (offset >= data.Length) break;
            var take = Math.Min(source.Size, data.Length - offset);
            slices.Add(new DynamicDidSlice(source, offset, data[offset..(offset + take)], take < source.Size));
            offset += take;
        }
        var complete = data.Length == definition.TotalLength;
        var note = complete
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture,
                $"Response has {data.Length} data byte(s) but the definition describes {definition.TotalLength}.");
        if (!complete) issues.Add($"{ecu}: dynamic DID 0x{did:X4}: {note}");
        return new DynamicDidRead(ecu, did, ts, frame, definition, data, slices, complete, note);
    }

    // ------------------------------------------------------------------------------------------ 0x2A

    private static void ApplyPeriodic(DiagnosticEcuKey ecu, byte[] request, IsoTpMessage message, int frame,
        List<PeriodicDidEvent> periodic)
    {
        if (request.Length < 2) return;
        periodic.Add(new PeriodicDidEvent(ecu, request[1], request[2..], message.StartTimestampNanoseconds, frame));
    }
}
