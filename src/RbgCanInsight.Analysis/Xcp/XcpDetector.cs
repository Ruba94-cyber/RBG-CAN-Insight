using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis.Xcp;

/// <summary>
/// Heuristic discovery of XCP/CCP identifier pairs. A pair is a candidate when a master frame that looks like
/// CONNECT (XCP: FF 00|01; CCP: 01 CTR ...) is followed within <see cref="HandshakeWindowNanoseconds"/> by a
/// positive response on a different identifier (XCP: FF ...; CCP: FF 00 CTR with the same CTR).
/// Confidence is capped at 0.90: this is evidence for a human to confirm, never proof.
/// Score: 0.40 for a handshake, +0.20 response layout plausible, +0.15 for two or more handshakes,
/// +0.15 when later frames on the command id look like commands of the same protocol.
/// </summary>
public static class XcpDetector
{
    public const long HandshakeWindowNanoseconds = 200L * 1_000_000;

    private readonly record struct Key(XcpProtocol Protocol, int Channel, uint CmdId, bool CmdExt, uint ResId, bool ResExt);
    private sealed record TimestampRunIndex(int[] Ends, int[] SuffixMinimumRun, int[] SuffixMaximumRun);

    private sealed class Acc
    {
        public int Handshakes;
        public bool LayoutOk;
        public readonly List<int> Evidence = [];
    }

    public static IReadOnlyList<XcpPairCandidate> Detect(IReadOnlyList<CanFrame> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        var found = new Dictionary<Key, Acc>();
        var timestampRuns = BuildTimestampRuns(frames);
        var firstRun = 0;

        for (var i = 0; i < frames.Count; i++)
        {
            var f = frames[i];
            if (f.IsError || f.Flags.HasFlag(CanFrameFlags.Remote) || f.DataLength < 2) continue;
            var b0 = f.GetByte(0);
            var b1 = f.GetByte(1);
            XcpProtocol? proto = null;
            if (b0 == 0xFF && b1 <= 1) proto = XcpProtocol.Xcp;
            else if (b0 == 0x01 && f.DataLength == 8) proto = XcpProtocol.Ccp;
            if (proto is null) continue;

            while (firstRun < timestampRuns.Ends.Length && timestampRuns.Ends[firstRun] < i + 1)
                firstRun++;
            for (var runIndex = firstRun; runIndex < timestampRuns.Ends.Length; runIndex++)
            {
                var minimumRun = timestampRuns.SuffixMinimumRun[runIndex];
                var maximumRun = timestampRuns.SuffixMaximumRun[runIndex];
                var minimumTimestamp = frames[RunStart(timestampRuns.Ends, minimumRun)].TimestampNanoseconds;
                var maximumTimestamp = frames[timestampRuns.Ends[maximumRun]].TimestampNanoseconds;
                if (maximumTimestamp < f.TimestampNanoseconds ||
                    TryElapsedNanoseconds(minimumTimestamp, f.TimestampNanoseconds, out var minimumElapsed) &&
                    minimumElapsed > (ulong)HandshakeWindowNanoseconds)
                    break;

                var runStart = RunStart(timestampRuns.Ends, runIndex);
                var runEnd = timestampRuns.Ends[runIndex];
                var scanStart = Math.Max(i + 1, runStart);
                var firstInRun = frames[scanStart].TimestampNanoseconds;
                var lastInRun = frames[runEnd].TimestampNanoseconds;
                if (lastInRun < f.TimestampNanoseconds ||
                    TryElapsedNanoseconds(firstInRun, f.TimestampNanoseconds, out var firstElapsed) &&
                    firstElapsed > (ulong)HandshakeWindowNanoseconds)
                {
                    continue;
                }

                var matched = false;
                for (var j = scanStart; j <= runEnd; j++)
                {
                    var g = frames[j];
                    if (!TryElapsedNanoseconds(g.TimestampNanoseconds, f.TimestampNanoseconds,
                            out var elapsedNanoseconds)) continue;
                    if (elapsedNanoseconds > (ulong)HandshakeWindowNanoseconds) break;
                    if (g.Channel != f.Channel || g.IsError || g.Flags.HasFlag(CanFrameFlags.Remote)) continue;
                    if (g.Identifier == f.Identifier && g.IsExtended == f.IsExtended) continue;
                    if (g.DataLength < 8 || g.GetByte(0) != 0xFF) continue;

                    bool layoutOk;
                    if (proto == XcpProtocol.Xcp)
                    {
                        var resource = g.GetByte(1);
                        var comm = g.GetByte(2);
                        var maxCto = g.GetByte(3);
                        layoutOk = (resource & 0xE2) == 0 && (comm & 0x38) == 0 && maxCto >= 8 && maxCto <= 64 &&
                                   (g.Flags.HasFlag(CanFrameFlags.FlexibleDataRate) || maxCto == 8);
                    }
                    else
                    {
                        if (g.DataLength != 8 || g.GetByte(1) != 0 || g.GetByte(2) != f.GetByte(1)) continue;
                        layoutOk = true; // CTR echo already verified above
                    }

                    var key = new Key(proto.Value, f.Channel, f.Identifier, f.IsExtended, g.Identifier, g.IsExtended);
                    if (!found.TryGetValue(key, out var acc)) found[key] = acc = new Acc();
                    acc.Handshakes++;
                    acc.LayoutOk |= layoutOk;
                    if (acc.Evidence.Count < 8) { acc.Evidence.Add(i); acc.Evidence.Add(j); }
                    matched = true;
                    break;
                }

                if (matched) break;
            }
        }

        var result = new List<XcpPairCandidate>();
        foreach (var (key, acc) in found)
        {
            var reasons = new List<string> { $"{acc.Handshakes} CONNECT-like request/response handshake(s) within {HandshakeWindowNanoseconds / 1_000_000} ms" };
            var score = 0.40;
            if (acc.LayoutOk)
            {
                score += 0.20;
                reasons.Add(key.Protocol == XcpProtocol.Xcp
                    ? "response has a plausible CONNECT layout (reserved bits clear, MAX_CTO 8..64)"
                    : "CRM echoes the CTR of the CONNECT command with no error");
            }

            if (acc.Handshakes >= 2) { score += 0.15; reasons.Add("handshake repeated"); }
            var (plausible, total) = FollowUp(frames, key);
            if (total >= 2 && plausible >= 0.8 * total)
            {
                score += 0.15;
                reasons.Add($"{plausible} of {total} frames on the command id look like {key.Protocol} commands");
            }
            else if (total >= 2)
                reasons.Add($"only {plausible} of {total} frames on the command id look like {key.Protocol} commands");

            result.Add(new XcpPairCandidate(key.Protocol, key.Channel, key.CmdId, key.CmdExt, key.ResId, key.ResExt,
                Math.Round(Math.Min(score, 0.90), 2), acc.Handshakes, acc.Evidence.Distinct().Order().ToList(), reasons));
        }

        return result.OrderByDescending(c => c.Confidence).ThenByDescending(c => c.Handshakes)
            .ThenBy(c => c.Channel).ThenBy(c => c.CommandId).ToList();
    }

    private static bool TryElapsedNanoseconds(long later, long earlier, out ulong elapsed)
    {
        if (later < earlier)
        {
            elapsed = 0;
            return false;
        }

        elapsed = unchecked((ulong)later - (ulong)earlier);
        return true;
    }

    private static TimestampRunIndex BuildTimestampRuns(IReadOnlyList<CanFrame> frames)
    {
        var runCount = frames.Count == 0 ? 0 : 1;
        for (var i = 0; i < frames.Count - 1; i++)
            if (frames[i + 1].TimestampNanoseconds < frames[i].TimestampNanoseconds)
                runCount++;

        var runEnds = new int[runCount];
        var runPosition = 0;
        for (var i = 0; i < frames.Count - 1; i++)
            if (frames[i + 1].TimestampNanoseconds < frames[i].TimestampNanoseconds)
                runEnds[runPosition++] = i;
        if (frames.Count > 0) runEnds[runPosition] = frames.Count - 1;
        var suffixMinimumRun = new int[runEnds.Length];
        var suffixMaximumRun = new int[runEnds.Length];
        if (runEnds.Length == 0)
            return new TimestampRunIndex(runEnds, suffixMinimumRun, suffixMaximumRun);

        var lastRun = runEnds.Length - 1;
        suffixMinimumRun[lastRun] = lastRun;
        suffixMaximumRun[lastRun] = lastRun;
        for (var run = lastRun - 1; run >= 0; run--)
        {
            var nextMinimumRun = suffixMinimumRun[run + 1];
            var nextMaximumRun = suffixMaximumRun[run + 1];
            var start = RunStart(runEnds, run);
            var nextStart = RunStart(runEnds, nextMinimumRun);
            suffixMinimumRun[run] = frames[nextStart].TimestampNanoseconds < frames[start].TimestampNanoseconds
                ? nextMinimumRun : run;

            var end = runEnds[run];
            var nextEnd = runEnds[nextMaximumRun];
            suffixMaximumRun[run] = frames[nextEnd].TimestampNanoseconds > frames[end].TimestampNanoseconds
                ? nextMaximumRun : run;
        }

        return new TimestampRunIndex(runEnds, suffixMinimumRun, suffixMaximumRun);
    }

    private static int RunStart(int[] runEnds, int run) => run == 0 ? 0 : runEnds[run - 1] + 1;

    private static (int Plausible, int Total) FollowUp(IReadOnlyList<CanFrame> frames, Key key)
    {
        int plausible = 0, total = 0;
        foreach (var f in frames)
        {
            if (f.Channel != key.Channel || f.Identifier != key.CmdId || f.IsExtended != key.CmdExt || f.IsError || f.DataLength == 0) continue;
            total++;
            var code = f.GetByte(0);
            if (key.Protocol == XcpProtocol.Xcp ? XcpCatalog.XcpCommandName(code) is not null : XcpCatalog.CcpCommandName(code) is not null)
                plausible++;
        }

        return (plausible, total);
    }
}
