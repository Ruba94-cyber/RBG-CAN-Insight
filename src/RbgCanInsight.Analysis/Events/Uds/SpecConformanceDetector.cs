using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis.Events;

/// <summary>Service-bag input of <see cref="SpecConformanceDetector"/>: the loaded CDD/ODX catalogs.</summary>
public sealed class SpecConformanceCatalogs(IReadOnlyList<DidCatalog> catalogs)
{
    public IReadOnlyList<DidCatalog> Catalogs { get; } = catalogs ?? throw new ArgumentNullException(nameof(catalogs));
}

/// <summary>C4: spec-vs-trace conformance findings (SPC-0xx) as events. Produces nothing unless the caller supplied
/// <see cref="SpecConformanceCatalogs"/> through <see cref="VehicleEventContext.Services"/>. One event per aggregated
/// finding, at its first occurrence, citing the frames of the first transactions that prove it.</summary>
[VehicleEventDetector(VehicleEventSlots.SpecConformance)]
public sealed class SpecConformanceDetector : IVehicleEventDetector
{
    public const string KindPrefix = "spec.conformance.";

    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var inputs = context.Services.Get<SpecConformanceCatalogs>();
        if (inputs is null || inputs.Catalogs.Count == 0) return [];
        var transactions = UdsEventInputs.Transactions(context, cancellationToken);
        var report = SpecConformanceChecker.Check(transactions, inputs.Catalogs, cancellationToken);
        var events = new List<VehicleEvent>();
        foreach (var finding in report.Findings)
        {
            var evidence = UdsEventInputs.Evidence(finding.FrameIndices, context.Frames.Count);
            if (evidence.Count == 0) continue;
            var times = finding.Count > 1 ? $" ({finding.Count} occurrences)" : "";
            events.Add(new VehicleEvent(finding.TimestampNanoseconds, KindPrefix + finding.RuleId.ToLowerInvariant(),
                VehicleEventCategory.Conformance, UdsEventInputs.Map(finding.Severity),
                $"{finding.RuleId} {finding.Rule.Title}: {finding.Message}{times}", evidence, finding.Ecu,
                finding.RuleId == SpecConformanceChecker.VariantUnresolved.Id
                    ? VehicleEventConfidence.Inferred : VehicleEventConfidence.Observed));
        }
        return events;
    }
}
