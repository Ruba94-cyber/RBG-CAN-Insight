using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis;

/// <summary>Turns J1939 transport-protocol messages that carry ISO 14229 UDS into the generic ISO-TP message
/// record, so that the UDS service decoders can be applied to them. The PGNs that carry UDS are NOT assumed:
/// the caller names them (taken from the applicable J1939 / ISO 15765 specification of the vehicle). Only
/// transport-complete multi-packet messages are converted; a single 8-byte frame has no length field, so it is
/// never guessed to be UDS.</summary>
public static class J1939UdsAdapter
{
    public static IReadOnlyList<IsoTpMessage> ToIsoTpMessages(
        IEnumerable<J1939TransportMessage> messages, IReadOnlyCollection<uint> udsPgns)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(udsPgns);
        var wanted = udsPgns.Select(J1939Catalog.Normalize).ToHashSet();
        var result = new List<IsoTpMessage>();
        foreach (var m in messages)
        {
            if (!wanted.Contains(J1939Catalog.Normalize(m.Pgn))) continue;
            var payload = m.Payload ?? [];
            var issue = m.IsComplete ? string.Empty : $"J1939 transport {m.Status}";
            result.Add(new IsoTpMessage(m.Channel, SyntheticIdentifier(m), true, m.StartTimestampNanoseconds,
                m.EndTimestampNanoseconds, m.FrameIndices, payload, m.IsComplete && payload.Length > 0, issue));
        }
        return result;
    }

    /// <summary>29-bit identifier rebuilt from priority 6, the PGN (destination address filled in for PDU1) and
    /// the source address, so that request and response directions stay distinguishable.</summary>
    private static uint SyntheticIdentifier(J1939TransportMessage m)
    {
        var pgn = J1939Catalog.Normalize(m.Pgn) & 0x3FFFF;
        if (((pgn >> 8) & 0xFF) < 240) pgn |= m.DestinationAddress;
        return (6u << 26) | (pgn << 8) | m.SourceAddress;
    }
}
