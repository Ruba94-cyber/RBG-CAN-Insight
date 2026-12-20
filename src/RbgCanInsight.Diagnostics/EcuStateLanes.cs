namespace RbgCanInsight.Diagnostics;

public enum EcuStateLaneKind { Session, Security, Communication, DtcSetting }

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
    public static IReadOnlyList<EcuStateSegment> Build(IReadOnlyList<DiagnosticStateChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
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
            }
        }
        result.AddRange(open.Values);
        return result.OrderBy(s => s.Ecu, StringComparer.Ordinal).ThenBy(s => s.Lane).ThenBy(s => s.StartNanoseconds).ToArray();
    }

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
