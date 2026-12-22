using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis.Events;

/// <summary>U2: structural UDS conformance findings (CNF-0xx) as events. Observed wording only; each event cites the
/// request and response frames of the transaction.</summary>
[VehicleEventDetector(VehicleEventSlots.UdsConformance)]
public sealed class UdsConformanceDetector : IVehicleEventDetector
{
    public const string KindPrefix = "uds.conformance.";

    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var transactions = UdsEventInputs.Transactions(context, cancellationToken);
        var events = new List<VehicleEvent>();
        foreach (var finding in UdsConformanceChecker.Check(transactions, cancellationToken))
        {
            var evidence = UdsEventInputs.Evidence(finding.FrameIndices, context.Frames.Count);
            if (evidence.Count == 0) continue;
            events.Add(new VehicleEvent(finding.TimestampNanoseconds, KindPrefix + finding.RuleId.ToLowerInvariant(),
                VehicleEventCategory.Conformance, UdsEventInputs.Map(finding.Severity),
                $"{finding.RuleId} {finding.Rule.Title}: {finding.Message}", evidence, finding.Ecu));
        }
        return events;
    }
}
