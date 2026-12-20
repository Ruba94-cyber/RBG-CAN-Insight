using System.Globalization;
using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis.Events;

/// <summary>
/// V3: wake / sleep and power-state events. Sources: (a) long silence on the trace followed by traffic (sleep and wake
/// are inferred and say so); (b) value changes of USER-CONFIRMED state signals (observed); (c) positive UDS responses
/// to ECU reset (0x11), communication control (0x28) and DTC setting (0x85) (observed). Name-based suggestions are
/// never used without confirmation. Optional input: <see cref="PowerStateSettings"/> (defaults apply without it).
/// </summary>
[VehicleEventDetector(VehicleEventSlots.PowerState)]
public sealed class PowerStateDetector : IVehicleEventDetector
{
    public const string BusSleepKind = "power.bus-sleep";
    public const string WakeUpKind = "power.wake-up";
    public const string StateChangeKind = "power.state-change";
    public const string EcuResetKind = "power.ecu-reset";
    public const string CommunicationControlKind = "power.comm-control";
    public const string DtcSettingKind = "power.dtc-setting";

    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        var settings = context.Services.Get<PowerStateSettings>() ?? new PowerStateSettings();
        var events = new List<VehicleEvent>();
        AddSilenceEvents(events, context, settings, cancellationToken);
        foreach (var timeline in settings.StateSignals)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AddStateChanges(events, timeline, settings, cancellationToken);
        }
        if (settings.IncludeDiagnosticPowerEvents) AddDiagnosticEvents(events, context, cancellationToken);
        return events;
    }

    private static void AddSilenceEvents(List<VehicleEvent> events, VehicleEventContext context,
        PowerStateSettings settings, CancellationToken cancellationToken)
    {
        if (settings.BusSilenceNanoseconds <= 0) return;
        var frames = context.Frames;
        for (var i = 1; i < frames.Count; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            var silence = frames[i].TimestampNanoseconds - frames[i - 1].TimestampNanoseconds;
            if (silence < settings.BusSilenceNanoseconds) continue;
            var text = Duration(silence);
            events.Add(new VehicleEvent(frames[i - 1].TimestampNanoseconds, BusSleepKind,
                VehicleEventCategory.PowerState, VehicleEventSeverity.Info,
                $"Bus silent for {text} after this frame (sleep inferred from silence)", [i - 1, i], "",
                VehicleEventConfidence.Inferred));
            events.Add(new VehicleEvent(frames[i].TimestampNanoseconds, WakeUpKind, VehicleEventCategory.PowerState,
                VehicleEventSeverity.Info,
                $"Traffic resumes after {text} of silence (wake-up inferred; first frame id 0x{frames[i].Identifier:X})",
                [i, i - 1], "", VehicleEventConfidence.Inferred));
        }
    }

    private static void AddStateChanges(List<VehicleEvent> events, SignalTimeline timeline,
        PowerStateSettings settings, CancellationToken cancellationToken)
    {
        SignalSample? previous = null;
        var emitted = 0;
        var n = 0;
        foreach (var sample in timeline.Samples)
        {
            if ((++n & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (!double.IsFinite(sample.Value)) { previous = null; continue; }
            if (previous is { } prior && prior.Value != sample.Value)
            {
                if (emitted++ >= settings.MaxChangesPerSignal) return;
                var name = timeline.Signal.Name;
                var from = Describe(timeline, prior.Value);
                var to = Describe(timeline, sample.Value);
                var evidence = sample.FrameIndex == prior.FrameIndex
                    ? new[] { sample.FrameIndex } : new[] { sample.FrameIndex, prior.FrameIndex };
                events.Add(new VehicleEvent(sample.TimestampNanoseconds, StateChangeKind,
                    VehicleEventCategory.PowerState, VehicleEventSeverity.Info,
                    $"{name}: {from} -> {to}", evidence, name));
            }
            previous = sample;
        }
    }

    private static string Describe(SignalTimeline timeline, double physical)
    {
        var signal = timeline.Signal;
        var number = physical.ToString("0.###", CultureInfo.InvariantCulture);
        if (signal.ValueDescriptions is { Count: > 0 } map && signal.Factor != 0)
        {
            var raw = (long)Math.Round((physical - signal.Offset) / signal.Factor);
            if (map.TryGetValue(raw, out var label) && !string.IsNullOrWhiteSpace(label)) return $"{label} ({number})";
        }
        return number;
    }

    private static void AddDiagnosticEvents(List<VehicleEvent> events, VehicleEventContext context,
        CancellationToken cancellationToken)
    {
        foreach (var c in context.Conversations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (c.OutcomeKind != ConversationOutcomeKind.Ok || c.Transaction is not { } t || c.FrameIndices.Count == 0)
                continue;
            if (t.Request?.Payload is not { Length: >= 2 } request) continue;
            var sid = request[0];
            var sub = (byte)(request[1] & 0x7F);
            string kind, text;
            switch (sid)
            {
                case 0x11:
                    kind = EcuResetKind;
                    text = $"ECU reset acknowledged: {ResetName(sub)}";
                    break;
                case 0x28:
                    kind = CommunicationControlKind;
                    text = $"Communication control acknowledged: {CommunicationName(sub)}";
                    break;
                case 0x85:
                    kind = DtcSettingKind;
                    text = $"DTC setting control acknowledged: {DtcSettingName(sub)}";
                    break;
                default:
                    continue;
            }
            var ecu = c.Ecu ?? "";
            events.Add(new VehicleEvent(t.EndTimestampNanoseconds, kind, VehicleEventCategory.PowerState,
                VehicleEventSeverity.Info, ecu.Length > 0 ? $"{text} ({ecu})" : text,
                c.FrameIndices.Distinct().Take(8).ToArray(), ecu));
        }
    }

    private static string ResetName(byte sub) => sub switch
    {
        0x01 => "hard reset",
        0x02 => "key off/on reset",
        0x03 => "soft reset",
        0x04 => "enable rapid power shutdown",
        0x05 => "disable rapid power shutdown",
        _ => string.Create(CultureInfo.InvariantCulture, $"sub-function 0x{sub:X2}")
    };

    private static string CommunicationName(byte sub) => sub switch
    {
        0x00 => "enable Rx and Tx",
        0x01 => "enable Rx, disable Tx",
        0x02 => "disable Rx, enable Tx",
        0x03 => "disable Rx and Tx",
        _ => string.Create(CultureInfo.InvariantCulture, $"sub-function 0x{sub:X2}")
    };

    private static string DtcSettingName(byte sub) => sub switch
    {
        0x01 => "DTC setting on",
        0x02 => "DTC setting off",
        _ => string.Create(CultureInfo.InvariantCulture, $"sub-function 0x{sub:X2}")
    };

    private static string Duration(long nanoseconds) =>
        nanoseconds >= 60_000_000_000L
            ? string.Create(CultureInfo.InvariantCulture, $"{nanoseconds / 6e10:F1} min")
            : string.Create(CultureInfo.InvariantCulture, $"{nanoseconds / 1e9:F1} s");
}
