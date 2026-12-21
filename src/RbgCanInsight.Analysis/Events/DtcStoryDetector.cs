using RbgCanInsight.Diagnostics;
using RbgCanInsight.Diagnostics.Obd;

namespace RbgCanInsight.Analysis.Events;

/// <summary>V6: DTC story events across UDS 0x19 / 0x14 and OBD modes 03/07/0A/04: status-bit changes, acknowledged
/// clears, clears whose result cannot be confirmed, and DTCs that come back after an acknowledged clear. J1939
/// lifecycle events belong to the J1939 slot and are not repeated here, although the story model includes them.</summary>
[VehicleEventDetector(VehicleEventSlots.DtcStory)]
public sealed class DtcStoryDetector : IVehicleEventDetector
{
    private const int MaxEvidenceFrames = 16;

    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var transactions = context.Conversations
            .Select(c => c.Transaction).Where(t => t is not null).Select(t => t!)
            .Distinct(ReferenceEqualityComparer.Instance).Cast<DiagnosticTransaction>().ToArray();
        var observations = new List<DtcObservation>(DtcObservationSources.FromUds(transactions));
        if (context.Frames.Count > 0)
            observations.AddRange(DtcObservationSources.FromObd(ObdDecoder.Decode(context.Frames, cancellationToken: cancellationToken)));
        if (observations.Count == 0) return [];

        var report = DtcLifecycleBuilder.Build(observations, cancellationToken);
        // "Drive cycle N" is only added when the user confirmed ignition or engine signals; bus-silence cycles stay out
        // of the DTC wording so existing event text does not change.
        var cycles = context.Services.Has<DriveCycleInputs>()
            ? DriveCycleSegmenter.Build(context.Frames, context.Conversations, context.Services.Get<DriveCycleSettings>(),
                context.Services.Get<DriveCycleInputs>(), cancellationToken)
            : null;
        var events = new List<VehicleEvent>();
        foreach (var story in report.Stories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var step in story.Steps)
            {
                var (kind, severity) = step.Kind switch
                {
                    DtcStoryStepKind.StatusChanged => ("dtc.story.status-changed", VehicleEventSeverity.Info),
                    DtcStoryStepKind.Cleared => ("dtc.story.cleared", VehicleEventSeverity.Info),
                    DtcStoryStepKind.ClearUnconfirmed => ("dtc.story.clear-unconfirmed", VehicleEventSeverity.Warning),
                    DtcStoryStepKind.Reappeared => ("dtc.story.reappeared", VehicleEventSeverity.Warning),
                    _ => (null, VehicleEventSeverity.Info)
                };
                if (kind is null) continue;
                var evidence = step.FrameIndices.Where(i => i >= 0 && i < context.Frames.Count)
                    .Distinct().Take(MaxEvidenceFrames).ToArray();
                if (evidence.Length == 0) continue;
                var cycle = cycles is null ? 0 : cycles.CycleNumberAt(evidence[0]);
                var text = $"DTC {story.CodeText} on {story.Ecu}: {Describe(step)}" + (cycle > 0 ? $" (drive cycle {cycle})" : "");
                events.Add(new VehicleEvent(step.TimestampNanoseconds, kind, VehicleEventCategory.Dtc, severity, text,
                    evidence, story.Ecu));
            }
        }
        return events;
    }

    private static string Describe(DtcStoryStep step) => step.Kind switch
    {
        DtcStoryStepKind.Cleared => "cleared (clear command acknowledged)",
        _ => step.Text
    };
}
