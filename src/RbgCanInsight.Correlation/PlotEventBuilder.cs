using System.Globalization;
using RbgCanInsight.Analysis;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Correlation;

/// <summary>Turns frames, diagnostic conversations and markers into the time-sorted events shown above the
/// plot. Works only from decoded data (negative response codes, outcome kinds, DTC counts); it never
/// parses the human readable outcome text.</summary>
public static class PlotEventBuilder
{
    /// <summary>A silence longer than this between two consecutive frames becomes a Gap event.</summary>
    public const long DefaultGapThresholdNanoseconds = 1_000_000_000L;

    /// <summary>The effective gap threshold is also at least this many times the trace's median inter-frame
    /// time, so a slow-cadence trace does not report a gap between every pair of frames.</summary>
    public const int GapMedianMultiplier = 3;

    private const int MaxCadenceSamples = 100_000;

    /// <summary>max(<paramref name="minimumNanoseconds"/>, 3 x median positive inter-frame time).</summary>
    public static long EffectiveGapThreshold(IReadOnlyList<CanFrame> frames, long minimumNanoseconds)
    {
        if (frames.Count < 3) return minimumNanoseconds;
        var step = Math.Max(1, (frames.Count - 1) / MaxCadenceSamples);
        var deltas = new List<long>(Math.Min(frames.Count, MaxCadenceSamples + 1));
        for (var i = step; i < frames.Count; i += step)
        {
            var d = frames[i].TimestampNanoseconds - frames[i - step].TimestampNanoseconds;
            if (d > 0) deltas.Add(d / step);
        }
        if (deltas.Count == 0) return minimumNanoseconds;
        deltas.Sort();
        var median = deltas[deltas.Count / 2];
        return Math.Max(minimumNanoseconds, median > long.MaxValue / GapMedianMultiplier ? long.MaxValue : median * GapMedianMultiplier);
    }

    public static IReadOnlyList<PlotEvent> Build(
        IReadOnlyList<CanFrame> frames,
        IReadOnlyList<DiagnosticConversation> conversations,
        IReadOnlyList<PlotMarkerInfo>? markers = null,
        long gapThresholdNanoseconds = DefaultGapThresholdNanoseconds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(conversations);
        var events = new List<PlotEvent>();
        var gapThreshold = gapThresholdNanoseconds > 0
            ? EffectiveGapThreshold(frames, gapThresholdNanoseconds) : 0;

        for (var i = 0; i < frames.Count; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            var frame = frames[i];
            if (frame.IsError)
                events.Add(new PlotEvent(frame.TimestampNanoseconds, PlotEventKind.ErrorFrame,
                    string.Create(CultureInfo.InvariantCulture, $"Error frame on CAN {frame.Channel + 1}"), i));
            if (gapThreshold > 0 && i > 0)
            {
                var silence = frame.TimestampNanoseconds - frames[i - 1].TimestampNanoseconds;
                if (silence > gapThreshold)
                    events.Add(new PlotEvent(frames[i - 1].TimestampNanoseconds, PlotEventKind.Gap,
                        "No frames for " + FormatDuration(silence), i));
            }
        }

        foreach (var conversation in conversations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AddConversation(events, frames, conversation);
        }

        if (markers is not null)
        {
            foreach (var marker in markers)
                events.Add(new PlotEvent(marker.TimestampNanoseconds, PlotEventKind.Marker,
                    string.IsNullOrWhiteSpace(marker.Label) ? "Bookmark" : marker.Label, marker.FrameIndex));
        }

        return events
            .OrderBy(e => e.TimestampNanoseconds)
            .ThenBy(e => e.Kind)
            .ThenBy(e => e.FrameIndex)
            .ToArray();
    }

    private static void AddConversation(List<PlotEvent> events, IReadOnlyList<CanFrame> frames,
        DiagnosticConversation c)
    {
        if (c.Protocol == RecognitionProtocol.J1939Dm)
        {
            // Broadcast messages have no request/response pair; only a real fault list is an event.
            if (c.DtcCount > 0 && c.OutcomeKind == ConversationOutcomeKind.Ok)
                events.Add(new PlotEvent(c.TimestampNanoseconds, PlotEventKind.Dtc,
                    string.Create(CultureInfo.InvariantCulture, $"{c.Service}: {c.DtcCount} DTC(s) from {c.Ecu}"),
                    First(c)));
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
            events.Add(new PlotEvent(requestTime, PlotEventKind.UdsRequest, $"Request: {service}", requestFrame));
        }

        if (c.OutcomeKind is ConversationOutcomeKind.NoResponse or ConversationOutcomeKind.SuppressedResponse
            or ConversationOutcomeKind.Malformed)
            return;

        var (responseFrame, responseTime) = ResponseOf(frames, c);
        if (c.OutcomeKind == ConversationOutcomeKind.Negative ||
            (c.OutcomeKind == ConversationOutcomeKind.Orphan && c.NegativeResponseCode is not null))
        {
            events.Add(new PlotEvent(responseTime, PlotEventKind.Nrc, NrcLabel(c, service), responseFrame));
        }
        else if (c.DtcCount > 0)
        {
            events.Add(new PlotEvent(responseTime, PlotEventKind.Dtc,
                string.Create(CultureInfo.InvariantCulture, $"{service}: {c.DtcCount} DTC(s)"), responseFrame));
        }
        else
        {
            var prefix = c.OutcomeKind == ConversationOutcomeKind.Orphan ? "Response (no request seen)" : "Response";
            events.Add(new PlotEvent(responseTime, PlotEventKind.UdsResponse, $"{prefix}: {service}", responseFrame));
        }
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

    internal static string FormatDuration(long nanoseconds)
    {
        var seconds = nanoseconds / 1e9;
        return seconds >= 60
            ? string.Create(CultureInfo.InvariantCulture, $"{seconds / 60:F1} min")
            : string.Create(CultureInfo.InvariantCulture, $"{seconds:F1} s");
    }
}
