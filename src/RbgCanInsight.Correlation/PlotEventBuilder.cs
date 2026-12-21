using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Events;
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
    public const int GapMedianMultiplier = GapThreshold.MedianMultiplier;

    /// <summary>max(<paramref name="minimumNanoseconds"/>, 3 x median positive inter-frame time).</summary>
    public static long EffectiveGapThreshold(IReadOnlyList<CanFrame> frames, long minimumNanoseconds) =>
        GapThreshold.Effective(frames, minimumNanoseconds);

    /// <summary>The event strip events of the built-in detectors only (UDS/OBD/J1939 conversations, error frames,
    /// traffic gaps and bookmarks). Frozen on purpose: detectors added by later batches do not change this result;
    /// use <see cref="BuildAll"/> for those.</summary>
    public static IReadOnlyList<PlotEvent> Build(
        IReadOnlyList<CanFrame> frames,
        IReadOnlyList<DiagnosticConversation> conversations,
        IReadOnlyList<PlotMarkerInfo>? markers = null,
        long gapThresholdNanoseconds = DefaultGapThresholdNanoseconds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(conversations);
        var context = CreateContext(frames, conversations, markers, gapThresholdNanoseconds, null);
        return ToPlotEvents(VehicleEventPipeline.Core.Run(context, cancellationToken));
    }

    /// <summary>The strip events of every implemented detector (core plus vehicle-state and diagnostic detectors).
    /// <paramref name="services"/> carries optional detector inputs (databases, catalogs, settings).</summary>
    public static IReadOnlyList<PlotEvent> BuildAll(
        IReadOnlyList<CanFrame> frames,
        IReadOnlyList<DiagnosticConversation> conversations,
        IReadOnlyList<PlotMarkerInfo>? markers = null,
        long gapThresholdNanoseconds = DefaultGapThresholdNanoseconds,
        VehicleEventServices? services = null,
        VehicleEventPipeline? pipeline = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(conversations);
        var context = CreateContext(frames, conversations, markers, gapThresholdNanoseconds, services);
        return ToPlotEvents((pipeline ?? VehicleEventPipeline.Default).Run(context, cancellationToken));
    }

    /// <summary>Maps pipeline events to strip marks: kind from the category, label from the description, frame to
    /// open from the first evidence frame. The input order (already sorted by the pipeline) is kept.</summary>
    public static IReadOnlyList<PlotEvent> ToPlotEvents(IReadOnlyList<VehicleEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        return events
            .Select(e => new PlotEvent(e.TimestampNanoseconds, KindOf(e.Category), e.Description, e.PrimaryFrameIndex))
            .ToArray();
    }

    /// <summary>The strip kind of an event category.</summary>
    public static PlotEventKind KindOf(VehicleEventCategory category) => category switch
    {
        VehicleEventCategory.UdsRequest => PlotEventKind.UdsRequest,
        VehicleEventCategory.UdsResponse => PlotEventKind.UdsResponse,
        VehicleEventCategory.Nrc => PlotEventKind.Nrc,
        VehicleEventCategory.Dtc => PlotEventKind.Dtc,
        VehicleEventCategory.ErrorFrame => PlotEventKind.ErrorFrame,
        VehicleEventCategory.Gap => PlotEventKind.Gap,
        VehicleEventCategory.Marker => PlotEventKind.Marker,
        VehicleEventCategory.BusState => PlotEventKind.BusState,
        VehicleEventCategory.NetworkManagement => PlotEventKind.NetworkManagement,
        VehicleEventCategory.PowerState => PlotEventKind.PowerState,
        VehicleEventCategory.SignalRule => PlotEventKind.SignalRule,
        VehicleEventCategory.DiagnosticState => PlotEventKind.DiagnosticState,
        VehicleEventCategory.Transfer => PlotEventKind.Transfer,
        VehicleEventCategory.Conformance => PlotEventKind.Conformance,
        VehicleEventCategory.Timing => PlotEventKind.Timing,
        VehicleEventCategory.Gateway => PlotEventKind.Gateway,
        VehicleEventCategory.E2E => PlotEventKind.E2E,
        VehicleEventCategory.Plausibility => PlotEventKind.Plausibility,
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, "Category has no strip kind.")
    };

    private static VehicleEventContext CreateContext(
        IReadOnlyList<CanFrame> frames,
        IReadOnlyList<DiagnosticConversation> conversations,
        IReadOnlyList<PlotMarkerInfo>? markers,
        long gapThresholdNanoseconds,
        VehicleEventServices? services) =>
        new(frames, conversations,
            markers?.Select(m => new VehicleEventMarker(m.TimestampNanoseconds, m.Label, m.FrameIndex)).ToArray(),
            gapThresholdNanoseconds, services);

    internal static string FormatDuration(long nanoseconds) => CoreFrameEventDetector.FormatDuration(nanoseconds);
}
