namespace RbgCanInsight.Diagnostics;

public enum EcuStateLaneKind { Session, Security, Communication, DtcSetting, Authentication, ResponseOnEvent }

/// <summary>A stretch of time in which one state lane of one ECU had the same value. <see cref="EndNanoseconds"/> is
/// null for the last segment of a lane. An <see cref="Inferred"/> segment starts at an assumed change (S3 expiry).</summary>
public sealed record EcuStateSegment(
    string Ecu, EcuStateLaneKind Lane, string State, long StartNanoseconds, long? EndNanoseconds, bool Inferred,
    IReadOnlyList<int> FrameIndices);

/// <summary>Turns the state changes of <see cref="DiagnosticSessionStateTracker"/> into per-ECU lanes
/// (session, security, communication, DTC setting). Only observed values start a segment; before the first
/// observation a lane has no segment at all (unknown, never "default").</summary>
public static class EcuStateLanes
{
    public static IReadOnlyList<EcuStateSegment> Build(IReadOnlyList<DiagnosticStateChange> changes) => Build(changes, null);

    /// <summary>As <see cref="Build(IReadOnlyList{DiagnosticStateChange})"/>; an expired ResponseOnEvent window (only
    /// where <see cref="RoeSetup.WindowExpired"/> is proven) starts a "Response on event window expired" segment.</summary>
    public static IReadOnlyList<EcuStateSegment> Build(IReadOnlyList<DiagnosticStateChange> changes, RoeReport? roeReport)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (roeReport is not null)
        {
            var extra = roeReport.Setups.Where(s => s is { WindowExpired: true, WindowDeadlineNanoseconds: not null })
                .Select(s => new DiagnosticStateChange(s.Ecu, DiagnosticStateChangeKind.ResponseOnEventChanged,
                    s.WindowDeadlineNanoseconds!.Value, RoeWindowExpiredValue, s.FrameIndices, "ResponseOnEvent window expired"));
            changes = changes.Concat(extra).ToArray();
        }
        var open = new Dictionary<(string Ecu, EcuStateLaneKind Lane), EcuStateSegment>();
        var result = new List<EcuStateSegment>();

        void Set(DiagnosticStateChange change, EcuStateLaneKind lane, string state)
        {
            var key = (change.Ecu, lane);
            if (open.TryGetValue(key, out var current))
            {
                if (current.State == state) return;
                result.Add(current with { EndNanoseconds = change.TimestampNanoseconds });
            }
            open[key] = new EcuStateSegment(change.Ecu, lane, state, change.TimestampNanoseconds, null, change.Inferred,
                change.FrameIndices);
        }

        foreach (var change in changes.OrderBy(c => c.TimestampNanoseconds))
        {
            switch (change.Kind)
            {
                case DiagnosticStateChangeKind.SessionChanged:
                    Set(change, EcuStateLaneKind.Session, SessionName(change.Value ?? 0));
                    break;
                case DiagnosticStateChangeKind.EcuReset:
                case DiagnosticStateChangeKind.SessionFallbackInferred:
                    Set(change, EcuStateLaneKind.Session, SessionName(0x01));
                    break;
                case DiagnosticStateChangeKind.SecurityUnlocked:
                    Set(change, EcuStateLaneKind.Security, $"Unlocked level 0x{change.Value ?? 0:X2}");
                    break;
                case DiagnosticStateChangeKind.SecurityLockedByReset:
                case DiagnosticStateChangeKind.SecurityLockedBySession:
                    Set(change, EcuStateLaneKind.Security, "Locked");
                    break;
                case DiagnosticStateChangeKind.CommunicationControlChanged:
                    Set(change, EcuStateLaneKind.Communication, CommunicationState(change.Value ?? 0));
                    break;
                case DiagnosticStateChangeKind.CommunicationRestored:
                    Set(change, EcuStateLaneKind.Communication, CommunicationState(0));
                    break;
                case DiagnosticStateChangeKind.DtcSettingChanged:
                    Set(change, EcuStateLaneKind.DtcSetting, change.Value == 0x01 ? "DTC setting on" : "DTC setting off");
                    break;
                case DiagnosticStateChangeKind.DtcSettingRestored:
                    Set(change, EcuStateLaneKind.DtcSetting, "DTC setting on");
                    break;
                case DiagnosticStateChangeKind.AuthenticationChanged:
                    Set(change, EcuStateLaneKind.Authentication,
                        AuthenticationAnalyzer.StateName((AuthenticationState)(change.Value ?? 0)));
                    break;
                case DiagnosticStateChangeKind.ResponseOnEventChanged when ResponseOnEventState(change.Value ?? -1) is { } roe:
                    Set(change, EcuStateLaneKind.ResponseOnEvent, roe);
                    break;
            }
        }
        result.AddRange(open.Values);
        return result.OrderBy(s => s.Ecu, StringComparer.Ordinal).ThenBy(s => s.Lane).ThenBy(s => s.StartNanoseconds).ToArray();
    }

    /// <summary>Lane text for a confirmed 0x86 eventType: setup types configure an event, 0x05 starts events,
    /// 0x00 stops them and 0x06 clears the configuration. reportActivatedEvents (0x04) changes nothing.</summary>
    public const int RoeWindowExpiredValue = 0x100;

    public static string? ResponseOnEventState(int eventType) =>
        eventType == RoeWindowExpiredValue ? "Response on event window expired" : (eventType & 0x3F) switch
        {
            0x01 or 0x02 or 0x03 or 0x07 => "Response on event configured",
            0x05 => "Response on event active",
            0x00 => "Response on event stopped",
            0x06 => "Response on event cleared",
            _ => null
        };

    public static string SessionName(int session) => session switch
    {
        0x01 => "Default session (0x01)",
        0x02 => "Programming session (0x02)",
        0x03 => "Extended session (0x03)",
        0x04 => "Safety system session (0x04)",
        _ => $"Session 0x{session:X2}"
    };

    public static string CommunicationState(int control) => control switch
    {
        0x00 => "Rx and Tx enabled",
        0x01 => "Rx enabled, Tx disabled",
        0x02 => "Rx disabled, Tx enabled",
        0x03 => "Rx and Tx disabled",
        _ => $"Communication control 0x{control:X2}"
    };
}
