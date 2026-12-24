namespace RbgCanInsight.Diagnostics;

public enum IsoTpFindingSeverity { Info, Warning, Error }

/// <summary>Stable rule ids of <see cref="IsoTpConformanceAnalyzer"/>.</summary>
public static class IsoTpRules
{
    public const string SequenceNumber = "ITP-001";
    public const string ConsecutiveFrameWithoutFlowControl = "ITP-002";
    public const string BlockSizeExceeded = "ITP-003";
    public const string StMinViolation = "ITP-004";
    public const string NBsTimeout = "ITP-005";
    public const string NCrTimeout = "ITP-006";
    public const string FlowControlWait = "ITP-007";
    public const string TooManyWaitFrames = "ITP-008";
    public const string FlowControlOverflow = "ITP-009";
    public const string FrameAfterOverflow = "ITP-010";
    public const string InvalidFlowStatus = "ITP-011";
    public const string ReservedStMin = "ITP-012";
    public const string UnexpectedFlowControl = "ITP-013";
    public const string OrphanConsecutiveFrame = "ITP-014";
    public const string TransferInterrupted = "ITP-015";
    public const string InconsistentPadding = "ITP-016";
    public const string PaddingByteChanges = "ITP-017";
    public const string SingleFrameEncoding = "ITP-018";
    public const string FirstFrameLengthEncoding = "ITP-019";
    public const string MalformedFrame = "ITP-020";
    public const string ShortConsecutiveFrame = "ITP-021";
    public const string TruncatedTransfer = "ITP-022";
    public const string MalformedFlowControl = "ITP-023";
    public const string TruncatedSingleFrame = "ITP-025";
}

/// <summary>One ISO-TP conformance observation with the frames that justify it (indices into the analysed list).</summary>
public sealed record IsoTpFinding(
    string RuleId,
    IsoTpFindingSeverity Severity,
    long TimestampNanoseconds,
    int Channel,
    uint Identifier,
    bool IsExtended,
    string Message,
    IReadOnlyList<int> FrameIndices);

/// <summary>Per sender identifier statistics (one data direction of an ISO-TP pair).</summary>
public sealed class IsoTpPairStatistics
{
    public int Source { get; internal set; }
    public int Channel { get; internal set; }
    public uint Identifier { get; internal set; }
    public bool IsExtended { get; internal set; }
    /// <summary>Identifier of the flow-control frames answering this sender, when one was observed.</summary>
    public uint? FlowControlIdentifier { get; internal set; }
    public int SingleFrames { get; internal set; }
    public int MultiFrameMessages { get; internal set; }
    public int CompletedMultiFrameMessages { get; internal set; }
    public int ConsecutiveFrames { get; internal set; }
    public long PayloadBytes { get; internal set; }
    public int FlowControlContinue { get; internal set; }
    public int FlowControlWait { get; internal set; }
    public int FlowControlOverflow { get; internal set; }
    public int Findings { get; internal set; }
    /// <summary>Distinct block sizes announced by the receiver (0 = unlimited).</summary>
    public SortedSet<int> BlockSizes { get; } = [];
    /// <summary>Distinct raw STmin bytes announced by the receiver.</summary>
    public SortedSet<byte> StMinValues { get; } = [];
    public long? MinConsecutiveGapNanoseconds { get; internal set; }
    public long? MaxConsecutiveGapNanoseconds { get; internal set; }
    /// <summary>Longest wait for a flow-control frame (observed N_Bs).</summary>
    public long? MaxFlowControlLatencyNanoseconds { get; internal set; }

    internal void NoteGap(long gap)
    {
        MinConsecutiveGapNanoseconds = MinConsecutiveGapNanoseconds is { } min ? Math.Min(min, gap) : gap;
        MaxConsecutiveGapNanoseconds = MaxConsecutiveGapNanoseconds is { } max ? Math.Max(max, gap) : gap;
    }

    internal void NoteFcLatency(long latency) =>
        MaxFlowControlLatencyNanoseconds = MaxFlowControlLatencyNanoseconds is { } max ? Math.Max(max, latency) : latency;
}

public sealed record IsoTpConformanceReport(
    IReadOnlyList<IsoTpFinding> Findings,
    IReadOnlyList<IsoTpPairStatistics> Statistics);

/// <summary>Tunable limits and scoping of <see cref="IsoTpConformanceAnalyzer"/>.</summary>
public sealed class IsoTpConformanceOptions
{
    /// <summary>Time allowed between a first frame / last frame of a block and the flow control answering it.</summary>
    public long NBsNanoseconds { get; init; } = IsoTpTiming.DefaultTimeoutNanoseconds;
    /// <summary>Time allowed between consecutive frames (and flow control to the first consecutive frame).</summary>
    public long NCrNanoseconds { get; init; } = IsoTpTiming.DefaultTimeoutNanoseconds;
    /// <summary>Slack applied to STmin comparisons (logger timestamp jitter).</summary>
    public long StMinToleranceNanoseconds { get; init; } = 100_000L;
    /// <summary>Consecutive WAIT flow controls tolerated before a warning (N_WFTmax is implementation defined).</summary>
    public int MaxWaitFrames { get; init; } = 10;
    public bool CheckPadding { get; init; } = true;
    /// <summary>Address byte count in front of the PCI byte for identifiers without a per-identifier prefix.</summary>
    public int AddressingPrefixBytes { get; init; }
    public IReadOnlyDictionary<(int Channel, uint Identifier, bool Extended), int>? PrefixByKey { get; init; }
    /// <summary>Physical recording of a frame (same meaning as in <see cref="IsoTpReassembler"/>).</summary>
    public Func<int, int>? SourceAt { get; init; }
    /// <summary>When set, decides which identifiers carry ISO-TP. By default diagnostic identifiers
    /// (0x700-0x7FF, 0x18DAxxyy/0x18DBxxyy) and identifiers whose frames mostly are single/first frames carrying a known
    /// UDS service (at least two) are analysed, so cyclic signal frames are not mistaken for transport frames.</summary>
    public Func<int, uint, bool, bool>? IsIsoTpIdentifier { get; init; }
}
