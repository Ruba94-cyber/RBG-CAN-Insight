using System.Globalization;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis.Events;

/// <summary>Error frames and traffic gaps (the original strip events), frame by frame.</summary>
[VehicleEventDetector(VehicleEventSlots.CoreFrames)]
public sealed class CoreFrameEventDetector : IVehicleEventDetector
{
    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var frames = context.Frames;
        var gapThreshold = context.GapThresholdNanoseconds > 0
            ? GapThreshold.Effective(frames, context.GapThresholdNanoseconds) : 0;
        var result = new List<VehicleEvent>();
        for (var i = 0; i < frames.Count; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            var frame = frames[i];
            if (frame.IsError)
                result.Add(new VehicleEvent(frame.TimestampNanoseconds, VehicleEventKinds.ErrorFrame,
                    VehicleEventCategory.ErrorFrame, VehicleEventSeverity.Error,
                    string.Create(CultureInfo.InvariantCulture, $"Error frame on CAN {frame.Channel + 1}"),
                    [i], string.Create(CultureInfo.InvariantCulture, $"CAN {frame.Channel + 1}")));
            if (gapThreshold > 0 && i > 0)
            {
                var silence = frame.TimestampNanoseconds - frames[i - 1].TimestampNanoseconds;
                // Placed at the last frame before the silence, but opens the first frame after it
                // (first evidence index), followed by the frame before the gap.
                if (silence > gapThreshold)
                    result.Add(new VehicleEvent(frames[i - 1].TimestampNanoseconds, VehicleEventKinds.TrafficGap,
                        VehicleEventCategory.Gap, VehicleEventSeverity.Warning,
                        "No frames for " + FormatDuration(silence), [i, i - 1]));
            }
        }
        return result;
    }

    public static string FormatDuration(long nanoseconds)
    {
        var seconds = nanoseconds / 1e9;
        return seconds >= 60
            ? string.Create(CultureInfo.InvariantCulture, $"{seconds / 60:F1} min")
            : string.Create(CultureInfo.InvariantCulture, $"{seconds:F1} s");
    }
}

/// <summary>Diagnostic requests, responses, negative responses and DTC reports from the conversations.</summary>
[VehicleEventDetector(VehicleEventSlots.CoreConversations)]
public sealed class CoreConversationEventDetector : IVehicleEventDetector
{
    private const int MaxEvidenceFrames = 32;

    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var events = new List<VehicleEvent>();
        foreach (var conversation in context.Conversations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AddConversation(events, context.Frames, conversation);
        }
        return events;
    }

    private static void AddConversation(List<VehicleEvent> events, IReadOnlyList<CanFrame> frames,
        DiagnosticConversation c)
    {
        if (c.Protocol == RecognitionProtocol.J1939Dm)
        {
            // Broadcast messages have no request/response pair; only a real fault list is an event.
            if (c.DtcCount > 0 && c.OutcomeKind == ConversationOutcomeKind.Ok)
                events.Add(Make(c.TimestampNanoseconds, VehicleEventKinds.DtcReported, VehicleEventCategory.Dtc,
                    VehicleEventSeverity.Warning,
                    string.Create(CultureInfo.InvariantCulture, $"{c.Service}: {c.DtcCount} DTC(s) from {c.Ecu}"),
                    First(c), c));
            return;
        }

        var transaction = c.Transaction;
        var service = string.IsNullOrWhiteSpace(c.Service) ? "Diagnostic service" : c.Service;

        // Request side: absent for an orphan response (no request was seen).
        if (c.OutcomeKind != ConversationOutcomeKind.Orphan)
        {
            var requestFrame = transaction?.Request?.FrameIndices is { Count: > 0 } rf ? rf[0] : First(c);
            var requestTime = transaction?.Request?.StartTimestampNanoseconds
                ?? TimeOf(frames, requestFrame, c.TimestampNanoseconds);
            events.Add(Make(requestTime, VehicleEventKinds.UdsRequest, VehicleEventCategory.UdsRequest,
                VehicleEventSeverity.Info, $"Request: {service}", requestFrame, c));
        }

        if (c.OutcomeKind is ConversationOutcomeKind.NoResponse or ConversationOutcomeKind.SuppressedResponse
            or ConversationOutcomeKind.Malformed)
            return;

        var (responseFrame, responseTime) = ResponseOf(frames, c);
        if (c.OutcomeKind == ConversationOutcomeKind.Negative ||
            (c.OutcomeKind == ConversationOutcomeKind.Orphan && c.NegativeResponseCode is not null))
        {
            events.Add(Make(responseTime, VehicleEventKinds.UdsNegativeResponse, VehicleEventCategory.Nrc,
                VehicleEventSeverity.Warning, NrcLabel(c, service), responseFrame, c));
        }
        else if (c.DtcCount > 0)
        {
            events.Add(Make(responseTime, VehicleEventKinds.DtcReported, VehicleEventCategory.Dtc,
                VehicleEventSeverity.Warning,
                string.Create(CultureInfo.InvariantCulture, $"{service}: {c.DtcCount} DTC(s)"), responseFrame, c));
        }
        else
        {
            var prefix = c.OutcomeKind == ConversationOutcomeKind.Orphan ? "Response (no request seen)" : "Response";
            events.Add(Make(responseTime, VehicleEventKinds.UdsResponse, VehicleEventCategory.UdsResponse,
                VehicleEventSeverity.Info, $"{prefix}: {service}", responseFrame, c));
        }
    }

    private static VehicleEvent Make(long time, string kind, VehicleEventCategory category,
        VehicleEventSeverity severity, string description, int primaryFrame, DiagnosticConversation c)
    {
        var evidence = new List<int>();
        if (primaryFrame >= 0) evidence.Add(primaryFrame);
        foreach (var index in c.FrameIndices)
        {
            if (evidence.Count >= MaxEvidenceFrames) break;
            if (index != primaryFrame) evidence.Add(index);
        }
        return new VehicleEvent(time, kind, category, severity, description, evidence, c.Ecu ?? "");
    }

    private static string NrcLabel(DiagnosticConversation c, string service)
    {
        var orphan = c.OutcomeKind == ConversationOutcomeKind.Orphan ? " (no request seen)" : "";
        if (c.NegativeResponseCode is not { } code)
            return $"Negative response: {service}{orphan}";
        var name = string.IsNullOrWhiteSpace(c.NegativeResponseName) ? "" : " " + c.NegativeResponseName;
        return string.Create(CultureInfo.InvariantCulture, $"NRC 0x{code:X2}{name}: {service}{orphan}");
    }

    /// <summary>The frame and time of the final (non-pending) response of a conversation.</summary>
    private static (int Frame, long Time) ResponseOf(IReadOnlyList<CanFrame> frames, DiagnosticConversation c)
    {
        if (c.Transaction is { } t && t.Responses.Count > 0)
        {
            var final = t.Responses.LastOrDefault(r => !IsPending(r)) ?? t.Responses[^1];
            var frame = final.FrameIndices.Count > 0 ? final.FrameIndices[^1] : Last(c);
            return (frame, final.EndTimestampNanoseconds);
        }
        var index = c.FrameIndices.Count > 1 || c.OutcomeKind == ConversationOutcomeKind.Orphan ? Last(c) : First(c);
        return (index, TimeOf(frames, index, c.TimestampNanoseconds));
    }

    /// <summary>An interim "response pending" reply (negative response 0x78) is not the real answer.</summary>
    private static bool IsPending(IsoTpMessage message) =>
        message.Payload is { Length: >= 3 } p && p[0] == 0x7F && p[2] == 0x78;

    private static int First(DiagnosticConversation c) => c.FrameIndices.Count > 0 ? c.FrameIndices[0] : -1;
    private static int Last(DiagnosticConversation c) => c.FrameIndices.Count > 0 ? c.FrameIndices[^1] : -1;

    private static long TimeOf(IReadOnlyList<CanFrame> frames, int index, long fallback) =>
        index >= 0 && index < frames.Count ? frames[index].TimestampNanoseconds : fallback;
}

/// <summary>User bookmarks.</summary>
[VehicleEventDetector(VehicleEventSlots.CoreMarkers)]
public sealed class CoreMarkerEventDetector : IVehicleEventDetector
{
    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Markers.Select(marker => new VehicleEvent(
            marker.TimestampNanoseconds, VehicleEventKinds.Bookmark, VehicleEventCategory.Marker,
            VehicleEventSeverity.Info,
            string.IsNullOrWhiteSpace(marker.Label) ? "Bookmark" : marker.Label,
            marker.FrameIndex >= 0 ? [marker.FrameIndex] : [])).ToArray();
    }
}
