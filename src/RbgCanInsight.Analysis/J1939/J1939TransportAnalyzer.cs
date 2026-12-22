using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis;

/// <summary>
/// Reassembles J1939-21 transport-protocol messages (BAM and RTS/CTS) from a frame list.
/// Sessions are keyed by (channel, source address, destination address). Only observed
/// bytes are ever reported; missing packets yield Incomplete/TimedOut/Aborted results.
/// </summary>
public static class J1939TransportAnalyzer
{
    public const uint TpCmPgn = 0xEC00;
    public const uint TpDtPgn = 0xEB00;
    /// <summary>ETP.CM (J1939-21 extended transport protocol connection management) PGN 51200.</summary>
    public const uint EtpCmPgn = 0xC800;
    /// <summary>ETP.DT (extended transport protocol data transfer) PGN 50944.</summary>
    public const uint EtpDtPgn = 0xC700;
    /// <summary>Largest ETP message that is buffered; larger declarations are reported but not reassembled.</summary>
    public const int MaxEtpBufferedBytes = 16 * 1024 * 1024;
    public const long BamTimeoutNanoseconds = 750L * 1_000_000;
    public const long RtsCtsTimeoutNanoseconds = 1250L * 1_000_000;
    public const long RtsCtsHoldTimeoutNanoseconds = 1050L * 1_000_000;

    private readonly record struct Key(int Source, int Channel, byte Sa, byte Da);

    private sealed class Session
    {
        public required Key Key;
        public required J1939TransportKind Kind;
        public required uint Pgn;
        public required int Size;
        public required int PacketCount;
        public readonly SortedDictionary<int, J1939TransportPacket> Received = [];
        public readonly List<int> Duplicates = [];
        public readonly List<int> FrameIndices = [];
        public readonly List<long> FrameSequences = [];
        public readonly List<string> Notes = [];
        public bool OutOfOrder;
        public int Highest;
        public int DataPacketOffset;
        public bool Unbuffered;
        public long Start;
        public long LastActivity;
        public bool LastCtsHold;
    }

    public static IReadOnlyList<J1939TransportMessage> Reassemble(
        IReadOnlyList<CanFrame> frames, Func<int, int>? sourceAt = null)
    {
        ArgumentNullException.ThrowIfNull(frames);
        var active = new Dictionary<Key, Session>();
        var results = new List<(int Order, J1939TransportMessage Message)>();
        var maxTs = long.MinValue;
        Dictionary<int, long>? maxTsBySource = sourceAt is null ? null : [];

        for (var i = 0; i < frames.Count; i++)
        {
            var f = frames[i];
            if (!f.IsExtended || f.Flags.HasFlag(CanFrameFlags.Remote) || f.IsError) continue;
            var ts = f.TimestampNanoseconds;
            maxTs = Math.Max(maxTs, ts);
            var source = sourceAt?.Invoke(i) ?? -1;
            if (maxTsBySource is not null)
            {
                var sourceMax = maxTsBySource.TryGetValue(source, out var previous) ? Math.Max(previous, ts) : ts;
                maxTsBySource[source] = sourceMax;
                if (active.Count > 0) ExpireTimedOut(active, results, sourceMax, source);
            }
            else if (active.Count > 0)
            {
                ExpireTimedOut(active, results, ts);
            }

            var pgn = RbgCanInsight.Dbc.J1939.ExtractPgn(f.Identifier);
            var sa = (byte)(f.Identifier & 0xFF);
            var ps = (byte)((f.Identifier >> 8) & 0xFF);
            if (pgn == TpCmPgn) HandleCm(active, results, f, i, sa, ps, source);
            else if (pgn == TpDtPgn) HandleDt(active, results, f, i, sa, ps, source);
            else if (pgn == EtpCmPgn) HandleEtpCm(active, results, f, i, sa, ps, source);
            else if (pgn == EtpDtPgn) HandleEtpDt(active, results, f, i, sa, ps, source);
        }

        if (maxTsBySource is not null)
            foreach (var (source, sourceMax) in maxTsBySource)
                if (active.Count > 0) ExpireTimedOut(active, results, sourceMax, source);

        foreach (var s in active.Values.ToArray())
        {
            var eofTs = maxTsBySource is null
                ? maxTs
                : maxTsBySource.GetValueOrDefault(s.Key.Source, long.MinValue);
            var timedOut = eofTs != long.MinValue &&
                TryElapsedNanoseconds(eofTs, s.LastActivity, out var elapsed) &&
                elapsed > (ulong)Limit(s);
            Finish(active, results, s, timedOut ? J1939TransportStatus.TimedOut : J1939TransportStatus.Incomplete,
                null, timedOut ? "Timeout before end of trace." : "Trace ended before the session completed.");
        }

        return results.OrderBy(r => r.Order).Select(r => r.Message).ToArray();
    }

    private static long Limit(Session s) =>
        s.Kind == J1939TransportKind.Bam ? BamTimeoutNanoseconds
        : s.LastCtsHold ? RtsCtsHoldTimeoutNanoseconds : RtsCtsTimeoutNanoseconds;

    private static void ExpireTimedOut(Dictionary<Key, Session> active,
        List<(int, J1939TransportMessage)> results, long now, int? source = null)
    {
        List<Session>? expired = null;
        foreach (var s in active.Values)
            if ((!source.HasValue || s.Key.Source == source.Value) &&
                TryElapsedNanoseconds(now, s.LastActivity, out var elapsed) &&
                elapsed > (ulong)Limit(s)) (expired ??= []).Add(s);
        if (expired == null) return;
        foreach (var s in expired)
            Finish(active, results, s, J1939TransportStatus.TimedOut, null,
                $"No activity for more than {Limit(s) / 1_000_000} ms.");
    }

    private static void HandleCm(Dictionary<Key, Session> active, List<(int, J1939TransportMessage)> results,
        CanFrame f, int index, byte sa, byte ps, int source)
    {
        if (f.DataLength < 8) return;
        var control = f.GetByte(0);
        switch (control)
        {
            case 32 or 16:
            {
                var key = new Key(source, f.Channel, sa, ps);
                if (active.TryGetValue(key, out var old))
                    Finish(active, results, old, J1939TransportStatus.Incomplete, null,
                        "Superseded by a new connection from the same source/destination.");
                var size = f.GetByte(1) | (f.GetByte(2) << 8);
                var declaredPackets = f.GetByte(3);
                var pgn = (uint)(f.GetByte(5) | (f.GetByte(6) << 8) | (f.GetByte(7) << 16));
                var expected = (size + 6) / 7;
                var s = new Session
                {
                    Key = key,
                    Kind = control == 32 ? J1939TransportKind.Bam : J1939TransportKind.RtsCts,
                    Pgn = pgn,
                    Size = size,
                    PacketCount = expected,
                    Start = f.TimestampNanoseconds,
                    LastActivity = f.TimestampNanoseconds
                };
                if (declaredPackets != expected)
                    s.Notes.Add($"Header declares {declaredPackets} packets but size {size} requires {expected}.");
                if (size < 9 || size > 1785)
                    s.Notes.Add($"Declared size {size} is outside the 9..1785 range.");
                Touch(s, f, index);
                active[key] = s;
                break;
            }
            case 17 or 19: // CTS / EndOfMsgACK are sent by the receiver
            {
                if (!active.TryGetValue(new Key(source, f.Channel, ps, sa), out var s) || s.Kind == J1939TransportKind.Etp) return;
                Touch(s, f, index);
                if (control == 17) s.LastCtsHold = f.GetByte(1) == 0;
                break;
            }
            case 255:
            {
                if (!active.TryGetValue(new Key(source, f.Channel, sa, ps), out var s) &&
                    !active.TryGetValue(new Key(source, f.Channel, ps, sa), out s)) return;
                if (s.Kind == J1939TransportKind.Etp) return;
                Touch(s, f, index);
                Finish(active, results, s, J1939TransportStatus.Aborted, f.GetByte(1), "Connection abort received.");
                break;
            }
        }
    }

    private static void HandleDt(Dictionary<Key, Session> active, List<(int, J1939TransportMessage)> results,
        CanFrame f, int index, byte sa, byte ps, int source)
    {
        if (f.DataLength < 1 || !active.TryGetValue(new Key(source, f.Channel, sa, ps), out var s) ||
            s.Kind == J1939TransportKind.Etp) return;
        Touch(s, f, index);
        var seq = f.GetByte(0);
        if (f.DataLength < 8)
        {
            s.Notes.Add($"TP.DT #{seq} at frame {index} has only {f.DataLength} bytes and was ignored.");
            return;
        }
        if (seq < 1 || seq > s.PacketCount)
        {
            s.Notes.Add($"TP.DT sequence {seq} at frame {index} is outside 1..{s.PacketCount} and was ignored.");
            return;
        }
        var data = new byte[7];
        for (var b = 0; b < 7; b++) data[b] = f.GetByte(b + 1);
        if (s.Received.TryGetValue(seq, out var first))
        {
            s.Duplicates.Add(seq);
            if (!first.Data.AsSpan().SequenceEqual(data))
                s.Notes.Add($"Duplicate TP.DT #{seq} at frame {index} differs from the first copy; the first was kept.");
            return;
        }
        if (seq < s.Highest) s.OutOfOrder = true;
        s.Highest = Math.Max(s.Highest, seq);
        s.Received[seq] = new J1939TransportPacket(seq, index, f.TimestampNanoseconds, data);
        if (s.Received.Count == s.PacketCount)
            Finish(active, results, s, J1939TransportStatus.Complete, null, null);
    }

    // ---------------------------------------------------------------- ETP (J1939-21 extended transport protocol)
    // ETP.CM control bytes: 20 RTS (size in bytes 2-5, PGN 6-8), 21 CTS (packet count byte 2, next packet 3-5),
    // 22 DPO (packet count byte 2, data packet offset 3-5), 23 EOMA (total size 2-5), 255 abort.
    // ETP.DT carries a sequence number 1..255 that is relative to the last DPO.

    private static void HandleEtpCm(Dictionary<Key, Session> active, List<(int, J1939TransportMessage)> results,
        CanFrame f, int index, byte sa, byte ps, int source)
    {
        if (f.DataLength < 8) return;
        var control = f.GetByte(0);
        switch (control)
        {
            case 20:
            {
                var key = new Key(source, f.Channel, sa, ps);
                if (active.TryGetValue(key, out var old))
                    Finish(active, results, old, J1939TransportStatus.Incomplete, null,
                        "Superseded by a new connection from the same source/destination.");
                var size = (long)f.GetByte(1) | ((long)f.GetByte(2) << 8) | ((long)f.GetByte(3) << 16) | ((long)f.GetByte(4) << 24);
                var pgn = (uint)(f.GetByte(5) | (f.GetByte(6) << 8) | (f.GetByte(7) << 16));
                var buffered = size <= MaxEtpBufferedBytes;
                var cappedSize = (int)Math.Min(size, int.MaxValue);
                var s = new Session
                {
                    Key = key,
                    Kind = J1939TransportKind.Etp,
                    Pgn = pgn,
                    Size = cappedSize,
                    PacketCount = (int)Math.Min((size + 6) / 7, int.MaxValue),
                    Start = f.TimestampNanoseconds,
                    LastActivity = f.TimestampNanoseconds,
                    Unbuffered = !buffered
                };
                if (size < 1786 || size > 117_440_505)
                    s.Notes.Add($"Declared size {size} is outside the 1786..117440505 range.");
                if (!buffered)
                    s.Notes.Add($"Declared size {size} exceeds the {MaxEtpBufferedBytes}-byte reassembly limit; packets are counted but not buffered.");
                Touch(s, f, index);
                active[key] = s;
                break;
            }
            case 21 or 23: // CTS / EOMA are sent by the receiver
            {
                if (!active.TryGetValue(new Key(source, f.Channel, ps, sa), out var s) || s.Kind != J1939TransportKind.Etp) return;
                Touch(s, f, index);
                if (control == 21) s.LastCtsHold = f.GetByte(1) == 0;
                break;
            }
            case 22: // DPO is sent by the transmitter
            {
                if (!active.TryGetValue(new Key(source, f.Channel, sa, ps), out var s) || s.Kind != J1939TransportKind.Etp) return;
                Touch(s, f, index);
                s.DataPacketOffset = f.GetByte(2) | (f.GetByte(3) << 8) | (f.GetByte(4) << 16);
                break;
            }
            case 255:
            {
                if (!active.TryGetValue(new Key(source, f.Channel, sa, ps), out var s) &&
                    !active.TryGetValue(new Key(source, f.Channel, ps, sa), out s)) return;
                if (s.Kind != J1939TransportKind.Etp) return;
                Touch(s, f, index);
                Finish(active, results, s, J1939TransportStatus.Aborted, f.GetByte(1), "Connection abort received.");
                break;
            }
        }
    }

    private static void HandleEtpDt(Dictionary<Key, Session> active, List<(int, J1939TransportMessage)> results,
        CanFrame f, int index, byte sa, byte ps, int source)
    {
        if (f.DataLength < 1 || !active.TryGetValue(new Key(source, f.Channel, sa, ps), out var s) ||
            s.Kind != J1939TransportKind.Etp) return;
        Touch(s, f, index);
        var seq = f.GetByte(0);
        if (f.DataLength < 8)
        {
            s.Notes.Add($"ETP.DT #{seq} at frame {index} has only {f.DataLength} bytes and was ignored.");
            return;
        }
        var absolute = s.DataPacketOffset + seq;
        if (seq < 1 || absolute > s.PacketCount)
        {
            s.Notes.Add($"ETP.DT sequence {seq} (packet {absolute}) at frame {index} is outside 1..{s.PacketCount} and was ignored.");
            return;
        }
        if (s.Unbuffered)
        {
            s.Highest = Math.Max(s.Highest, absolute);
            return;
        }
        var data = new byte[7];
        for (var b = 0; b < 7; b++) data[b] = f.GetByte(b + 1);
        if (s.Received.TryGetValue(absolute, out var first))
        {
            s.Duplicates.Add(absolute);
            if (!first.Data.AsSpan().SequenceEqual(data))
                s.Notes.Add($"Duplicate ETP.DT packet {absolute} at frame {index} differs from the first copy; the first was kept.");
            return;
        }
        if (absolute < s.Highest) s.OutOfOrder = true;
        s.Highest = Math.Max(s.Highest, absolute);
        s.Received[absolute] = new J1939TransportPacket(absolute, index, f.TimestampNanoseconds, data);
        if (s.Received.Count == s.PacketCount)
            Finish(active, results, s, J1939TransportStatus.Complete, null, null);
    }

    private static void Touch(Session s, CanFrame f, int index)
    {
        s.LastActivity = Math.Max(s.LastActivity, f.TimestampNanoseconds);
        s.FrameIndices.Add(index);
        s.FrameSequences.Add(f.Sequence);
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

    private static void Finish(Dictionary<Key, Session> active, List<(int, J1939TransportMessage)> results,
        Session s, J1939TransportStatus status, byte? abortReason, string? note)
    {
        active.Remove(s.Key);
        byte[]? payload = null;
        if (status == J1939TransportStatus.Complete)
        {
            payload = new byte[s.Size];
            var pos = 0;
            foreach (var p in s.Received.Values)
            {
                var n = Math.Min(7, s.Size - pos);
                Array.Copy(p.Data, 0, payload, pos, n);
                pos += n;
            }
        }
        var missing = s.Unbuffered
            ? []
            : Enumerable.Range(1, s.PacketCount).Where(n => !s.Received.ContainsKey(n)).Take(4096).ToArray();
        if (note != null) s.Notes.Add(note);
        var message = new J1939TransportMessage(
            s.Key.Channel, s.Key.Sa, s.Key.Da, s.Kind, s.Pgn, s.Size, s.PacketCount, status, payload,
            s.Received.Values.ToArray(), missing, s.Duplicates.ToArray(), s.OutOfOrder, abortReason,
            s.FrameIndices.ToArray(), s.FrameSequences.ToArray(), s.Start, s.LastActivity, s.Notes.ToArray(), s.Key.Source);
        results.Add((s.FrameIndices.Count > 0 ? s.FrameIndices[0] : 0, message));
    }
}
