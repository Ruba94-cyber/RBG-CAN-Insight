using System.Globalization;
using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis.Events;

/// <summary>U4: SecurityAccess analytics as events (unlock, rejected key, lockout, delay, seed anomalies). Only timing,
/// sequence and outcome are reported; seeds and keys are never read out and key validity is never claimed.</summary>
[VehicleEventDetector(VehicleEventSlots.SecurityAccess)]
public sealed class SecurityAccessDetector : IVehicleEventDetector
{
    public const string UnlockedKind = "security.unlocked";
    public const string FindingPrefix = "security.";

    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var transactions = UdsEventInputs.Transactions(context, cancellationToken);
        var report = SecurityAccessAnalyzer.Analyze(transactions, cancellationToken);
        var count = context.Frames.Count;
        var events = new List<VehicleEvent>();

        foreach (var attempt in report.Attempts.Where(a => a.Outcome == SecurityAttemptOutcome.Unlocked))
        {
            var evidence = UdsEventInputs.Evidence(attempt.FrameIndices.TakeLast(2).Concat(attempt.FrameIndices).ToArray(), count);
            if (evidence.Count == 0) continue;
            events.Add(new VehicleEvent(attempt.KeyTimestampNanoseconds ?? attempt.SeedTimestampNanoseconds, UnlockedKind,
                VehicleEventCategory.DiagnosticState, VehicleEventSeverity.Info,
                string.Create(CultureInfo.InvariantCulture, $"Security level 0x{attempt.Level:X2} unlocked (positive sendKey response)") +
                (attempt.SeedToKeyMilliseconds is { } ms
                    ? string.Create(CultureInfo.InvariantCulture, $"; key sent {ms:F0} ms after the seed") : ""),
                evidence, attempt.Ecu));
        }

        foreach (var finding in report.Findings)
        {
            var evidence = UdsEventInputs.Evidence(finding.FrameIndices, count);
            if (evidence.Count == 0) continue;
            events.Add(new VehicleEvent(finding.TimestampNanoseconds, FindingPrefix + finding.RuleId.ToLowerInvariant(),
                VehicleEventCategory.DiagnosticState, UdsEventInputs.Map(finding.Severity),
                $"{finding.RuleId} {finding.Rule.Title}: {finding.Message}", evidence, finding.Ecu));
        }
        return events;
    }
}
