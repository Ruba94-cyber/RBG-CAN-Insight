using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis.Events;

/// <summary>Immutable type-keyed bag for optional inputs a detector may use (DBC databases, signal timelines,
/// diagnostic catalogs, settings, ...). A detector asks for what it needs with <see cref="Get{T}"/> and must
/// quietly produce no events when an optional input is missing. Adding a new input type never changes any
/// shared file: the caller just calls <see cref="With{T}"/>.</summary>
public sealed class VehicleEventServices
{
    public static VehicleEventServices Empty { get; } = new(new Dictionary<Type, object>());

    private readonly Dictionary<Type, object> _items;

    private VehicleEventServices(Dictionary<Type, object> items) => _items = items;

    public VehicleEventServices With<T>(T value) where T : class
    {
        ArgumentNullException.ThrowIfNull(value);
        var copy = new Dictionary<Type, object>(_items) { [typeof(T)] = value };
        return new VehicleEventServices(copy);
    }

    public T? Get<T>() where T : class => _items.TryGetValue(typeof(T), out var value) ? (T)value : null;

    public bool Has<T>() where T : class => _items.ContainsKey(typeof(T));

    public int Count => _items.Count;
}

/// <summary>Everything a detector may read. Never mutated by detectors.</summary>
public sealed class VehicleEventContext
{
    /// <summary>A silence longer than this between two frames is a traffic gap (see <see cref="GapThreshold"/>).</summary>
    public const long DefaultGapThresholdNanoseconds = 1_000_000_000L;

    public VehicleEventContext(
        IReadOnlyList<CanFrame> frames,
        IReadOnlyList<DiagnosticConversation> conversations,
        IReadOnlyList<VehicleEventMarker>? markers = null,
        long gapThresholdNanoseconds = DefaultGapThresholdNanoseconds,
        VehicleEventServices? services = null)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(conversations);
        Frames = frames;
        Conversations = conversations;
        Markers = markers ?? [];
        GapThresholdNanoseconds = gapThresholdNanoseconds;
        Services = services ?? VehicleEventServices.Empty;
    }

    public IReadOnlyList<CanFrame> Frames { get; }
    public IReadOnlyList<DiagnosticConversation> Conversations { get; }
    public IReadOnlyList<VehicleEventMarker> Markers { get; }
    /// <summary>Minimum gap threshold; 0 or less disables gap events.</summary>
    public long GapThresholdNanoseconds { get; }
    public VehicleEventServices Services { get; }
}

/// <summary>Evidence-index helper shared by the detectors: keeps only indices that address a real frame
/// (<c>0 &lt;= i &lt; frameCount</c>), drops duplicates in first-seen order and optionally caps the count.</summary>
public static class VehicleEventEvidence
{
    public static int[] ValidFrameIndices(IEnumerable<int> indices, int frameCount, int max = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(indices);
        return indices.Where(i => i >= 0 && i < frameCount).Distinct().Take(max).ToArray();
    }
}
