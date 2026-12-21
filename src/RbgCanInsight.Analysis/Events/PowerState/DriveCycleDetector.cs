using System.Globalization;

namespace RbgCanInsight.Analysis.Events;

/// <summary>
/// T5: drive cycle start and end events from <see cref="DriveCycleSegmenter"/>. With confirmed ignition or engine
/// signals the events are observed; with only bus traffic they are inferred from silence and reported only when the
/// trace holds more than one cycle (a single cycle is the trace itself). A cycle that was already running at the start
/// of the recording, or still running at its end, gets no start / end event because its real boundary is unknown.
/// Optional inputs: <see cref="DriveCycleSettings"/>, <see cref="DriveCycleInputs"/>.
/// </summary>
[VehicleEventDetector(VehicleEventSlots.DriveCycle)]
public sealed class DriveCycleDetector : IVehicleEventDetector
{
    public const string StartKind = "cycle.start";
    public const string EndKind = "cycle.end";

    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var model = DriveCycleSegmenter.Build(context.Frames, context.Conversations,
            context.Services.Get<DriveCycleSettings>(), context.Services.Get<DriveCycleInputs>(), cancellationToken);
        if (model.Cycles.Count == 0 || (model.Basis == DriveCycleBasis.BusSilence && model.Cycles.Count < 2)) return [];

        var events = new List<VehicleEvent>();
        var how = model.Basis switch
        {
            DriveCycleBasis.Ignition => "ignition",
            DriveCycleBasis.Engine => "engine running",
            _ => "bus activity, inferred from silence"
        };
        var confidence = model.Basis == DriveCycleBasis.BusSilence ? VehicleEventConfidence.Inferred : VehicleEventConfidence.Observed;
        foreach (var c in model.Cycles)
        {
            if (c.StartFrameIndex < 0 || c.EndFrameIndex < 0) continue;
            if (!c.StartsBeforeTrace)
                events.Add(new VehicleEvent(c.StartNanoseconds, StartKind, VehicleEventCategory.PowerState, VehicleEventSeverity.Info,
                    $"Drive cycle {c.Number} started (based on {how})", [c.StartFrameIndex], "", confidence));
            if (!c.EndsAfterTrace)
                events.Add(new VehicleEvent(c.EndNanoseconds, EndKind, VehicleEventCategory.PowerState, VehicleEventSeverity.Info,
                    string.Create(CultureInfo.InvariantCulture,
                        $"Drive cycle {c.Number} ended after {c.DurationNanoseconds / 1e9:0.0} s (based on {how}); engine {(c.EngineRan ? $"ran {c.EngineRunNanoseconds / 1e9:0.0} s" : "not seen running")}, {c.NrcCount} negative response(s), {c.DtcReported} DTC report(s)"),
                    [c.EndFrameIndex], "", confidence));
        }
        return events;
    }
}
