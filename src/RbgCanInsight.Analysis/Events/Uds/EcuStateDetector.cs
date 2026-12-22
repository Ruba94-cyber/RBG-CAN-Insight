using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis.Events;

/// <summary>U8: ECU state timeline as events: session changes, security unlock/lock, resets, communication control and
/// DTC setting. Everything comes from positive responses; the possible fall-back to the default session after an
/// S3 silence is added as an inferred event and says so.</summary>
[VehicleEventDetector(VehicleEventSlots.EcuState)]
public sealed class EcuStateDetector : IVehicleEventDetector
{
    public const string SessionKind = "ecu.session";
    public const string SecurityUnlockedKind = "ecu.security-unlocked";
    public const string SecurityLockedKind = "ecu.security-locked";
    public const string ResetKind = "ecu.reset";
    public const string CommunicationKind = "ecu.communication";
    public const string CommunicationRestoredKind = "ecu.communication-restored";
    public const string DtcSettingKind = "ecu.dtc-setting";
    public const string DtcSettingRestoredKind = "ecu.dtc-setting-restored";
    public const string ResponseOnEventKind = "ecu.response-on-event";
    public const string S3ExpiredKind = "ecu.s3-expired";
    public const string AuthenticationKind = "ecu.authentication";
    public const string AuthenticationLostKind = "ecu.authentication-lost";
    public const string AuthenticationFindingPrefix = "ecu.authentication.finding.";
    public const string RoeEventKind = "ecu.roe-event";

    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var transactions = UdsEventInputs.Transactions(context, cancellationToken);
        var events = new List<VehicleEvent>();
        if (transactions.Count == 0) return events;
        var options = new DiagnosticStateOptions
        {
            InferS3Expiry = true,
            TraceEndNanoseconds = context.Frames.Count > 0 ? context.Frames[^1].TimestampNanoseconds : null
        };
        var tracker = DiagnosticSessionStateTracker.Reconstruct(transactions, options);
        var unlocked = new HashSet<string>(StringComparer.Ordinal);
        var count = context.Frames.Count;
        var i = 0;
        foreach (var change in tracker.Changes)
        {
            if ((i++ & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var evidence = UdsEventInputs.Evidence(change.FrameIndices, count);
            if (evidence.Count == 0) continue;
            string? kind = null;
            var severity = VehicleEventSeverity.Info;
            var text = change.Description;
            switch (change.Kind)
            {
                case DiagnosticStateChangeKind.SessionChanged:
                    kind = SessionKind;
                    text = $"{EcuStateLanes.SessionName(change.Value ?? 0)} confirmed";
                    break;
                case DiagnosticStateChangeKind.SecurityUnlocked:
                    kind = SecurityUnlockedKind;
                    unlocked.Add(change.Ecu);
                    break;
                case DiagnosticStateChangeKind.SecurityLockedByReset:
                case DiagnosticStateChangeKind.SecurityLockedBySession:
                    if (unlocked.Remove(change.Ecu)) kind = SecurityLockedKind;
                    break;
                case DiagnosticStateChangeKind.EcuReset:
                    kind = ResetKind;
                    break;
                case DiagnosticStateChangeKind.CommunicationControlChanged:
                    kind = CommunicationKind;
                    if (change.Value is not 0) severity = VehicleEventSeverity.Warning;
                    text = $"Communication: {EcuStateLanes.CommunicationState(change.Value ?? 0)} (confirmed)";
                    break;
                case DiagnosticStateChangeKind.CommunicationRestored:
                    kind = CommunicationRestoredKind;
                    break;
                case DiagnosticStateChangeKind.DtcSettingChanged:
                    kind = DtcSettingKind;
                    if (change.Value == 0x02) severity = VehicleEventSeverity.Warning;
                    break;
                case DiagnosticStateChangeKind.DtcSettingRestored:
                    kind = DtcSettingRestoredKind;
                    break;
                case DiagnosticStateChangeKind.ResponseOnEventChanged:
                    kind = ResponseOnEventKind;
                    break;
                case DiagnosticStateChangeKind.AuthenticationChanged:
                    kind = change.Value == (int)AuthenticationState.DeAuthenticated ? AuthenticationLostKind : AuthenticationKind;
                    break;
                case DiagnosticStateChangeKind.SessionFallbackInferred:
                    kind = S3ExpiredKind;
                    severity = VehicleEventSeverity.Warning;
                    unlocked.Remove(change.Ecu);
                    break;
            }
            if (kind is null) continue;
            events.Add(new VehicleEvent(change.TimestampNanoseconds, kind, VehicleEventCategory.DiagnosticState, severity,
                text, evidence, change.Ecu,
                change.Inferred ? VehicleEventConfidence.Inferred : VehicleEventConfidence.Observed));
        }

        foreach (var finding in AuthenticationAnalyzer.Analyze(transactions, cancellationToken).Findings)
        {
            var evidence = UdsEventInputs.Evidence(finding.FrameIndices, count);
            if (evidence.Count == 0) continue;
            events.Add(new VehicleEvent(finding.TimestampNanoseconds, AuthenticationFindingPrefix + finding.RuleId.ToLowerInvariant(),
                VehicleEventCategory.DiagnosticState, UdsEventInputs.Map(finding.Severity),
                $"{finding.RuleId} {finding.Rule.Title}: {finding.Message}", evidence, finding.Ecu));
        }

        // Only responses that match a recorded ResponseOnEvent setup become events; orphans stay orphans.
        foreach (var roe in ResponseOnEventTracker.Analyze(transactions, cancellationToken).Events)
        {
            if (roe.Status is not (RoeLinkStatus.Linked or RoeLinkStatus.LinkedStartNotObserved)) continue;
            var evidence = UdsEventInputs.Evidence(roe.FrameIndices, count);
            if (evidence.Count == 0) continue;
            events.Add(new VehicleEvent(roe.TimestampNanoseconds, RoeEventKind, VehicleEventCategory.DiagnosticState,
                VehicleEventSeverity.Info, roe.Description, evidence, roe.Ecu));
        }
        return events.OrderBy(e => e.TimestampNanoseconds).ToList();
    }
}
