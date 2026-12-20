using System.Globalization;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis.Events;

/// <summary>
/// V2: AUTOSAR CanNm / OSEK network management. Requires a confirmed <see cref="NmConfiguration"/> in the services
/// (without it the detector emits nothing, because an id range alone does not prove NM traffic). Control bits and
/// opcode flags are observed; node left, bus-sleep and wake-up are inferred from silence and say so.
/// </summary>
[VehicleEventDetector(VehicleEventSlots.NetworkManagement)]
public sealed class NmDetector : IVehicleEventDetector
{
    public const string FirstFrameKind = "nm.first-frame";
    public const string NodeJoinedKind = "nm.node-joined";
    public const string NodeLeftKind = "nm.node-left";
    public const string RepeatMessageKind = "nm.repeat-message-request";
    public const string SleepPrepareKind = "nm.sleep-prepare";
    public const string BusSleepKind = "nm.bus-sleep";
    public const string WakeUpKind = "nm.wake-up";
    public const string StoppedKind = "nm.nm-stopped";
    public const string ResumedKind = "nm.nm-resumed";
    public const string OsekRingKind = "nm.osek-ring";
    public const string OsekLimpHomeKind = "nm.osek-limphome";
    public const string OsekSleepAckKind = "nm.osek-sleep-ack";

    private sealed class NodeState
    {
        public long LastTime;
        public int LastIndex;
        public bool Active, Seen;
        public bool Rmr, Csr, LimpHome, SleepInd, SleepAck;
    }

    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var config = context.Services.Get<NmConfiguration>();
        var events = new List<VehicleEvent>();
        if (config is null || !config.IsValid) return events;

        var frames = context.Frames;
        var nodes = new SortedDictionary<int, NodeState>();
        var seenAny = false;
        var nmActive = false;        // NM traffic is currently flowing (not asleep / stopped)
        var stopped = false;          // NM silent while the bus carries other traffic
        var asleep = false;
        long lastNmTime = 0;
        var lastNmIndex = -1;
        var lastChannelIndex = -1;
        var ringSeen = false;

        for (var i = 0; i < frames.Count; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            var frame = frames[i];
            if (frame.IsError) continue;
            if (config.Channel is { } onlyChannel && frame.Channel != onlyChannel) continue;
            var t = frame.TimestampNanoseconds;
            var observation = NmFrameDecoder.TryDecode(frame, config);

            if (observation is null)
            {
                // Other traffic: NM may have stopped without the bus going to sleep.
                if (nmActive && t - lastNmTime >= config.BusSleepSilenceNanoseconds)
                {
                    events.Add(new VehicleEvent(lastNmTime, StoppedKind, VehicleEventCategory.NetworkManagement,
                        VehicleEventSeverity.Warning,
                        $"No NM frames for {Ms(t - lastNmTime)} while other traffic continues (NM stopped, inferred from silence)",
                        [lastNmIndex, i], "", VehicleEventConfidence.Inferred));
                    DeactivateAll(nodes);
                    nmActive = false;
                    stopped = true;
                    ringSeen = false;
                }
                lastChannelIndex = i;
                continue;
            }

            var label = NmFrameDecoder.NodeLabel(observation.Node);
            if (nmActive && t - lastNmTime >= config.BusSleepSilenceNanoseconds)
            {
                var onlyNmBefore = lastChannelIndex == lastNmIndex;
                events.Add(onlyNmBefore
                    ? new VehicleEvent(lastNmTime, BusSleepKind, VehicleEventCategory.NetworkManagement,
                        VehicleEventSeverity.Info,
                        $"No frames on the bus for {Ms(t - lastNmTime)} after the last NM frame (bus-sleep inferred from silence)",
                        [lastNmIndex, i], "", VehicleEventConfidence.Inferred)
                    : new VehicleEvent(lastNmTime, StoppedKind, VehicleEventCategory.NetworkManagement,
                        VehicleEventSeverity.Warning,
                        $"No NM frames for {Ms(t - lastNmTime)} while other traffic continued (NM stopped, inferred from silence)",
                        [lastNmIndex, i], "", VehicleEventConfidence.Inferred));
                DeactivateAll(nodes);
                nmActive = false;
                asleep = onlyNmBefore;
                stopped = !onlyNmBefore;
                ringSeen = false;
            }

            if (!nmActive && seenAny)
            {
                if (asleep)
                {
                    var awb = observation.ActiveWakeup
                        ? "active wake-up bit set in the frame"
                        : "first NM frame after the silence";
                    events.Add(new VehicleEvent(t, WakeUpKind, VehicleEventCategory.NetworkManagement,
                        VehicleEventSeverity.Info,
                        $"NM traffic after bus-sleep: candidate wake source {label} ({awb}); wake-up inferred from the silence before it",
                        [i, lastNmIndex], label, VehicleEventConfidence.Inferred));
                }
                else if (stopped)
                {
                    events.Add(new VehicleEvent(t, ResumedKind, VehicleEventCategory.NetworkManagement,
                        VehicleEventSeverity.Info, $"NM traffic resumed from {label} after {Ms(t - lastNmTime)}",
                        [i, lastNmIndex], label));
                }
            }

            if (!seenAny)
                events.Add(new VehicleEvent(t, FirstFrameKind, VehicleEventCategory.NetworkManagement,
                    VehicleEventSeverity.Info,
                    $"First network management frame, from {label} (id 0x{frame.Identifier:X}, mapping as configured)",
                    [i], label));
            seenAny = true;
            asleep = false;
            stopped = false;

            // Nodes that fell silent while NM continues have left.
            if (nmActive)
            {
                foreach (var (otherNode, other) in nodes)
                {
                    if (!other.Active || otherNode == observation.Node) continue;
                    if (t - other.LastTime < config.NodeTimeoutNanoseconds) continue;
                    other.Active = false;
                    var otherLabel = NmFrameDecoder.NodeLabel(otherNode);
                    events.Add(new VehicleEvent(other.LastTime, NodeLeftKind, VehicleEventCategory.NetworkManagement,
                        VehicleEventSeverity.Info,
                        $"{Cap(otherLabel)} stopped sending NM frames for {Ms(t - other.LastTime)} while others continue (left or ready to sleep, inferred from silence)",
                        [other.LastIndex, i], otherLabel, VehicleEventConfidence.Inferred));
                }
            }

            if (!nodes.TryGetValue(observation.Node, out var state)) nodes[observation.Node] = state = new NodeState();
            var rejoined = !state.Active;
            if (rejoined)
            {
                var pn = observation.PartialNetwork ? " (partial-network bit set)" : "";
                var again = state.Seen ? " again" : "";
                events.Add(new VehicleEvent(t, NodeJoinedKind, VehicleEventCategory.NetworkManagement,
                    VehicleEventSeverity.Info, $"{Cap(label)} sends NM frames{again}{pn}", [i], label));
                state.Rmr = state.Csr = state.LimpHome = state.SleepInd = state.SleepAck = false;
            }

            if (config.Flavor == NmFlavor.AutosarCan)
            {
                if (observation.RepeatMessageRequest && !state.Rmr)
                    events.Add(new VehicleEvent(t, RepeatMessageKind, VehicleEventCategory.NetworkManagement,
                        VehicleEventSeverity.Info, $"{Cap(label)} sets the repeat-message-request bit", [i], label));
                if (observation.CoordinatorSleepReady && !state.Csr)
                    events.Add(new VehicleEvent(t, SleepPrepareKind, VehicleEventCategory.NetworkManagement,
                        VehicleEventSeverity.Info, $"{Cap(label)} sets the coordinator-sleep-ready bit (sleep preparation)", [i], label));
                state.Rmr = observation.RepeatMessageRequest;
                state.Csr = observation.CoordinatorSleepReady;
            }
            else
            {
                if (observation.OsekRing && !ringSeen)
                {
                    events.Add(new VehicleEvent(t, OsekRingKind, VehicleEventCategory.NetworkManagement,
                        VehicleEventSeverity.Info, $"OSEK ring message from {label}: logical ring observed", [i], label));
                    ringSeen = true;
                }
                if (observation.OsekLimpHome && !state.LimpHome)
                    events.Add(new VehicleEvent(t, OsekLimpHomeKind, VehicleEventCategory.NetworkManagement,
                        VehicleEventSeverity.Warning, $"{Cap(label)} sends an OSEK limp-home message", [i], label));
                if (observation.OsekSleepIndication && !state.SleepInd)
                    events.Add(new VehicleEvent(t, SleepPrepareKind, VehicleEventCategory.NetworkManagement,
                        VehicleEventSeverity.Info, $"{Cap(label)} sets the OSEK sleep indication (sleep preparation)", [i], label));
                if (observation.OsekSleepAcknowledge && !state.SleepAck)
                    events.Add(new VehicleEvent(t, OsekSleepAckKind, VehicleEventCategory.NetworkManagement,
                        VehicleEventSeverity.Info, $"{Cap(label)} sets the OSEK sleep acknowledge", [i], label));
                state.LimpHome = observation.OsekLimpHome;
                state.SleepInd = observation.OsekSleepIndication;
                state.SleepAck = observation.OsekSleepAcknowledge;
            }

            state.Active = true;
            state.Seen = true;
            state.LastTime = t;
            state.LastIndex = i;
            nmActive = true;
            lastNmTime = t;
            lastNmIndex = i;
            lastChannelIndex = i;
        }
        return events;
    }

    private static void DeactivateAll(SortedDictionary<int, NodeState> nodes)
    {
        foreach (var state in nodes.Values) state.Active = false;
    }

    private static string Ms(long nanoseconds) =>
        nanoseconds >= 1_000_000_000L
            ? string.Create(CultureInfo.InvariantCulture, $"{nanoseconds / 1e9:F1} s")
            : string.Create(CultureInfo.InvariantCulture, $"{nanoseconds / 1e6:F1} ms");

    private static string Cap(string text) => char.ToUpperInvariant(text[0]) + text[1..];
}
