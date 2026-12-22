using System.Globalization;

namespace RbgCanInsight.Diagnostics;

/// <summary>One identification DID of an ECU as read in the trace; a later read with a different value
/// (for example after a software update) is kept in <see cref="Values"/>.</summary>
public sealed class EcuIdentityEntry
{
    public required int Did { get; init; }
    public required string Name { get; init; }
    /// <summary>Distinct values in order of first appearance.</summary>
    public List<StandardDidValue> Values { get; } = [];
    public required long FirstTimestampNanoseconds { get; init; }
    /// <summary>First frame of the response that delivered the first value.</summary>
    public required int FirstFrameIndex { get; init; }
    public int ReadCount { get; internal set; }
    public StandardDidValue Latest => Values[^1];
    public bool Changed => Values.Count > 1;
}

public sealed class EcuIdentity
{
    public required int Channel { get; init; }
    /// <summary>Identifier the ECU answers on.</summary>
    public required uint ResponseIdentifier { get; init; }
    public required bool IsExtended { get; init; }
    /// <summary>Identifier of the request the answers belong to, when requests were seen.</summary>
    public uint? RequestIdentifier { get; internal set; }
    public Dictionary<int, EcuIdentityEntry> Entries { get; } = [];

    public string Label => string.Create(CultureInfo.InvariantCulture,
        $"ECU 0x{ResponseIdentifier:X}{(Channel > 0 ? $" (CAN {Channel})" : string.Empty)}");

    public string? Vin => Text(StandardDidTable.Vin);

    public string? Text(int did) => Entries.TryGetValue(did, out var e) ? e.Latest.Text : null;
}

/// <summary>One printable row of the identity sheet.</summary>
public sealed record EcuIdentityRow(string Ecu, string Did, string Name, string Value, string Note, int ReadCount);

/// <summary>Builds an "ECU identity sheet" (VIN, software and hardware numbers, serial, dates) from the standard
/// identification DIDs read with service 0x22. The ECU is the identifier the response arrived on; DIDs of a
/// multi-DID response are split using the request that asked for them.</summary>
public static class EcuIdentityBuilder
{
    private const long MaxRequestAgeNanoseconds = 5_000_000_000L;

    public static IReadOnlyList<EcuIdentity> Build(IReadOnlyList<IsoTpMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var ordered = messages.Where(m => m.IsComplete && m.Payload.Length >= 3)
            .OrderBy(m => m.StartTimestampNanoseconds).ToArray();
        var identities = new Dictionary<(int, uint, bool), EcuIdentity>();
        // Most recent 0x22 request per channel, used to learn the DID list and the request identifier.
        var lastRequest = new Dictionary<int, IsoTpMessage>();

        foreach (var message in ordered)
        {
            var sid = message.Payload[0];
            if (sid == 0x22)
            {
                lastRequest[message.Channel] = message;
                continue;
            }
            if (sid != 0x62) continue;

            IReadOnlyList<int> requested = [];
            IsoTpMessage? request = null;
            if (lastRequest.TryGetValue(message.Channel, out var candidate) &&
                candidate.Identifier != message.Identifier &&
                message.StartTimestampNanoseconds >= candidate.EndTimestampNanoseconds &&
                message.StartTimestampNanoseconds - candidate.EndTimestampNanoseconds <= MaxRequestAgeNanoseconds)
            {
                request = candidate;
                requested = RequestedDids(candidate.Payload);
            }

            foreach (var (did, data) in SplitResponse(message.Payload, requested))
            {
                var value = StandardDidTable.Decode(did, data);
                if (value is null) continue;
                var key = (message.Channel, message.Identifier, message.IsExtended);
                if (!identities.TryGetValue(key, out var identity))
                    identities[key] = identity = new EcuIdentity
                    {
                        Channel = message.Channel,
                        ResponseIdentifier = message.Identifier,
                        IsExtended = message.IsExtended
                    };
                if (request is not null) identity.RequestIdentifier = request.Identifier;
                if (!identity.Entries.TryGetValue(did, out var entry))
                    identity.Entries[did] = entry = new EcuIdentityEntry
                    {
                        Did = did,
                        Name = value.Name,
                        FirstTimestampNanoseconds = message.StartTimestampNanoseconds,
                        FirstFrameIndex = message.FrameIndices.Count > 0 ? message.FrameIndices[0] : -1
                    };
                entry.ReadCount++;
                if (!entry.Values.Any(v => v.Raw.AsSpan().SequenceEqual(value.Raw)))
                    entry.Values.Add(value);
            }
        }

        return identities.Values
            .OrderBy(i => i.Channel).ThenBy(i => i.ResponseIdentifier).ThenBy(i => i.IsExtended)
            .ToArray();
    }

    /// <summary>The DIDs of a service 0x22 request (two bytes each; a trailing odd byte is ignored).</summary>
    public static IReadOnlyList<int> RequestedDids(ReadOnlySpan<byte> request)
    {
        var dids = new List<int>();
        for (var i = 1; i + 1 < request.Length; i += 2)
            dids.Add((request[i] << 8) | request[i + 1]);
        return dids;
    }

    /// <summary>Splits a positive 0x62 response into (DID, data) records. With the requested DID list the records are
    /// located by the next DID's bytes or a fixed standard length; without a request only a single leading DID is
    /// trusted. Records that cannot be delimited reliably are dropped rather than guessed.</summary>
    public static IEnumerable<(int Did, byte[] Data)> SplitResponse(byte[] payload, IReadOnlyList<int> requested)
    {
        if (payload.Length < 3 || payload[0] != 0x62) yield break;
        var position = 1;
        var dids = new List<int>();
        if (requested.Count > 0)
        {
            // The response starts with the first requested DID; honour the requested order.
            dids.AddRange(requested);
        }
        else
        {
            dids.Add((payload[1] << 8) | payload[2]);
        }

        for (var i = 0; i < dids.Count && position + 2 <= payload.Length; i++)
        {
            var did = (payload[position] << 8) | payload[position + 1];
            if (did != dids[i])
            {
                // A positive response may omit unsupported DIDs only if all fail; a mismatch means the layout is unknown.
                yield break;
            }
            var start = position + 2;
            int end;
            if (i == dids.Count - 1)
            {
                end = payload.Length;
            }
            else if (StandardDidTable.TryGet(did, out var info) && info.FixedLength is { } length)
            {
                end = start + length;
                if (end > payload.Length) yield return (did, payload[start..]);
                if (end > payload.Length) yield break;
            }
            else
            {
                var next = dids[i + 1];
                var needle = new[] { (byte)(next >> 8), (byte)next };
                end = -1;
                for (var scan = start + 1; scan + 1 < payload.Length; scan++)
                {
                    if (payload[scan] != needle[0] || payload[scan + 1] != needle[1]) continue;
                    end = scan;
                    break;
                }
                if (end < 0) yield break;
            }
            yield return (did, payload[start..end]);
            position = end;
        }
    }

    /// <summary>Flat rows for a table or export. With <paramref name="redactSensitive"/> VIN and serial numbers are masked.</summary>
    public static IReadOnlyList<EcuIdentityRow> ToRows(IReadOnlyList<EcuIdentity> identities, bool redactSensitive)
    {
        var rows = new List<EcuIdentityRow>();
        foreach (var identity in identities)
        foreach (var entry in identity.Entries.Values.OrderBy(e => e.Did))
        {
            var latest = entry.Latest;
            var text = redactSensitive ? latest.RedactedText : latest.Text;
            if (string.IsNullOrEmpty(text)) text = "(empty)";
            var note = latest.Note;
            if (entry.Changed)
            {
                var earlier = string.Join(", ", entry.Values.Take(entry.Values.Count - 1)
                    .Select(v => redactSensitive ? v.RedactedText : v.Text));
                note = (note + $" Changed during the trace; earlier: {earlier}.").Trim();
            }
            rows.Add(new EcuIdentityRow(identity.Label, string.Create(CultureInfo.InvariantCulture, $"0x{entry.Did:X4}"),
                entry.Name, text, note, entry.ReadCount));
        }
        return rows;
    }
}
