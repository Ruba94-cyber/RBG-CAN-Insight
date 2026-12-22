namespace RbgCanInsight.Analysis.Events;

// =====================================================================================================================
// VEHICLE EVENT EXTENSION CONTRACT (read this before adding a detector)
//
// A detector turns a parsed trace into VehicleEvents (time, kind id, category, severity, source, frame evidence,
// description, confidence). Every event feeds the plot event strip, and later the Conversations view, the report and
// the AI export.
//
// ADDING A DETECTOR TOUCHES NO SHARED FILE. The list of slots (one per planned detector) is fixed in
// VehicleEventSlots.cs. To implement a slot, add ONE NEW FILE under Analysis/Events/ (for example
// Analysis/Events/BusError/BusErrorDetector.cs) containing a class like:
//
//     [VehicleEventDetector(VehicleEventSlots.BusError)]
//     public sealed class BusErrorDetector : IVehicleEventDetector
//     {
//         public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken) { ... }
//     }
//
// The registry finds it by reflection (public, non-abstract, public parameterless constructor, exactly one claim per
// slot, slot id must exist) and the pipeline runs it in slot order. A slot without a class is a stub and emits nothing.
// Do not edit VehicleEventSlots.cs, VehicleEventPipeline.cs, PlotEvent.cs, PlotEventBuilder.cs, PlotEventGrouper.cs or
// PlotLegendEntries.cs. If a slot is missing or a category is wrong, report it instead of editing.
//
// RULES FOR A DETECTOR
//  1. Stateless, thread-safe, deterministic, pure: no I/O, no clock, no randomness; same context -> same events.
//  2. Cancellable: call cancellationToken.ThrowIfCancellationRequested() at least every ~4096 loop iterations.
//  3. Read optional inputs from context.Services.Get<T>() and return nothing when they are absent. Never throw
//     because a trace has no relevant traffic. Never mutate context data.
//  4. Evidence: FrameIndices are indices into context.Frames. The first one is the frame opened on click; add the
//     other frames that justify the event. Only a bookmark may have none.
//  5. KindId: stable lower-case dot-separated id owned by the detector ("bus.error-burst", "nm.node-joined").
//  6. Category must be one the slot declares in VehicleEventSlots. The category decides the strip glyph and colour.
//  7. Description: English, one line, observed wording. Anything derived or guessed uses Confidence.Inferred (or
//     Hypothetical) AND says so in the description ("bus-off inferred from 150 ms of silence after 16 error frames").
//     Never claim a key, a fault or a cause that the trace cannot show.
//  8. Events need not be sorted; the pipeline sorts by (time, category, first frame index), stably, so ties keep slot
//     order and then emission order. Identical events emitted by two different slots are reduced to the earlier slot's.
//  9. A detector that throws (other than cancellation) is isolated: its events are dropped and the failure is
//     reported in VehicleEventRunResult.Failures; the other detectors still run.
// 10. Tests: use Synthetic.TraceBuilder, assert with VehicleEventValidator.Validate(events, frameCount) that evidence is
//     in range, and add a regression case for "no relevant traffic -> no events".
// 11. To appear on the strip, nothing else is needed: the strip kind is derived from the event category
//     (PlotEventBuilder.KindOf) and is offered in the filter once the slot is implemented.
// =====================================================================================================================

/// <summary>Everything a pipeline run produced.</summary>
public sealed record VehicleEventRunResult(
    IReadOnlyList<VehicleEvent> Events,
    IReadOnlyList<VehicleEventFailure> Failures);

/// <summary>A detector that threw and was isolated.</summary>
public sealed record VehicleEventFailure(string SlotId, string Message);

/// <summary>Runs the detectors of a registry in slot order and merges their events into one deterministic,
/// time-ordered list. See the extension contract at the top of this file.</summary>
public sealed class VehicleEventPipeline
{
    private static readonly Lazy<VehicleEventPipeline> DefaultPipeline =
        new(() => new VehicleEventPipeline(VehicleEventDetectorRegistry.Default));

    private static readonly Lazy<VehicleEventPipeline> CorePipeline =
        new(() => new VehicleEventPipeline(VehicleEventDetectorRegistry.Default, coreOnly: true));

    private readonly IReadOnlyList<VehicleEventStage> _stages;

    public VehicleEventPipeline(VehicleEventDetectorRegistry registry, bool coreOnly = false)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _stages = registry.ImplementedStages.Where(s => !coreOnly || s.Slot.IsCore).ToArray();
    }

    /// <summary>A pipeline over explicit stages (tests, or a caller that wants a custom detector set). Stages
    /// without a detector are skipped; the given order is the run order.</summary>
    public VehicleEventPipeline(IEnumerable<VehicleEventStage> stages)
    {
        ArgumentNullException.ThrowIfNull(stages);
        _stages = stages.Where(s => s.IsImplemented).ToArray();
    }

    /// <summary>Every implemented detector.</summary>
    public static VehicleEventPipeline Default => DefaultPipeline.Value;

    /// <summary>Only the built-in detectors that produce the original strip events.</summary>
    public static VehicleEventPipeline Core => CorePipeline.Value;

    /// <summary>The stages that will run, in order.</summary>
    public IReadOnlyList<VehicleEventStage> Stages => _stages;

    public IReadOnlyList<VehicleEvent> Run(VehicleEventContext context, CancellationToken cancellationToken = default) =>
        RunDetailed(context, cancellationToken).Events;

    public VehicleEventRunResult RunDetailed(VehicleEventContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var all = new List<VehicleEvent>();
        var failures = new List<VehicleEventFailure>();
        var seen = new Dictionary<(long, string, string, string, int), string>();

        foreach (var stage in _stages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<VehicleEvent> produced;
            try
            {
                produced = [.. stage.Detector!.Detect(context, cancellationToken)];
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failures.Add(new VehicleEventFailure(stage.Slot.Id, ex.Message));
                continue;
            }

            foreach (var raw in produced)
            {
                if (raw is null) continue;
                var ev = string.IsNullOrEmpty(raw.DetectorId) ? raw with { DetectorId = stage.Slot.Id } : raw;
                var key = (ev.TimestampNanoseconds, ev.KindId, ev.Source, ev.Description, ev.PrimaryFrameIndex);
                // Cross-detector duplicates keep the earlier slot's event; repeats inside one detector are kept.
                if (seen.TryGetValue(key, out var owner) && owner != stage.Slot.Id) continue;
                seen[key] = stage.Slot.Id;
                all.Add(ev);
            }
        }

        var ordered = all
            .OrderBy(e => e.TimestampNanoseconds)
            .ThenBy(e => e.Category)
            .ThenBy(e => e.PrimaryFrameIndex)
            .ToArray();
        return new VehicleEventRunResult(ordered, failures);
    }
}

/// <summary>Checks the evidence rules of the extension contract; detector tests call this on their output.</summary>
public static class VehicleEventValidator
{
    /// <summary>Problems found in <paramref name="events"/> (empty when the events honour the contract).</summary>
    public static IReadOnlyList<string> Validate(IReadOnlyList<VehicleEvent> events, int frameCount)
    {
        ArgumentNullException.ThrowIfNull(events);
        var problems = new List<string>();
        for (var i = 0; i < events.Count; i++)
        {
            var e = events[i];
            var label = $"#{i} {e.KindId}";
            if (string.IsNullOrWhiteSpace(e.Description)) problems.Add($"{label}: empty description");
            if (e.KindId != e.KindId.ToLowerInvariant() || e.KindId.Contains(' '))
                problems.Add($"{label}: kind id must be lower-case without spaces");
            if (e.FrameIndices.Count == 0 && e.Category != VehicleEventCategory.Marker)
                problems.Add($"{label}: no evidence frame");
            foreach (var index in e.FrameIndices)
                if (index < 0 || index >= frameCount) problems.Add($"{label}: frame index {index} outside 0..{frameCount - 1}");
            if (e.FrameIndices.Distinct().Count() != e.FrameIndices.Count)
                problems.Add($"{label}: duplicate frame indices");
            if (e.IsInferred && !e.Description.Contains("infer", StringComparison.OrdinalIgnoreCase) &&
                !e.Description.Contains("assum", StringComparison.OrdinalIgnoreCase) &&
                !e.Description.Contains("possible", StringComparison.OrdinalIgnoreCase) &&
                !e.Description.Contains("candidate", StringComparison.OrdinalIgnoreCase))
                problems.Add($"{label}: inferred event whose description does not say so");
        }
        return problems;
    }
}
