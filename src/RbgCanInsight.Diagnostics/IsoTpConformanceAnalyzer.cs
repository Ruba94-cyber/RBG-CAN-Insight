using System.Globalization;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Diagnostics;

/// <summary>
/// Offline ISO 15765-2 conformance observer: flow-control status (CTS/WAIT/OVFLW), block size and STmin
/// compliance (including the 100-900 microsecond encodings), N_Bs / N_Cr timeouts, sequence numbers, padding
/// consistency and CAN FD specifics (SF_DL escape, FF_DL escape above 4095 bytes). It only reports what the
/// recorded frames show: N_As / N_Ar (transmit confirmation) are not observable from a receive log and are not
/// checked. Findings carry the evidence frame indices; statistics are kept per sender identifier.
/// </summary>
public static class IsoTpConformanceAnalyzer
{
    private const int MaxTransferBytes = 16 * 1024 * 1024;

    private enum State { WaitFlowControl, Sending, Overflowed }

    private readonly record struct Key(int Source, int Channel, uint Id, bool Extended);
    private readonly record struct TransferKey(Key Key, int AddressExtension);

    private sealed class Transfer
    {
        public required Key Key { get; init; }
        public required int Prefix { get; init; }
        public required int AddressExtension { get; init; }
        public required int Total { get; init; }
        public required int FrameLength { get; init; }
        public required IsoTpPairStatistics Stats { get; init; }
        public int Received;
        public byte NextSequence = 1;
        public State State = State.WaitFlowControl;
        public long FlowWaitStart;
        public long LastActivity;
        public long LastConsecutive;
        public int BlockSize;
        public int BlockCount;
        public long StMinNs;
        public bool FlowControlSeen;
        public int WaitCount;
        public List<int> Frames { get; } = [];
        public int FirstFrame => Frames[0];
    }

    private sealed class PaddingTally
    {
        public int Padded, Unpadded;
        public int FirstKind = -1;
        public int FirstOfKind0 = -1, FirstOfKind1 = -1, FirstMismatch = -1;
        public long FirstMismatchTime;
        public Dictionary<byte, int> Fillers { get; } = [];
        public int FirstFillerFrame = -1, ChangedFillerFrame = -1;
        public long ChangedFillerTime;
        public int Channel;
        public uint Id;
        public bool Extended;
    }

    public static IsoTpConformanceReport Analyze(
        IReadOnlyList<CanFrame> frames,
        IsoTpConformanceOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frames);
        options ??= new IsoTpConformanceOptions();
        if (options.AddressingPrefixBytes is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(options));

        var findings = new List<IsoTpFinding>();
        var stats = new Dictionary<Key, IsoTpPairStatistics>();
        var active = new Dictionary<TransferKey, Transfer>();
        var padding = new Dictionary<Key, PaddingTally>();
        var candidates = DetectCandidates(frames, options, cancellationToken);
        long traceEnd = long.MinValue;

        for (var index = 0; index < frames.Count; index++)
        {
            if ((index & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            var frame = frames[index];
            traceEnd = Math.Max(traceEnd, frame.TimestampNanoseconds);
            if (frame.IsError || frame.Flags.HasFlag(CanFrameFlags.Remote)) continue;
            var source = options.SourceAt?.Invoke(index) ?? 0;
            var key = new Key(source, frame.Channel, frame.Identifier, frame.IsExtended);
            if (!candidates.Contains(key)) continue;
            var prefix = PrefixOf(frame, options);
            if (frame.DataLength <= prefix) continue;

            var fd = frame.Flags.HasFlag(CanFrameFlags.FlexibleDataRate);
            if (fd && !IsoTpTiming.IsValidCanFdLength(frame.DataLength))
            {
                Add(findings, stats, key, IsoTpRules.MalformedFrame, IsoTpFindingSeverity.Error, frame,
                    $"CAN FD frame with {frame.DataLength} data bytes is not a valid DLC length.", index);
                continue;
            }
            if (!fd && frame.DataLength > 8) continue;

            var pci = frame.GetByte(prefix);
            switch (pci >> 4)
            {
                case 0x0:
                    HandleSingleFrame(frame, index, key, prefix, fd, options, findings, stats, active, padding);
                    break;
                case 0x1:
                    HandleFirstFrame(frame, index, key, prefix, fd, options, findings, stats, active);
                    break;
                case 0x2:
                    HandleConsecutiveFrame(frame, index, key, prefix, options, findings, stats, active, padding);
                    break;
                case 0x3:
                    HandleFlowControl(frame, index, key, prefix, options, findings, stats, active, padding);
                    break;
            }
        }

        // Transfers still open when the log ends: a timeout when the log proves one elapsed, otherwise the
        // capture simply stopped.
        foreach (var transfer in active.Values.OrderBy(t => t.FirstFrame))
        {
            if (transfer.State == State.Overflowed) continue;
            var last = transfer.Frames[^1];
            if (transfer.State == State.WaitFlowControl &&
                DiagnosticTimestampMath.TryElapsed(traceEnd, transfer.FlowWaitStart, out var waitNs) &&
                waitNs > (ulong)Math.Max(0, options.NBsNanoseconds))
                AddAt(findings, stats, transfer.Key, IsoTpRules.NBsTimeout, IsoTpFindingSeverity.Error,
                    transfer.FlowWaitStart, $"No flow control within {Ms(options.NBsNanoseconds)} ms of the " +
                    $"{(transfer.FlowControlSeen ? "last block" : "first frame")}; the log shows {Ms(waitNs)} ms of silence (N_Bs).",
                    [last]);
            else if (transfer.State == State.Sending &&
                DiagnosticTimestampMath.TryElapsed(traceEnd, transfer.LastActivity, out var silenceNs) &&
                silenceNs > (ulong)Math.Max(0, options.NCrNanoseconds))
                AddAt(findings, stats, transfer.Key, IsoTpRules.NCrTimeout, IsoTpFindingSeverity.Error,
                    transfer.LastActivity, $"No consecutive frame within {Ms(options.NCrNanoseconds)} ms; the log shows " +
                    $"{Ms(silenceNs)} ms of silence (N_Cr).", [last]);
            else
                AddAt(findings, stats, transfer.Key, IsoTpRules.TruncatedTransfer, IsoTpFindingSeverity.Info,
                    transfer.LastActivity, $"Trace ends with the transfer unfinished ({transfer.Received}/{transfer.Total} bytes).",
                    transfer.Frames.ToArray());
        }

        if (options.CheckPadding) ReportPadding(padding, findings, stats);

        var ordered = findings
            .Select((finding, order) => (finding, order))
            .OrderBy(item => item.finding.TimestampNanoseconds)
            .ThenBy(item => item.order)
            .Select(item => item.finding)
            .ToArray();
        var statistics = stats.Values
            .OrderBy(s => s.Source).ThenBy(s => s.Channel).ThenBy(s => s.Identifier).ThenBy(s => s.IsExtended)
            .ToArray();
        return new IsoTpConformanceReport(ordered, statistics);
    }

    // ------------------------------------------------------------------------------------------ candidates

    private static HashSet<Key> DetectCandidates(IReadOnlyList<CanFrame> frames, IsoTpConformanceOptions options,
        CancellationToken ct)
    {
        var result = new HashSet<Key>();
        var shapeHits = new Dictionary<Key, int>();
        var shapeMisses = new Dictionary<Key, int>();
        var all = new HashSet<Key>();
        for (var i = 0; i < frames.Count; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            var f = frames[i];
            if (f.IsError || f.Flags.HasFlag(CanFrameFlags.Remote)) continue;
            var key = new Key(options.SourceAt?.Invoke(i) ?? 0, f.Channel, f.Identifier, f.IsExtended);
            all.Add(key);
            if (options.IsIsoTpIdentifier is not null) continue;
            var prefix = PrefixOf(f, options);
            if (LooksLikeUdsStart(f, prefix))
                shapeHits[key] = shapeHits.GetValueOrDefault(key) + 1;
            else if (f.DataLength <= prefix || f.GetByte(prefix) >> 4 is not (2 or 3))
                shapeMisses[key] = shapeMisses.GetValueOrDefault(key) + 1;
        }
        foreach (var key in all)
        {
            bool isIsoTp;
            if (options.IsIsoTpIdentifier is not null)
                isIsoTp = options.IsIsoTpIdentifier(key.Channel, key.Id, key.Extended);
            else
                isIsoTp = DiagnosticIdClassifier.ClassifyId(key.Id, key.Extended) is not null ||
                          // A cyclic signal frame resembles a UDS start now and then: most frames must have the shape.
                          shapeHits.GetValueOrDefault(key) >= 2 &&
                          shapeHits.GetValueOrDefault(key) > shapeMisses.GetValueOrDefault(key);
            if (isIsoTp) result.Add(key);
        }
        return result;
    }

    private static bool LooksLikeUdsStart(CanFrame f, int prefix)
    {
        var available = f.DataLength - prefix;
        if (available < 2) return false;
        var pci = f.GetByte(prefix);
        int sidIndex;
        switch (pci >> 4)
        {
            case 0: sidIndex = (pci & 0xF) == 0 ? prefix + 2 : prefix + 1; break;
            case 1:
                sidIndex = (pci & 0x0F) == 0 && available >= 2 && f.GetByte(prefix + 1) == 0
                    ? prefix + 6
                    : prefix + 2;
                break;
            default: return false;
        }
        if (sidIndex >= f.DataLength) return false;
        var sid = f.GetByte(sidIndex);
        return sid == 0x7F || UdsServiceDecoder.IsKnownRequest(sid) || UdsServiceDecoder.IsPositiveResponse(sid);
    }

    private static int PrefixOf(CanFrame f, IsoTpConformanceOptions options) =>
        options.PrefixByKey is not null &&
        options.PrefixByKey.TryGetValue((f.Channel, f.Identifier, f.IsExtended), out var p)
            ? (p == 1 ? 1 : 0)
            : options.AddressingPrefixBytes;

    // ------------------------------------------------------------------------------------------ single frame

    private static int AddressExtensionOf(CanFrame frame, int prefix) =>
        prefix == 1 && frame.DataLength > 0 ? frame.GetByte(0) : -1;

    private static void HandleSingleFrame(CanFrame frame, int index, Key key, int prefix, bool fd,
        IsoTpConformanceOptions options, List<IsoTpFinding> findings, Dictionary<Key, IsoTpPairStatistics> stats,
        Dictionary<TransferKey, Transfer> active, Dictionary<Key, PaddingTally> padding)
    {
        var available = frame.DataLength - prefix;
        var nibble = frame.GetByte(prefix) & 0x0F;
        int length;
        int header;
        if (nibble != 0)
        {
            length = nibble;
            header = 1;
            if (length > available - 1)
            {
                Add(findings, stats, key, IsoTpRules.TruncatedSingleFrame, IsoTpFindingSeverity.Error, frame,
                    $"Single frame declares {length} bytes but carries only {Math.Max(0, available - 1)}.", index);
                return;
            }
            if (fd && frame.DataLength > 8)
                Add(findings, stats, key, IsoTpRules.SingleFrameEncoding, IsoTpFindingSeverity.Warning, frame,
                    $"Single frame in a {frame.DataLength}-byte CAN FD frame uses the 4-bit SF_DL; frames longer than 8 bytes " +
                    "use the escape sequence (SF_DL = 0, length in the next byte).", index);
        }
        else
        {
            if (!fd)
            {
                Add(findings, stats, key, IsoTpRules.SingleFrameEncoding, IsoTpFindingSeverity.Error, frame,
                    "Single frame with SF_DL = 0 in a classic CAN frame: the escape sequence exists only for CAN FD.", index);
                return;
            }
            if (available < 2)
            {
                Add(findings, stats, key, IsoTpRules.TruncatedSingleFrame, IsoTpFindingSeverity.Error, frame,
                    "Escape single frame has no length byte.", index);
                return;
            }
            length = frame.GetByte(prefix + 1);
            header = 2;
            if (length == 0)
            {
                Add(findings, stats, key, IsoTpRules.SingleFrameEncoding, IsoTpFindingSeverity.Error, frame,
                    "Escape single frame declares a length of 0 bytes.", index);
                return;
            }
            if (length > available - 2)
            {
                Add(findings, stats, key, IsoTpRules.TruncatedSingleFrame, IsoTpFindingSeverity.Error, frame,
                    $"Escape single frame declares {length} bytes but carries only {available - 2}.", index);
                return;
            }
            if (frame.DataLength <= 8)
                Add(findings, stats, key, IsoTpRules.SingleFrameEncoding, IsoTpFindingSeverity.Warning, frame,
                    $"Escape SF_DL used in a {frame.DataLength}-byte frame; the 4-bit SF_DL is sufficient there.", index);
        }

        var transferKey = new TransferKey(key, AddressExtensionOf(frame, prefix));
        if (active.Remove(transferKey, out var interrupted))
            ReportInterrupted(interrupted, frame, index, "a single frame", options, findings, stats);
        var pair = Stats(stats, key);
        pair.SingleFrames++;
        pair.PayloadBytes += length;
        NotePadding(options, padding, key, frame, prefix + header + length, fd, index);
    }

    // ------------------------------------------------------------------------------------------ first frame

    private static void HandleFirstFrame(CanFrame frame, int index, Key key, int prefix, bool fd,
        IsoTpConformanceOptions options, List<IsoTpFinding> findings, Dictionary<Key, IsoTpPairStatistics> stats,
        Dictionary<TransferKey, Transfer> active)
    {
        var available = frame.DataLength - prefix;
        var addressExtension = AddressExtensionOf(frame, prefix);
        var transferKey = new TransferKey(key, addressExtension);
        if (active.Remove(transferKey, out var interrupted))
            ReportInterrupted(interrupted, frame, index, "a new first frame", options, findings, stats);
        if (available < 3)
        {
            Add(findings, stats, key, IsoTpRules.MalformedFrame, IsoTpFindingSeverity.Error, frame,
                "First frame too short to hold the length and one data byte.", index);
            return;
        }
        if (!fd && frame.DataLength != 8)
        {
            Add(findings, stats, key, IsoTpRules.MalformedFrame, IsoTpFindingSeverity.Error, frame,
                $"First frame has {frame.DataLength} data bytes; a first frame must fill the CAN frame (8 bytes).", index);
            return;
        }
        var length = ((frame.GetByte(prefix) & 0x0F) << 8) | frame.GetByte(prefix + 1);
        var offset = 2;
        if (length == 0)
        {
            if (available < 7)
            {
                Add(findings, stats, key, IsoTpRules.MalformedFrame, IsoTpFindingSeverity.Error, frame,
                    "First frame with FF_DL = 0 needs the 32-bit length escape but is too short for it.", index);
                return;
            }
            var longLength = ((uint)frame.GetByte(prefix + 2) << 24) | ((uint)frame.GetByte(prefix + 3) << 16) |
                             ((uint)frame.GetByte(prefix + 4) << 8) | frame.GetByte(prefix + 5);
            if (longLength == 0 || longLength > MaxTransferBytes)
            {
                Add(findings, stats, key, IsoTpRules.MalformedFrame, IsoTpFindingSeverity.Error, frame,
                    $"First frame escape length {longLength} is outside the supported range.", index);
                return;
            }
            length = (int)longLength;
            offset = 6;
            if (length <= 4095)
                Add(findings, stats, key, IsoTpRules.FirstFrameLengthEncoding, IsoTpFindingSeverity.Warning, frame,
                    $"First frame uses the 32-bit length escape for {length} bytes; lengths up to 4095 use the 12-bit FF_DL.", index);
        }
        var dataInFirst = available - offset;
        if (length <= dataInFirst)
        {
            Add(findings, stats, key, IsoTpRules.MalformedFrame, IsoTpFindingSeverity.Error, frame,
                $"First frame announces {length} bytes, which already fit in the frame: a single frame should have been used.", index);
            return;
        }

        var pair = Stats(stats, key);
        pair.MultiFrameMessages++;
        var transfer = new Transfer
        {
            Key = key,
            Prefix = prefix,
            AddressExtension = addressExtension,
            Total = length,
            FrameLength = frame.DataLength,
            Stats = pair,
            Received = dataInFirst,
            FlowWaitStart = frame.TimestampNanoseconds,
            LastActivity = frame.TimestampNanoseconds,
            LastConsecutive = frame.TimestampNanoseconds
        };
        transfer.Frames.Add(index);
        active[transferKey] = transfer;
    }

    // ------------------------------------------------------------------------------------------ consecutive frame

    private static void HandleConsecutiveFrame(CanFrame frame, int index, Key key, int prefix,
        IsoTpConformanceOptions options, List<IsoTpFinding> findings, Dictionary<Key, IsoTpPairStatistics> stats,
        Dictionary<TransferKey, Transfer> active, Dictionary<Key, PaddingTally> padding)
    {
        var transferKey = new TransferKey(key, AddressExtensionOf(frame, prefix));
        if (!active.TryGetValue(transferKey, out var t))
        {
            Add(findings, stats, key, IsoTpRules.OrphanConsecutiveFrame, IsoTpFindingSeverity.Warning, frame,
                "Consecutive frame without a preceding first frame on this identifier.", index);
            return;
        }
        var ts = frame.TimestampNanoseconds;
        t.Frames.Add(index);
        t.Stats.ConsecutiveFrames++;

        if (t.State == State.Overflowed)
        {
            Add(findings, stats, key, IsoTpRules.FrameAfterOverflow, IsoTpFindingSeverity.Error, frame,
                "Consecutive frame sent after the receiver answered with flow status Overflow.", t.Frames.ToArray());
            active.Remove(transferKey);
            return;
        }

        if (t.State == State.WaitFlowControl)
        {
            var hasWait = DiagnosticTimestampMath.TryElapsed(ts, t.FlowWaitStart, out var waitedNs);
            if (!t.FlowControlSeen)
                Add(findings, stats, key, IsoTpRules.ConsecutiveFrameWithoutFlowControl, IsoTpFindingSeverity.Warning, frame,
                    "Consecutive frame sent before any flow control frame was seen.", t.Frames.ToArray());
            else
                Add(findings, stats, key, IsoTpRules.BlockSizeExceeded, IsoTpFindingSeverity.Error, frame,
                    $"Consecutive frame sent after the announced block of {t.BlockSize} frames without a new flow control.",
                    t.Frames.ToArray());
            if (hasWait && waitedNs > (ulong)Math.Max(0, options.NBsNanoseconds))
                Add(findings, stats, key, IsoTpRules.NBsTimeout, IsoTpFindingSeverity.Error, frame,
                    $"No flow control within {Ms(options.NBsNanoseconds)} ms (waited {Ms(waitedNs)} ms, N_Bs).", t.Frames.ToArray());
            // Carry on without cascading: treat the rest of the message as unrestricted.
            t.State = State.Sending;
            t.BlockSize = 0;
            t.BlockCount = 0;
            t.StMinNs = 0;
            t.FlowControlSeen = true;
            t.LastConsecutive = t.LastActivity;
        }
        else if (DiagnosticTimestampMath.TryElapsed(ts, t.LastActivity, out var silenceNs) &&
                 silenceNs > (ulong)Math.Max(0, options.NCrNanoseconds))
        {
            Add(findings, stats, key, IsoTpRules.NCrTimeout, IsoTpFindingSeverity.Error, frame,
                $"Consecutive frame arrived {Ms(silenceNs)} ms after the previous frame, beyond N_Cr of {Ms(options.NCrNanoseconds)} ms.",
                t.Frames.ToArray());
        }

        var sequence = frame.GetByte(prefix) & 0x0F;
        if (sequence != t.NextSequence)
        {
            Add(findings, stats, key, IsoTpRules.SequenceNumber, IsoTpFindingSeverity.Error, frame,
                $"Sequence number error: expected {t.NextSequence:X1}, got {sequence:X1}.", t.Frames.ToArray());
            active.Remove(transferKey);
            return;
        }
        t.NextSequence = (byte)((t.NextSequence + 1) & 0x0F);

        // STmin: separation between consecutive frames of a block (the first one after a flow control is free).
        if (t.BlockCount > 0 && DiagnosticTimestampMath.TryElapsed(ts, t.LastConsecutive, out var gapNs))
        {
            t.Stats.NoteGap((long)Math.Min(gapNs, long.MaxValue));
            var stMin = (ulong)Math.Max(0, t.StMinNs);
            var tol = (ulong)Math.Max(0, options.StMinToleranceNanoseconds);
            if (stMin > tol && gapNs < stMin - tol)
                Add(findings, stats, key, IsoTpRules.StMinViolation, IsoTpFindingSeverity.Warning, frame,
                    $"Consecutive frames {Us(gapNs)} us apart, below the announced STmin of {Us(t.StMinNs)} us.",
                    [t.Frames[^2], index]);
        }

        var room = frame.DataLength - prefix - 1;
        var remaining = t.Total - t.Received;
        var taken = Math.Min(room, remaining);
        var last = room >= remaining;
        if (!last && frame.DataLength != t.FrameLength)
            Add(findings, stats, key, IsoTpRules.ShortConsecutiveFrame, IsoTpFindingSeverity.Warning, frame,
                $"Consecutive frame of {frame.DataLength} bytes inside a transfer that started with {t.FrameLength}-byte frames; only the last frame may be shorter.",
                [index]);
        t.Received += taken;
        t.BlockCount++;
        t.LastConsecutive = ts;
        t.LastActivity = ts;
        NotePadding(options, padding, key, frame, prefix + 1 + taken,
            frame.Flags.HasFlag(CanFrameFlags.FlexibleDataRate), index);

        if (t.Received >= t.Total)
        {
            t.Stats.CompletedMultiFrameMessages++;
            t.Stats.PayloadBytes += t.Total;
            active.Remove(transferKey);
            return;
        }
        if (t.BlockSize > 0 && t.BlockCount >= t.BlockSize)
        {
            t.State = State.WaitFlowControl;
            t.FlowWaitStart = ts;
            t.BlockCount = 0;
        }
    }

    // ------------------------------------------------------------------------------------------ flow control

    private static void HandleFlowControl(CanFrame frame, int index, Key fcKey, int fcPrefix,
        IsoTpConformanceOptions options, List<IsoTpFinding> findings, Dictionary<Key, IsoTpPairStatistics> stats,
        Dictionary<TransferKey, Transfer> active, Dictionary<Key, PaddingTally> padding)
    {
        var ts = frame.TimestampNanoseconds;
        var t = FindTransfer(fcKey, fcPrefix, frame, active);
        if (t is null)
        {
            Add(findings, stats, fcKey, IsoTpRules.UnexpectedFlowControl, IsoTpFindingSeverity.Warning, frame,
                "Flow control frame without an open first frame to answer.", index);
            return;
        }
        var key = t.Key;
        t.Frames.Add(index);
        t.Stats.FlowControlIdentifier = frame.Identifier;
        var status = frame.GetByte(fcPrefix) & 0x0F;
        if (frame.DataLength < fcPrefix + 3)
        {
            Add(findings, stats, key, IsoTpRules.MalformedFlowControl, IsoTpFindingSeverity.Error, frame,
                $"Flow control frame has {frame.DataLength - fcPrefix} bytes after the address; BS and STmin are required.",
                t.Frames.ToArray());
            return;
        }
        NotePadding(options, padding, fcKey, frame, fcPrefix + 3, frame.Flags.HasFlag(CanFrameFlags.FlexibleDataRate), index);

        if (t.State == State.Sending && status != 1)
        {
            Add(findings, stats, key, IsoTpRules.UnexpectedFlowControl, IsoTpFindingSeverity.Warning, frame,
                "Flow control received while the sender is still inside a block.", t.Frames.ToArray());
            return;
        }
        if (t.State == State.WaitFlowControl && DiagnosticTimestampMath.TryElapsed(ts, t.FlowWaitStart, out var latencyNs))
        {
            t.Stats.NoteFcLatency((long)Math.Min(latencyNs, long.MaxValue));
            if (latencyNs > (ulong)Math.Max(0, options.NBsNanoseconds))
                Add(findings, stats, key, IsoTpRules.NBsTimeout, IsoTpFindingSeverity.Error, frame,
                    $"Flow control arrived {Ms(latencyNs)} ms after the " +
                    $"{(t.FlowControlSeen ? "last block" : "first frame")}, beyond N_Bs of {Ms(options.NBsNanoseconds)} ms.",
                    t.Frames.ToArray());
        }

        switch (status)
        {
            case 0:
            {
                var bs = frame.GetByte(fcPrefix + 1);
                var raw = frame.GetByte(fcPrefix + 2);
                t.StMinNs = IsoTpTiming.DecodeStMinNanoseconds(raw, out var reserved);
                if (reserved)
                    Add(findings, stats, key, IsoTpRules.ReservedStMin, IsoTpFindingSeverity.Warning, frame,
                        $"Flow control announces reserved STmin 0x{raw:X2}; a sender must assume 127 ms.", t.Frames.ToArray());
                t.BlockSize = bs;
                t.BlockCount = 0;
                t.State = State.Sending;
                t.FlowControlSeen = true;
                t.WaitCount = 0;
                t.LastActivity = ts;
                t.Stats.FlowControlContinue++;
                t.Stats.BlockSizes.Add(bs);
                t.Stats.StMinValues.Add(raw);
                break;
            }
            case 1:
                t.WaitCount++;
                t.Stats.FlowControlWait++;
                t.State = State.WaitFlowControl;
                t.FlowWaitStart = ts;
                t.LastActivity = ts;
                Add(findings, stats, key, IsoTpRules.FlowControlWait, IsoTpFindingSeverity.Info, frame,
                    $"Receiver asked the sender to wait (wait frame {t.WaitCount}).", t.Frames.ToArray());
                if (t.WaitCount == options.MaxWaitFrames + 1)
                    Add(findings, stats, key, IsoTpRules.TooManyWaitFrames, IsoTpFindingSeverity.Warning, frame,
                        $"More than {options.MaxWaitFrames} consecutive wait frames.", t.Frames.ToArray());
                break;
            case 2:
                t.Stats.FlowControlOverflow++;
                t.State = State.Overflowed;
                Add(findings, stats, key, IsoTpRules.FlowControlOverflow, IsoTpFindingSeverity.Error, frame,
                    $"Receiver aborted the transfer with flow status Overflow ({t.Received}/{t.Total} bytes sent).",
                    t.Frames.ToArray());
                break;
            default:
                Add(findings, stats, key, IsoTpRules.InvalidFlowStatus, IsoTpFindingSeverity.Error, frame,
                    $"Flow control carries the reserved flow status {status}.", t.Frames.ToArray());
                break;
        }
    }

    /// <summary>Finds the open transfer a flow control frame answers: a different identifier on the same channel,
    /// preferring swapped 29-bit normal fixed addresses, matching N_AE/N_TA address extension bytes when present,
    /// transfers waiting for flow control, and then the most recent one.</summary>
    private static Transfer? FindTransfer(Key fcKey, int fcPrefix, CanFrame frame, Dictionary<TransferKey, Transfer> active)
    {
        var fcAddr = AddressExtensionOf(frame, fcPrefix);
        Transfer? best = null;
        var bestScore = -1;
        foreach (var t in active.Values)
        {
            if (t.State == State.Overflowed ||
                t.Key.Source != fcKey.Source || t.Key.Channel != fcKey.Channel || t.Key.Extended != fcKey.Extended ||
                t.Key.Id == fcKey.Id)
                continue;
            var score = 0;
            if (SwappedFixedAddress(t.Key.Id, fcKey.Id, fcKey.Extended)) score += 8;
            if (fcPrefix == 1 && t.Prefix == 1 && t.AddressExtension == fcAddr) score += 4;
            if (t.State == State.WaitFlowControl) score += 2;
            // Higher score wins; for equal scores the most recent activity.
            if (score > bestScore || (score == bestScore && best is not null && t.LastActivity > best.LastActivity))
            {
                best = t;
                bestScore = score;
            }
        }
        return best;
    }

    private static bool SwappedFixedAddress(uint senderId, uint fcId, bool extended)
    {
        if (!extended) return false;
        var pf = (senderId >> 16) & 0xFF;
        if (pf is not (0xDA or 0xDB) || ((fcId >> 16) & 0xFF) != pf) return false;
        var senderTarget = (senderId >> 8) & 0xFF;
        var senderSource = senderId & 0xFF;
        return ((fcId >> 8) & 0xFF) == senderSource && (fcId & 0xFF) == senderTarget;
    }

    // ------------------------------------------------------------------------------------------ helpers

    private static void ReportInterrupted(Transfer t, CanFrame frame, int index, string by,
        IsoTpConformanceOptions options, List<IsoTpFinding> findings, Dictionary<Key, IsoTpPairStatistics> stats)
    {
        if (t.State == State.Overflowed) return;
        var ts = frame.TimestampNanoseconds;
        var frames = t.Frames.Append(index).ToArray();
        if (t.State == State.WaitFlowControl &&
            DiagnosticTimestampMath.TryElapsed(ts, t.FlowWaitStart, out var waitNs) &&
            waitNs > (ulong)Math.Max(0, options.NBsNanoseconds))
            Add(findings, stats, t.Key, IsoTpRules.NBsTimeout, IsoTpFindingSeverity.Error, frame,
                $"No flow control within {Ms(options.NBsNanoseconds)} ms; the sender gave up after {Ms(waitNs)} ms (N_Bs).", frames);
        else if (t.State == State.Sending &&
            DiagnosticTimestampMath.TryElapsed(ts, t.LastActivity, out var silenceNs) &&
            silenceNs > (ulong)Math.Max(0, options.NCrNanoseconds))
            Add(findings, stats, t.Key, IsoTpRules.NCrTimeout, IsoTpFindingSeverity.Error, frame,
                $"No consecutive frame within {Ms(options.NCrNanoseconds)} ms; the transfer was abandoned after {Ms(silenceNs)} ms (N_Cr).", frames);
        else
            Add(findings, stats, t.Key, IsoTpRules.TransferInterrupted, IsoTpFindingSeverity.Warning, frame,
                $"Multi-frame transfer ({t.Received}/{t.Total} bytes) interrupted by {by}.", frames);
    }

    private static void NotePadding(IsoTpConformanceOptions options, Dictionary<Key, PaddingTally> padding, Key key,
        CanFrame frame, int usedBytes, bool fd, int index)
    {
        if (!options.CheckPadding || fd || usedBytes >= 8 || frame.DataLength < usedBytes) return;
        if (!padding.TryGetValue(key, out var tally))
            padding[key] = tally = new PaddingTally { Channel = frame.Channel, Id = frame.Identifier, Extended = frame.IsExtended };
        var padded = frame.DataLength == 8;
        var kind = padded ? 1 : 0;
        if (tally.FirstKind < 0) tally.FirstKind = kind;
        if (padded) tally.Padded++; else tally.Unpadded++;
        if (kind == 0 && tally.FirstOfKind0 < 0) tally.FirstOfKind0 = index;
        if (kind == 1 && tally.FirstOfKind1 < 0) tally.FirstOfKind1 = index;
        if (kind != tally.FirstKind && tally.FirstMismatch < 0)
        {
            tally.FirstMismatch = index;
            tally.FirstMismatchTime = frame.TimestampNanoseconds;
        }
        if (!padded) return;
        var filler = frame.GetByte(usedBytes);
        var uniform = true;
        for (var i = usedBytes + 1; i < frame.DataLength; i++)
            if (frame.GetByte(i) != filler) { uniform = false; break; }
        if (!uniform) filler = frame.GetByte(frame.DataLength - 1);
        tally.Fillers[filler] = tally.Fillers.GetValueOrDefault(filler) + 1;
        if (tally.FirstFillerFrame < 0) tally.FirstFillerFrame = index;
        else if (tally.Fillers.Count > 1 && tally.ChangedFillerFrame < 0)
        {
            tally.ChangedFillerFrame = index;
            tally.ChangedFillerTime = frame.TimestampNanoseconds;
        }
    }

    private static void ReportPadding(Dictionary<Key, PaddingTally> padding, List<IsoTpFinding> findings,
        Dictionary<Key, IsoTpPairStatistics> stats)
    {
        foreach (var (key, tally) in padding.OrderBy(p => p.Value.FirstMismatch < 0 ? int.MaxValue : p.Value.FirstMismatch))
        {
            if (tally.Padded > 0 && tally.Unpadded > 0)
            {
                IReadOnlyList<int> evidence = tally.FirstOfKind0 >= 0 && tally.FirstOfKind1 >= 0
                    ? [Math.Min(tally.FirstOfKind0, tally.FirstOfKind1), Math.Max(tally.FirstOfKind0, tally.FirstOfKind1)]
                    : [tally.FirstMismatch];
                AddAt(findings, stats, key, IsoTpRules.InconsistentPadding, IsoTpFindingSeverity.Warning,
                    tally.FirstMismatchTime,
                    $"Short ISO-TP frames mix padded (8-byte, {tally.Padded}x) and unpadded ({tally.Unpadded}x) forms.", evidence);
            }
            if (tally.Fillers.Count > 1)
            {
                var values = string.Join(", ", tally.Fillers.OrderBy(f => f.Key)
                    .Select(f => $"0x{f.Key:X2} ({f.Value}x)"));
                AddAt(findings, stats, key, IsoTpRules.PaddingByteChanges, IsoTpFindingSeverity.Warning,
                    tally.ChangedFillerTime, $"Padding byte is not constant: {values}.",
                    [tally.FirstFillerFrame, tally.ChangedFillerFrame]);
            }
        }
    }

    private static IsoTpPairStatistics Stats(Dictionary<Key, IsoTpPairStatistics> stats, Key key)
    {
        if (!stats.TryGetValue(key, out var s))
            stats[key] = s = new IsoTpPairStatistics
            {
                Source = key.Source, Channel = key.Channel, Identifier = key.Id, IsExtended = key.Extended
            };
        return s;
    }

    private static void Add(List<IsoTpFinding> findings, Dictionary<Key, IsoTpPairStatistics> stats, Key key,
        string rule, IsoTpFindingSeverity severity, CanFrame frame, string message, int index) =>
        AddAt(findings, stats, key, rule, severity, frame.TimestampNanoseconds, message, [index]);

    private static void Add(List<IsoTpFinding> findings, Dictionary<Key, IsoTpPairStatistics> stats, Key key,
        string rule, IsoTpFindingSeverity severity, CanFrame frame, string message, IReadOnlyList<int> indices) =>
        AddAt(findings, stats, key, rule, severity, frame.TimestampNanoseconds, message, indices);

    private static void AddAt(List<IsoTpFinding> findings, Dictionary<Key, IsoTpPairStatistics> stats, Key key,
        string rule, IsoTpFindingSeverity severity, long timestamp, string message, IReadOnlyList<int> indices)
    {
        findings.Add(new IsoTpFinding(rule, severity, timestamp, key.Channel, key.Id, key.Extended, message,
            CapEvidence(indices)));
        Stats(stats, key).Findings++;
    }

    private const int MaxEvidenceFrames = 64;

    /// <summary>A finding inside a long transfer would otherwise carry a copy of every frame of the transfer so far.
    /// Longer lists keep their first and last frames.</summary>
    private static IReadOnlyList<int> CapEvidence(IReadOnlyList<int> indices)
    {
        if (indices.Count <= MaxEvidenceFrames) return indices;
        var half = MaxEvidenceFrames / 2;
        return [.. indices.Take(half), .. indices.Skip(indices.Count - half)];
    }

    private static string Ms(long ns) =>
        (ns / 1_000_000.0).ToString("0.###", CultureInfo.InvariantCulture);

    private static string Ms(ulong ns) =>
        (ns / 1_000_000.0).ToString("0.###", CultureInfo.InvariantCulture);

    private static string Us(long ns) =>
        (ns / 1_000.0).ToString("0.#", CultureInfo.InvariantCulture);

    private static string Us(ulong ns) =>
        (ns / 1_000.0).ToString("0.#", CultureInfo.InvariantCulture);
}
