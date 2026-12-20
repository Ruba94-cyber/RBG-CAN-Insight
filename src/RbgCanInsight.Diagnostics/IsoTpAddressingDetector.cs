using RbgCanInsight.Domain;

namespace RbgCanInsight.Diagnostics;

/// <summary>Estimates, per transport identity, whether ISO-TP frames carry one leading address
/// byte (extended addressing N_TA or mixed addressing N_AE) before the PCI byte. The decision
/// is conservative: ambiguous or sparse evidence always yields prefix 0 (normal addressing).</summary>
public static class IsoTpAddressingDetector
{
    private const int MinimumPrefixedFrames = 2;
    // The prefixed reading must also explain at least this share of the identifier's frames.
    private const double MinimumPrefixedShare = 0.5;
    // An identifier that only ever repeats one identical payload this many times is a cyclic data frame, not a tester.
    private const int StaticPayloadFrames = 8;

    private sealed class Tally
    {
        public int Plain, Prefixed, Total;
        public CanFrame First;
        public bool Varies;
    }

    public static IReadOnlyDictionary<(int Channel, uint Identifier, bool Extended), int> DetectPrefixes(
        IReadOnlyList<CanFrame> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        var scores = new Dictionary<(int, uint, bool), Tally>();
        for (var i = 0; i < frames.Count; i++)
        {
            var frame = frames[i];
            if (frame.IsError || frame.Flags.HasFlag(CanFrameFlags.Remote) || frame.DataLength < 3)
                continue;
            var key = (frame.Channel, frame.Identifier, frame.IsExtended);
            if (!scores.TryGetValue(key, out var tally))
                scores[key] = tally = new Tally { First = frame };
            tally.Total++;
            if (!tally.Varies && !SamePayload(tally.First, frame))
                tally.Varies = true;
            if (LooksLikeFirstOrSingle(frame, 0)) tally.Plain++;
            if (LooksLikeFirstOrSingle(frame, 1)) tally.Prefixed++;
        }

        var result = new Dictionary<(int Channel, uint Identifier, bool Extended), int>();
        foreach (var (key, score) in scores)
        {
            if (score.Prefixed < MinimumPrefixedFrames || score.Prefixed <= 2 * score.Plain) continue;
            if (score.Prefixed < MinimumPrefixedShare * score.Total) continue;
            if (!score.Varies && score.Total >= StaticPayloadFrames) continue;
            result[key] = 1;
        }
        return result;
    }

    private static bool SamePayload(CanFrame a, CanFrame b)
    {
        if (a.DataLength != b.DataLength) return false;
        for (var i = 0; i < a.DataLength; i++)
            if (a.GetByte(i) != b.GetByte(i)) return false;
        return true;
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
