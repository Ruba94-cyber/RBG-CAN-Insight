using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis.Events;

/// <summary>One decoded network management frame.</summary>
public sealed record NmObservation(
    int Node, byte Control, bool RepeatMessageRequest, bool CoordinatorSleepReady, bool ActiveWakeup,
    bool PartialNetwork, bool OsekAlive, bool OsekRing, bool OsekLimpHome, bool OsekSleepIndication,
    bool OsekSleepAcknowledge);

/// <summary>Pure decoder of NM frames for a confirmed <see cref="NmConfiguration"/>.</summary>
public static class NmFrameDecoder
{
    public static bool IsNmFrame(CanFrame frame, NmConfiguration config)
    {
        if (frame.IsError || frame.Flags.HasFlag(CanFrameFlags.Remote)) return false;
        if (frame.IsExtended != config.IsExtended) return false;
        if (config.Channel is { } channel && frame.Channel != channel) return false;
        return frame.Identifier >= config.BaseId && (long)frame.Identifier - config.BaseId < config.NodeCount;
    }

    public static NmObservation? TryDecode(CanFrame frame, NmConfiguration config)
    {
        if (!IsNmFrame(frame, config)) return null;
        var length = frame.DataLength;
        if (length <= config.ControlByteIndex) return null;
        var payload = frame.GetPayload();
        int node;
        if (config.NodeByteIndex is { } nodeIndex)
        {
            if (length <= nodeIndex) return null;
            node = payload[nodeIndex];
        }
        else
        {
            node = (int)(frame.Identifier - config.BaseId);
        }
        var control = payload[config.ControlByteIndex];
        return config.Flavor == NmFlavor.Osek
            ? new NmObservation(node, control, false, false, false, false,
                (control & 0x01) != 0, (control & 0x02) != 0, (control & 0x04) != 0, (control & 0x10) != 0,
                (control & 0x20) != 0)
            : new NmObservation(node, control,
                (control & config.RepeatMessageRequestMask) != 0 && config.RepeatMessageRequestMask != 0,
                (control & config.CoordinatorSleepReadyMask) != 0 && config.CoordinatorSleepReadyMask != 0,
                (control & config.ActiveWakeupMask) != 0 && config.ActiveWakeupMask != 0,
                (control & config.PartialNetworkMask) != 0 && config.PartialNetworkMask != 0,
                false, false, false, false, false);
    }

    public static string NodeLabel(int node) => "node 0x" + node.ToString("X2", System.Globalization.CultureInfo.InvariantCulture);
}
