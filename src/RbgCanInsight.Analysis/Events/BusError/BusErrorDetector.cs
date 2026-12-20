using System.Globalization;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis.Events;

/// <summary>
/// V1: error bursts, high error rates, error-passive and bus-off inference with recovery time, and the CAN-FD ESI
/// error-passive indication. Error-passive and bus-off are inferences from error-frame counts and silence (a log does
/// not carry the real TEC/REC unless the importer provides them), so such events are marked Inferred and say so.
/// Optional input: <see cref="BusErrorSettings"/>; defaults apply without it.
/// </summary>
[VehicleEventDetector(VehicleEventSlots.BusError)]
public sealed class BusErrorDetector : IVehicleEventDetector
{
    public const string BurstKind = "bus.error-burst";
    public const string RateKind = "bus.error-rate";
    public const string ErrorPassiveKind = "bus.error-passive";
    public const string BusOffKind = "bus.bus-off";
    public const string RecoveryKind = "bus.bus-off-recovery";
    public const string EsiPassiveKind = "bus.esi-error-passive";
    public const string EsiActiveKind = "bus.esi-error-active";

    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var settings = context.Services.Get<BusErrorSettings>() ?? new BusErrorSettings();
        var frames = context.Frames;
        var events = new List<VehicleEvent>();
        if (!settings.IsValid || frames.Count == 0) return events;

        long SilenceOf(int channel) => settings.BusOffSilenceNanoseconds(channel) ?? settings.BusOffSilenceFallbackNanoseconds;
        long ContinuationOf(int channel) => Math.Min(settings.BurstMaxSpacingNanoseconds, SilenceOf(channel));

        foreach (var burst in BusErrorBurstFinder.Find(frames, ContinuationOf, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            AddBurstEvents(events, frames, burst, settings, SilenceOf(burst.Channel));
        }
        AddRateEvents(events, frames, settings, cancellationToken);
        AddEsiEvents(events, frames, cancellationToken);
        return events;
    }

    private static string Channel(int channel) => string.Create(CultureInfo.InvariantCulture, $"CAN {channel + 1}");

    private static string Ms(long nanoseconds) =>
        string.Create(CultureInfo.InvariantCulture, $"{nanoseconds / 1e6:F1} ms");

    private static void AddBurstEvents(List<VehicleEvent> events, IReadOnlyList<CanFrame> frames, BusErrorBurst burst,
        BusErrorSettings settings, long silenceThreshold)
    {
        var source = Channel(burst.Channel);
        var first = frames[burst.FirstIndex].TimestampNanoseconds;
        var last = frames[burst.LastIndex].TimestampNanoseconds;

        if (burst.Count >= settings.BurstMinErrors)
        {
            var evidence = burst.Count == 1 ? new[] { burst.FirstIndex } : new[] { burst.FirstIndex, burst.LastIndex };
            events.Add(new VehicleEvent(first, BurstKind, VehicleEventCategory.BusState,
                burst.Count >= settings.ErrorPassiveMinErrors ? VehicleEventSeverity.Error : VehicleEventSeverity.Warning,
                string.Create(CultureInfo.InvariantCulture,
                    $"Error burst on {source}: {burst.Count} error frames in {Ms(last - first)}"),
                evidence, source));
        }

        if (burst.Count >= settings.ErrorPassiveMinErrors)
        {
            var index = burst.FrameIndices[settings.ErrorPassiveMinErrors - 1];
            var evidence = index == burst.FirstIndex ? new[] { index } : new[] { index, burst.FirstIndex };
            events.Add(new VehicleEvent(frames[index].TimestampNanoseconds, ErrorPassiveKind,
                VehicleEventCategory.BusState, VehicleEventSeverity.Warning,
                string.Create(CultureInfo.InvariantCulture,
                    $"Possible error-passive on {source} (inferred): {settings.ErrorPassiveMinErrors} consecutive error frames; assumes each was a transmit error (+8), which would put the transmit error counter at 128"),
                evidence, source, VehicleEventConfidence.Inferred));
        }

        if (burst.NextFrameIndex < 0 || burst.Count < settings.BusOffMinErrors) return;
        var next = frames[burst.NextFrameIndex].TimestampNanoseconds;
        var silence = next - last;
        if (silence < silenceThreshold) return;

        var basis = settings.BusOffSilenceNanoseconds(burst.Channel) is { } known
            ? string.Create(CultureInfo.InvariantCulture,
                $"silence at least 128 x 11 bit times ({Ms(known)} at {settings.BitRateOf(burst.Channel)} bit/s)")
            : $"bit rate unknown, assuming a bus-off silence of {Ms(settings.BusOffSilenceFallbackNanoseconds)}";
        events.Add(new VehicleEvent(last, BusOffKind, VehicleEventCategory.BusState, VehicleEventSeverity.Error,
            string.Create(CultureInfo.InvariantCulture,
                $"Possible bus-off on {source} (inferred): {burst.Count} error frames then {Ms(silence)} of silence; {basis}"),
            [burst.LastIndex, burst.FirstIndex], source, VehicleEventConfidence.Inferred));
        events.Add(new VehicleEvent(next, RecoveryKind, VehicleEventCategory.BusState, VehicleEventSeverity.Info,
            string.Create(CultureInfo.InvariantCulture,
                $"Traffic resumed on {source} after {Ms(silence)} (possible bus-off recovery, inferred from silence)"),
            [burst.NextFrameIndex, burst.LastIndex], source, VehicleEventConfidence.Inferred));
    }

    private static void AddRateEvents(List<VehicleEvent> events, IReadOnlyList<CanFrame> frames,
        BusErrorSettings settings, CancellationToken cancellationToken)
    {
        var perChannel = new SortedDictionary<int, List<int>>();
        for (var i = 0; i < frames.Count; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (!frames[i].IsError || frames[i].IsDriverReport) continue;
            if (!perChannel.TryGetValue(frames[i].Channel, out var list)) perChannel[frames[i].Channel] = list = [];
            list.Add(i);
        }
        foreach (var (channel, errors) in perChannel)
        {
            var start = 0;
            var active = false;
            for (var k = 0; k < errors.Count; k++)
            {
                if ((k & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                var now = frames[errors[k]].TimestampNanoseconds;
                if (k > 0 && now - frames[errors[k - 1]].TimestampNanoseconds >= settings.ErrorRateWindowNanoseconds)
                    active = false;
                while (now - frames[errors[start]].TimestampNanoseconds >= settings.ErrorRateWindowNanoseconds) start++;
                var count = k - start + 1;
                if (count < settings.ErrorRateThreshold || active) continue;
                active = true;
                var source = Channel(channel);
                events.Add(new VehicleEvent(frames[errors[start]].TimestampNanoseconds, RateKind,
                    VehicleEventCategory.BusState, VehicleEventSeverity.Warning,
                    string.Create(CultureInfo.InvariantCulture,
                        $"High error rate on {source}: {count} error frames within {Ms(now - frames[errors[start]].TimestampNanoseconds)}"),
                    [errors[start], errors[k]], source));
            }
        }
    }

    private static void AddEsiEvents(List<VehicleEvent> events, IReadOnlyList<CanFrame> frames,
        CancellationToken cancellationToken)
    {
        var state = new Dictionary<(int Channel, uint Id, bool Ext), bool>();
        for (var i = 0; i < frames.Count; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            var f = frames[i];
            if (f.IsError || f.IsCanFdErrorPassive is not { } passive) continue;
            var key = (f.Channel, f.Identifier, f.IsExtended);
            var known = state.TryGetValue(key, out var previous);
            state[key] = passive;
            if (known && previous == passive) continue;
            if (!known && !passive) continue;
            var source = string.Create(CultureInfo.InvariantCulture, $"{Channel(f.Channel)} ID 0x{f.Identifier:X}");
            events.Add(passive
                ? new VehicleEvent(f.TimestampNanoseconds, EsiPassiveKind, VehicleEventCategory.BusState,
                    VehicleEventSeverity.Warning, $"Sender reports error-passive (CAN-FD ESI set) on {source}", [i], source)
                : new VehicleEvent(f.TimestampNanoseconds, EsiActiveKind, VehicleEventCategory.BusState,
                    VehicleEventSeverity.Info, $"Sender back to error-active (CAN-FD ESI cleared) on {source}", [i], source));
        }
    }
}
