using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.TraceIO.Doip;

/// <summary>Converts DoIP diagnostic messages into the ISO-TP message record used by the UDS decoders. DoIP
/// transports the whole UDS message in one frame, so every converted message is complete. The identifier encodes
/// the logical addresses (source in the upper 16 bits, target in the lower 16 bits); the channel is a stable
/// index per (source endpoint, destination endpoint) pair. The transport is reported as "Ethernet / DoIP".</summary>
public static class DoipUdsAdapter
{
    public const string TransportName = "Ethernet / DoIP";

    public static IReadOnlyList<IsoTpMessage> ToIsoTpMessages(DoipCaptureResult capture)
    {
        ArgumentNullException.ThrowIfNull(capture);
        var channels = new Dictionary<string, int>();
        var result = new List<IsoTpMessage>(capture.UdsMessages.Count);
        foreach (var m in capture.UdsMessages)
        {
            var pair = string.CompareOrdinal(m.SourceEndpoint, m.DestinationEndpoint) <= 0
                ? m.SourceEndpoint + "|" + m.DestinationEndpoint
                : m.DestinationEndpoint + "|" + m.SourceEndpoint;
            if (!channels.TryGetValue(pair, out var channel)) channels[pair] = channel = channels.Count;
            result.Add(new IsoTpMessage(channel, ((uint)m.SourceAddress << 16) | m.TargetAddress, true,
                m.TimestampNanoseconds, m.TimestampNanoseconds, [m.PacketIndex], m.Payload, true, string.Empty));
        }
        return result;
    }
}
