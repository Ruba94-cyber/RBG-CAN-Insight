using System.Reflection;

namespace RbgCanInsight.Analysis.Events;

/// <summary>A slot together with the detector that implements it, or null while the slot is still a stub.</summary>
public sealed record VehicleEventStage(VehicleEventSlot Slot, IVehicleEventDetector? Detector)
{
    public bool IsImplemented => Detector is not null;
}

/// <summary>Finds the detector classes that claim a slot with <see cref="VehicleEventDetectorAttribute"/> and
/// pairs them with the slots of <see cref="VehicleEventSlots"/>. Discovery is by reflection over assemblies, so a
/// later batch only adds a file. Problems (unknown slot, two claims, wrong shape) throw, which the registry
/// unit tests turn into a failing build.</summary>
public sealed class VehicleEventDetectorRegistry
{
    private static readonly Lazy<VehicleEventDetectorRegistry> DefaultRegistry =
        new(() => FromAssemblies(typeof(VehicleEventSlots).Assembly));

    private VehicleEventDetectorRegistry(IReadOnlyList<VehicleEventStage> stages) => Stages = stages;

    public static VehicleEventDetectorRegistry Default => DefaultRegistry.Value;

    /// <summary>Every slot in run order, implemented or not.</summary>
    public IReadOnlyList<VehicleEventStage> Stages { get; }

    public IEnumerable<VehicleEventStage> ImplementedStages => Stages.Where(s => s.IsImplemented);

    /// <summary>Categories of the implemented slots (what the strip needs to offer).</summary>
    public IReadOnlySet<VehicleEventCategory> ImplementedCategories =>
        ImplementedStages.SelectMany(s => s.Slot.Categories).ToHashSet();

    public static VehicleEventDetectorRegistry FromAssemblies(params Assembly[] assemblies) =>
        FromTypes(assemblies.SelectMany(SafeTypes));

    /// <summary>Builds a registry from explicit types (used by tests to inject fakes).</summary>
    public static VehicleEventDetectorRegistry FromTypes(IEnumerable<Type> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        var claims = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach (var type in types)
        {
            var attribute = type.GetCustomAttribute<VehicleEventDetectorAttribute>(inherit: false);
            if (attribute is null) continue;
            if (!type.IsClass || type.IsAbstract || !type.IsPublic && !type.IsNestedPublic)
                throw new InvalidOperationException($"{type.FullName}: a detector must be a public, non-abstract class.");
            if (!typeof(IVehicleEventDetector).IsAssignableFrom(type))
                throw new InvalidOperationException($"{type.FullName} claims slot '{attribute.SlotId}' but does not implement {nameof(IVehicleEventDetector)}.");
            if (type.GetConstructor(Type.EmptyTypes) is null)
                throw new InvalidOperationException($"{type.FullName} needs a public parameterless constructor.");
            if (VehicleEventSlots.Find(attribute.SlotId) is null)
                throw new InvalidOperationException($"{type.FullName} claims unknown slot '{attribute.SlotId}'.");
            if (!claims.TryAdd(attribute.SlotId, type))
                throw new InvalidOperationException($"Slot '{attribute.SlotId}' is claimed by both {claims[attribute.SlotId].FullName} and {type.FullName}.");
        }

        var stages = VehicleEventSlots.All
            .OrderBy(s => s.Order).ThenBy(s => s.Id, StringComparer.Ordinal)
            .Select(slot => new VehicleEventStage(slot,
                claims.TryGetValue(slot.Id, out var type) ? (IVehicleEventDetector)Activator.CreateInstance(type)! : null))
            .ToArray();
        return new VehicleEventDetectorRegistry(stages);
    }

    private static IEnumerable<Type> SafeTypes(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException ex) { return ex.Types.Where(t => t is not null)!; }
    }
}
