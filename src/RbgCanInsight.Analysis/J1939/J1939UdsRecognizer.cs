using System.Globalization;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis;

/// <summary>How sure the recognizer is that a PGN carries UDS. There is deliberately no "Confirmed" value:
/// payload shape alone never proves the protocol, only a person (or a project setting) can.</summary>
public enum J1939UdsCertainty { Hypothetical, Probable }

/// <summary>A PGN that may carry ISO 14229 UDS over J1939 transport-protocol sessions.</summary>
public sealed record J1939UdsCandidate(
    uint Pgn, J1939UdsCertainty Certainty, int PairCount, int RequestCount, int ResponseCount,
    IReadOnlyList<byte> Addresses, bool FromOverride, string Reason, IReadOnlyList<int> EvidenceFrames);

/// <summary>Result of <see cref="J1939UdsRecognizer"/>. <see cref="EffectivePgns"/> is what a caller should hand to
/// <see cref="J1939UdsAdapter"/>: the project override when it is not empty, otherwise the Probable candidates.
/// Hypothetical candidates are listed for confirmation but never used automatically.</summary>
public sealed record J1939UdsRecognition(IReadOnlyList<J1939UdsCandidate> Candidates, IReadOnlyList<uint> EffectivePgns)
{
    public static J1939UdsRecognition Empty { get; } = new([], []);
}

/// <summary>Finds J1939 PGNs that carry UDS from the trace itself. No PGN value is assumed: a candidate PGN is
/// one whose complete transport-protocol messages (BAM excluded: it has no reverse direction; RTS/CTS and ETP
/// count) include a request that starts with a known UDS service id and, shortly after, a message of the same
/// PGN in the reverse source/destination direction that is the matching positive (SID + 0x40) or negative
/// (0x7F, SID) response. Two or more such pairs make a Probable candidate, one pair a Hypothetical one.</summary>
public static class J1939UdsRecognizer
{
    public const int DefaultProbablePairs = 2;
    public const long DefaultResponseWindowNanoseconds = 5_000_000_000L;
    private const int MaxEvidenceFrames = 16;

    public static J1939UdsRecognition Analyze(
        IReadOnlyList<CanFrame> frames, IReadOnlyCollection<uint>? overridePgns = null,
        Func<int, int>? sourceAt = null, int probablePairs = DefaultProbablePairs,
        long responseWindowNanoseconds = DefaultResponseWindowNanoseconds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frames);
        return Analyze(J1939TransportAnalyzer.Reassemble(frames, sourceAt), overridePgns, probablePairs,
            responseWindowNanoseconds, cancellationToken);
    }

    public static J1939UdsRecognition Analyze(
        IEnumerable<J1939TransportMessage> messages, IReadOnlyCollection<uint>? overridePgns = null,
        int probablePairs = DefaultProbablePairs, long responseWindowNanoseconds = DefaultResponseWindowNanoseconds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        probablePairs = Math.Max(1, probablePairs);
        var complete = messages
            .Where(m => m.IsComplete && m.Payload is { Length: >= 1 } && m.Kind != J1939TransportKind.Bam)
            .OrderBy(m => m.StartTimestampNanoseconds).ThenBy(m => m.FrameIndices.Count > 0 ? m.FrameIndices[0] : 0)
            .ToArray();

        var byPgn = new Dictionary<uint, Acc>();
        var used = new HashSet<int>();
        for (var i = 0; i < complete.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var request = complete[i];
            var sid = request.Payload![0];
            if (request.DestinationAddress == 0xFF || !UdsServiceDecoder.IsKnownRequest(sid)) continue;
            var pgn = J1939Catalog.Normalize(request.Pgn);
            var acc = Get(byPgn, pgn);
            acc.Requests++;
            for (var j = i + 1; j < complete.Length; j++)
            {
                var response = complete[j];
                if (response.StartTimestampNanoseconds - request.EndTimestampNanoseconds > responseWindowNanoseconds) break;
                if (used.Contains(j) || response.Channel != request.Channel ||
                    J1939Catalog.Normalize(response.Pgn) != pgn ||
                    response.SourceAddress != request.DestinationAddress ||
                    response.DestinationAddress != request.SourceAddress ||
                    !IsResponseTo(response.Payload!, sid)) continue;
                used.Add(j);
                acc.Pairs++;
                acc.Responses++;
                acc.Addresses.Add(request.SourceAddress);
                acc.Addresses.Add(request.DestinationAddress);
                foreach (var f in request.FrameIndices.Concat(response.FrameIndices))
                    if (acc.Frames.Count < MaxEvidenceFrames) acc.Frames.Add(f);
                break;
            }
        }

        var overrides = (overridePgns ?? []).Select(J1939Catalog.Normalize).ToHashSet();
        var candidates = new List<J1939UdsCandidate>();
        foreach (var (pgn, acc) in byPgn.OrderBy(p => p.Key))
        {
            if (acc.Pairs == 0 && !overrides.Contains(pgn)) continue;
            candidates.Add(Make(pgn, acc, acc.Pairs >= probablePairs ? J1939UdsCertainty.Probable : J1939UdsCertainty.Hypothetical,
                overrides.Contains(pgn)));
        }
        foreach (var pgn in overrides.Where(p => !byPgn.ContainsKey(p)).OrderBy(p => p))
            candidates.Add(Make(pgn, new Acc(), J1939UdsCertainty.Hypothetical, true));
        candidates.Sort((a, b) => a.Pgn.CompareTo(b.Pgn));

        var effective = overrides.Count > 0
            ? overrides.OrderBy(p => p).ToArray()
            : candidates.Where(c => c.Certainty == J1939UdsCertainty.Probable).Select(c => c.Pgn).ToArray();
        return new J1939UdsRecognition(candidates, effective);
    }

    private sealed class Acc
    {
        public int Requests, Responses, Pairs;
        public SortedSet<byte> Addresses = [];
        public List<int> Frames = [];
    }

    private static Acc Get(Dictionary<uint, Acc> map, uint pgn)
    {
        if (!map.TryGetValue(pgn, out var acc)) map[pgn] = acc = new Acc();
        return acc;
    }

    private static bool IsResponseTo(byte[] payload, byte sid) =>
        payload.Length >= 1 && (payload[0] == sid + 0x40 || (payload[0] == 0x7F && payload.Length >= 2 && payload[1] == sid));

    private static J1939UdsCandidate Make(uint pgn, Acc acc, J1939UdsCertainty certainty, bool fromOverride)
    {
        var reason = string.Create(CultureInfo.InvariantCulture,
            $"{acc.Pairs} request/response pair(s) with matching service id in opposite directions ({acc.Requests} UDS-shaped request(s)); observed payload shape only, not a confirmation");
        if (fromOverride) reason = "listed in the project setting; " + reason;
        return new J1939UdsCandidate(pgn, certainty, acc.Pairs, acc.Requests, acc.Responses, acc.Addresses.ToArray(),
            fromOverride, reason, acc.Frames);
    }
}
