using RbgCanInsight.Domain;

namespace RbgCanInsight.Diagnostics;

/// <summary>Estimates, per transport identity, whether ISO-TP frames carry one leading address
/// byte (extended addressing N_TA or mixed addressing N_AE) before the PCI byte. The decision
/// is conservative: ambiguous or sparse evidence always yields prefix 0 (normal addressing).</summary>
public static class IsoTpAddressingDetector
{
    private const int MinimumPrefixedFrames = 2;

    public static IReadOnlyDictionary<(int Channel, uint Identifier, bool Extended), int> DetectPrefixes(
        IReadOnlyList<CanFrame> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        var scores = new Dictionary<(int, uint, bool), (int Plain, int Prefixed)>();
        for (var i = 0; i < frames.Count; i++)
        {
            var frame = frames[i];
            if (frame.IsError || frame.Flags.HasFlag(CanFrameFlags.Remote) || frame.DataLength < 3)
                continue;
            var plain = LooksLikeFirstOrSingle(frame, 0);
            var prefixed = LooksLikeFirstOrSingle(frame, 1);
            if (!plain && !prefixed)
                continue;
            var key = (frame.Channel, frame.Identifier, frame.IsExtended);
            scores.TryGetValue(key, out var score);
            scores[key] = (score.Plain + (plain ? 1 : 0), score.Prefixed + (prefixed ? 1 : 0));
        }

        var result = new Dictionary<(int Channel, uint Identifier, bool Extended), int>();
        foreach (var (key, score) in scores)
        {
            if (score.Prefixed >= MinimumPrefixedFrames && score.Prefixed > 2 * score.Plain)
                result[key] = 1;
        }
        return result;
    }

    /// <summary>True when the bytes starting at <paramref name="offset"/> form a valid ISO-TP
    /// single or first frame whose first service byte is a known UDS service identifier.</summary>
    private static bool LooksLikeFirstOrSingle(CanFrame frame, int offset)
    {
        var available = frame.DataLength - offset;
        if (available < 2)
            return false;
        var pci = frame.GetByte(offset);
        int sidIndex;
        switch (pci >> 4)
        {
            case 0x0:
            {
                var length = pci & 0x0F;
                if (length is < 1 or > 7 || length > available - 1)
                    return false;
                sidIndex = offset + 1;
                break;
            }
            case 0x1:
            {
                if (available < 3)
                    return false;
                var total = ((pci & 0x0F) << 8) | frame.GetByte(offset + 1);
                // Must really need segmentation, otherwise it could not be a first frame.
                if (total < 8 || total <= available - 2)
                    return false;
                sidIndex = offset + 2;
                break;
            }
            default:
                return false;
        }

        var sid = frame.GetByte(sidIndex);
        if (sid == 0x7F)
            return sidIndex + 2 < frame.DataLength && UdsServiceDecoder.IsKnownRequest(frame.GetByte(sidIndex + 1));
        return UdsServiceDecoder.IsKnownRequest(sid) || UdsServiceDecoder.IsPositiveResponse(sid);
    }
}
