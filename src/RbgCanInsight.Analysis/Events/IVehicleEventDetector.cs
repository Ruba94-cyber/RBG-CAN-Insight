namespace RbgCanInsight.Analysis.Events;

/// <summary>
/// One detector of vehicle events. Implementations must be stateless and thread-safe (one instance is shared by
/// every pipeline run), deterministic, pure (no I/O, no clock), cancellable, and must quietly return nothing when an
/// optional input is missing. See the extension contract at the top of <see cref="VehicleEventPipeline"/>.
/// </summary>
public interface IVehicleEventDetector
{
    IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken);
}

/// <summary>Claims a slot of <see cref="VehicleEventSlots"/> for a detector class. The class must be public,
/// non-abstract, implement <see cref="IVehicleEventDetector"/> and have a public parameterless constructor.
/// A slot can be claimed by exactly one class.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class VehicleEventDetectorAttribute : Attribute
{
    public VehicleEventDetectorAttribute(string slotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slotId);
        SlotId = slotId;
    }

    public string SlotId { get; }
}
