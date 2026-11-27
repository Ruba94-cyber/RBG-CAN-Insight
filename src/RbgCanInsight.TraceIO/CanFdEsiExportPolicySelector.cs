using RbgCanInsight.Domain;

namespace RbgCanInsight.TraceIO;

/// <summary>Resolves an explicit fallback choice before exporting frames whose ESI is unknown.</summary>
public static class CanFdEsiExportPolicySelector
{
    /// <summary>
    /// Selects strict export when every CAN-FD frame has a known ESI. If any ESI is unknown,
    /// asks the supplied confirmation callback whether those frames may be written as Error Active.
    /// Returns false when the caller declines; no output should have been opened at that point.
    /// </summary>
    public static bool TryChoose(
        IEnumerable<CanFrame> frames,
        Func<int, bool> confirmAssumeErrorActive,
        out UnknownCanFdEsiExportPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(confirmAssumeErrorActive);
        var unknownCount = 0;
        foreach (var frame in frames)
            if (!frame.IsError &&
                (frame.Flags.HasFlag(CanFrameFlags.FlexibleDataRate) || frame.DataLength > 8) &&
                !frame.HasCanFdErrorState)
                unknownCount++;

        if (unknownCount == 0)
        {
            policy = UnknownCanFdEsiExportPolicy.Reject;
            return true;
        }

        if (!confirmAssumeErrorActive(unknownCount))
        {
            policy = UnknownCanFdEsiExportPolicy.Reject;
            return false;
        }

        policy = UnknownCanFdEsiExportPolicy.AssumeErrorActive;
        return true;
    }
}
