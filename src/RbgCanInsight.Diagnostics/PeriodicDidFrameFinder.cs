using RbgCanInsight.Domain;

namespace RbgCanInsight.Diagnostics;

/// <summary>A periodic data identifier message (service 0x2A response stream): one CAN frame whose first byte is the
/// 1-byte periodic DID (the low byte of 0xF2xx) followed by the data.</summary>
public sealed record PeriodicDidFrame(
    int FrameIndex,
    int Channel,
    uint Identifier,
    bool IsExtended,
    byte PeriodicDidByte,
    int Did,
    byte[] Data,
    DiagnosticEcuKey? Ecu);

/// <summary>Finds the CAN identifiers an ECU uses to stream periodic DIDs after a confirmed 0x2A schedule. A frame only
/// counts while its first byte is a scheduled periodic DID; an identifier is accepted when it has at least
/// <c>minOccurrences</c> such frames and at least <c>minShare</c> of its frames inside the active window match.</summary>
public static class PeriodicDidFrameFinder
{
    private sealed record State(long Timestamp, Dictionary<byte, DiagnosticEcuKey> Active);

    public static IReadOnlyList<PeriodicDidFrame> Find(
        IReadOnlyList<CanFrame> frames,
        IReadOnlyList<PeriodicDidEvent> schedule,
        IReadOnlySet<(int Channel, uint Identifier)>? excludedIdentifiers = null,
        int minOccurrences = 3,
        double minShare = 0.8)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(schedule);
        if (schedule.Count == 0 || frames.Count == 0) return [];

        // Timeline of the active periodic DID bytes per channel (channel of the ECU's answers).
        var timelines = new Dictionary<int, List<State>>();
        var current = new Dictionary<int, Dictionary<byte, DiagnosticEcuKey>>();
        foreach (var ev in schedule.OrderBy(e => e.TimestampNanoseconds))
        {
            var channel = ev.Ecu.Channel;
            if (!current.TryGetValue(channel, out var active))
                current[channel] = active = [];
            if (ev.IsStop)
            {
                if (ev.PeriodicDidBytes.Count == 0)
                    foreach (var key in active.Where(p => p.Value == ev.Ecu).Select(p => p.Key).ToArray())
                        active.Remove(key);
                else
                    foreach (var b in ev.PeriodicDidBytes) active.Remove(b);
            }
            else
            {
                foreach (var b in ev.PeriodicDidBytes) active[b] = ev.Ecu;
            }
            if (!timelines.TryGetValue(channel, out var list)) timelines[channel] = list = [];
            list.Add(new State(ev.TimestampNanoseconds, new Dictionary<byte, DiagnosticEcuKey>(active)));
        }

        var matches = new Dictionary<(int, uint, bool), List<PeriodicDidFrame>>();
        var inWindow = new Dictionary<(int, uint, bool), int>();
        for (var index = 0; index < frames.Count; index++)
        {
            var frame = frames[index];
            if (frame.IsError || frame.Flags.HasFlag(CanFrameFlags.Remote) || frame.DataLength < 2) continue;
            if (!timelines.TryGetValue(frame.Channel, out var states)) continue;
            if (excludedIdentifiers?.Contains((frame.Channel, frame.Identifier)) == true) continue;
            var state = StateAt(states, frame.TimestampNanoseconds);
            if (state is null || state.Active.Count == 0) continue;
            var key = (frame.Channel, frame.Identifier, frame.IsExtended);
            inWindow[key] = inWindow.GetValueOrDefault(key) + 1;
            var first = frame.GetByte(0);
            if (!state.Active.TryGetValue(first, out var ecu)) continue;
            if (!matches.TryGetValue(key, out var list)) matches[key] = list = [];
            var payload = frame.GetPayload();
            list.Add(new PeriodicDidFrame(index, frame.Channel, frame.Identifier, frame.IsExtended, first,
                0xF200 | first, payload[1..], ecu));
        }

        var result = new List<PeriodicDidFrame>();
        foreach (var (key, list) in matches)
        {
            if (list.Count < minOccurrences || list.Count < minShare * inWindow[key]) continue;
            result.AddRange(list);
        }
        return result.OrderBy(f => f.FrameIndex).ToArray();
    }

    private static State? StateAt(List<State> states, long timestamp)
    {
        // Last state at or before the timestamp (states are in time order).
        int lo = 0, hi = states.Count - 1, found = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >>> 1;
            if (states[mid].Timestamp <= timestamp) { found = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return found < 0 ? null : states[found];
    }
}
