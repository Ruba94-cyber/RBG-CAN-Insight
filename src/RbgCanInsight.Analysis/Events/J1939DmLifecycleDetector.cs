using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis.Events;

/// <summary>V5: J1939 diagnostic-message lifecycle events (DM1 activation / deactivation / lamps, DM2 stored DTCs,
/// DM3 / DM11 clear requests and their answers, DM13 broadcasts, aborted DM transfers).</summary>
[VehicleEventDetector(VehicleEventSlots.J1939Lifecycle)]
public sealed class J1939DmLifecycleDetector : IVehicleEventDetector
{
    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var frames = context.Frames;
        // Cheap pre-check: nothing to do without a 29-bit frame.
        var any = false;
        for (var i = 0; i < frames.Count; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (frames[i].IsExtended) { any = true; break; }
        }
        if (!any) return [];

        var result = J1939DmLifecycle.Analyze(frames, null, cancellationToken);
        var events = new List<VehicleEvent>(result.Events.Count);
        foreach (var e in result.Events)
        {
            var evidence = e.FrameIndices.Where(i => i >= 0 && i < frames.Count).Distinct().ToArray();
            if (evidence.Length == 0) continue;
            var (kind, severity) = Map(e);
            events.Add(new VehicleEvent(e.TimestampNanoseconds, kind, VehicleEventCategory.Dtc, severity,
                e.Description, evidence, J1939DmLifecycle.EcuLabel(e.SourceAddress)));
        }
        return events;
    }

    private static (string Kind, VehicleEventSeverity Severity) Map(J1939DmEvent e) => e.Kind switch
    {
        J1939DmEventKind.Activated => ("dtc.j1939.activated", VehicleEventSeverity.Warning),
        J1939DmEventKind.Reactivated => ("dtc.j1939.reactivated", VehicleEventSeverity.Warning),
        J1939DmEventKind.OccurrenceIncreased => ("dtc.j1939.occurrence", VehicleEventSeverity.Warning),
        J1939DmEventKind.Deactivated => ("dtc.j1939.deactivated", VehicleEventSeverity.Info),
        J1939DmEventKind.LampChanged => ("dtc.j1939.lamp", VehicleEventSeverity.Info),
        J1939DmEventKind.StoredReported => ("dtc.j1939.stored", VehicleEventSeverity.Info),
        J1939DmEventKind.StoredDisappeared => ("dtc.j1939.stored-gone", VehicleEventSeverity.Info),
        J1939DmEventKind.ClearRequested => ("dtc.j1939.clear-requested", VehicleEventSeverity.Info),
        J1939DmEventKind.ClearAcknowledged => ("dtc.j1939.clear-acknowledged", VehicleEventSeverity.Info),
        J1939DmEventKind.ClearRejected => ("dtc.j1939.clear-rejected", VehicleEventSeverity.Warning),
        J1939DmEventKind.ClearUnanswered => ("dtc.j1939.clear-unanswered", VehicleEventSeverity.Warning),
        J1939DmEventKind.TransportFailed => ("dtc.j1939.transfer-failed", VehicleEventSeverity.Warning),
        J1939DmEventKind.FreezeFrameStored => ("dtc.j1939.freeze-frame", VehicleEventSeverity.Info),
        _ => ("dtc.j1939.dm13", VehicleEventSeverity.Info)
    };
}
