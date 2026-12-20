using RbgCanInsight.Analysis.Events;
using Xunit;

namespace RbgCanInsight.Tests.Events;

public sealed class VehicleEventRegistryTests
{
    public sealed class NoEvents : IVehicleEventDetector
    {
        public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken) => [];
    }

    [VehicleEventDetector(VehicleEventSlots.BusError)]
    public sealed class ClaimsBusError : IVehicleEventDetector
    {
        public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken) => [];
    }

    [VehicleEventDetector(VehicleEventSlots.BusError)]
    public sealed class ClaimsBusErrorToo : IVehicleEventDetector
    {
        public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken) => [];
    }

    [VehicleEventDetector("nope.unknown")]
    public sealed class ClaimsUnknown : IVehicleEventDetector
    {
        public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken) => [];
    }

    [VehicleEventDetector(VehicleEventSlots.PowerState)]
    public sealed class NotADetector { }

    [VehicleEventDetector(VehicleEventSlots.PowerState)]
    public abstract class AbstractDetector : IVehicleEventDetector
    {
        public abstract IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken);
    }

    [VehicleEventDetector(VehicleEventSlots.PowerState)]
    public sealed class NeedsArguments : IVehicleEventDetector
    {
        public NeedsArguments(int unused) { }
        public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken) => [];
    }

    [VehicleEventDetector(VehicleEventSlots.NetworkManagement)]
    private sealed class PrivateDetector : IVehicleEventDetector
    {
        public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken) => [];
    }

    [VehicleEventDetector(VehicleEventSlots.SignalRule)]
    public sealed class ClaimsSignalRule : IVehicleEventDetector
    {
        public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken) => [];
    }

    // ------------------------------------------------------------------ slots

    [Fact]
    public void Slots_HaveUniqueIdsAndOrders()
    {
        Assert.Equal(VehicleEventSlots.All.Count, VehicleEventSlots.All.Select(s => s.Id).Distinct().Count());
        Assert.Equal(VehicleEventSlots.All.Count, VehicleEventSlots.All.Select(s => s.Order).Distinct().Count());
    }

    [Fact]
    public void Slots_AreListedInRunOrder() =>
        Assert.Equal(VehicleEventSlots.All.Select(s => s.Order).Order(), VehicleEventSlots.All.Select(s => s.Order));

    [Fact]
    public void EveryConstant_IsAListedSlot()
    {
        var constants = typeof(VehicleEventSlots).GetFields()
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!).ToArray();
        Assert.Equal(constants.Order(StringComparer.Ordinal), VehicleEventSlots.All.Select(s => s.Id).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("V1")]
    [InlineData("V2")]
    [InlineData("V3")]
    [InlineData("V4")]
    [InlineData("V5")]
    [InlineData("V6")]
    [InlineData("U2")]
    [InlineData("U3")]
    [InlineData("U4")]
    [InlineData("U8")]
    [InlineData("U5")]
    [InlineData("C4")]
    public void RoadmapItems_HaveASlot(string item) =>
        Assert.Contains(VehicleEventSlots.All, s => s.Id.StartsWith(item + ".", StringComparison.Ordinal));

    [Fact]
    public void EverySlot_DeclaresCategoriesTitleAndBatch() =>
        Assert.All(VehicleEventSlots.All, s =>
        {
            Assert.NotEmpty(s.Categories);
            Assert.False(string.IsNullOrWhiteSpace(s.Title));
            Assert.False(string.IsNullOrWhiteSpace(s.Batch));
        });

    [Fact]
    public void Find_IsExactAndCaseSensitive()
    {
        Assert.NotNull(VehicleEventSlots.Find(VehicleEventSlots.BusError));
        Assert.Null(VehicleEventSlots.Find("v1.bus-error"));
        Assert.Null(VehicleEventSlots.Find("missing"));
    }

    [Fact]
    public void CoreSlots_AreExactlyTheOriginalStripEvents()
    {
        var core = VehicleEventSlots.All.Where(s => s.IsCore).SelectMany(s => s.Categories).Distinct().Order().ToArray();
        Assert.Equal(Enum.GetValues<VehicleEventCategory>().Take(7), core);
    }

    // ------------------------------------------------------------------ registry

    [Fact]
    public void Default_ImplementsTheCoreSlots()
    {
        var implemented = VehicleEventDetectorRegistry.Default.ImplementedStages.Select(s => s.Slot.Id).ToHashSet();
        Assert.Contains(VehicleEventSlots.CoreFrames, implemented);
        Assert.Contains(VehicleEventSlots.CoreConversations, implemented);
        Assert.Contains(VehicleEventSlots.CoreMarkers, implemented);
    }

    [Fact]
    public void Default_ListsEverySlotInOrder()
    {
        var stages = VehicleEventDetectorRegistry.Default.Stages;
        Assert.Equal(VehicleEventSlots.All.Count, stages.Count);
        Assert.Equal(stages.Select(s => s.Slot.Order).Order(), stages.Select(s => s.Slot.Order));
    }

    [Fact]
    public void Default_BuildsWithoutProblems_ForEveryDetectorInTheAssembly()
    {
        // Guards later batches: an unknown slot, a double claim or a bad shape throws here.
        var registry = VehicleEventDetectorRegistry.FromAssemblies(typeof(VehicleEventSlots).Assembly);
        Assert.Equal(VehicleEventDetectorRegistry.Default.ImplementedStages.Count(), registry.ImplementedStages.Count());
    }

    [Fact]
    public void ImplementedSlots_EmitOnlyCategoriesTheyDeclare_OnAnEmptyTrace()
    {
        var context = new VehicleEventContext([], []);
        foreach (var stage in VehicleEventDetectorRegistry.Default.ImplementedStages)
        {
            var events = stage.Detector!.Detect(context, CancellationToken.None).ToList();
            Assert.Empty(events); // "no relevant traffic -> no events"
        }
    }

    [Fact]
    public void FromTypes_ClaimsASlotAndMarksItImplemented()
    {
        var registry = VehicleEventDetectorRegistry.FromTypes([typeof(ClaimsBusError), typeof(NoEvents)]);
        var stage = registry.Stages.Single(s => s.Slot.Id == VehicleEventSlots.BusError);
        Assert.True(stage.IsImplemented);
        Assert.IsType<ClaimsBusError>(stage.Detector);
        Assert.Equal(1, registry.ImplementedStages.Count());
    }

    [Fact]
    public void FromTypes_IgnoresTypesWithoutTheAttribute() =>
        Assert.Empty(VehicleEventDetectorRegistry.FromTypes([typeof(NoEvents), typeof(string)]).ImplementedStages);

    [Fact]
    public void FromTypes_RejectsDoubleClaims() =>
        Assert.Contains("claimed by both", Assert.Throws<InvalidOperationException>(() =>
            VehicleEventDetectorRegistry.FromTypes([typeof(ClaimsBusError), typeof(ClaimsBusErrorToo)])).Message);

    [Fact]
    public void FromTypes_RejectsUnknownSlot() =>
        Assert.Contains("unknown slot", Assert.Throws<InvalidOperationException>(() =>
            VehicleEventDetectorRegistry.FromTypes([typeof(ClaimsUnknown)])).Message);

    [Fact]
    public void FromTypes_RejectsClassesThatAreNotDetectors() =>
        Assert.Throws<InvalidOperationException>(() => VehicleEventDetectorRegistry.FromTypes([typeof(NotADetector)]));

    [Fact]
    public void FromTypes_RejectsAbstractAndPrivateAndArgumentTakingClasses()
    {
        Assert.Throws<InvalidOperationException>(() => VehicleEventDetectorRegistry.FromTypes([typeof(AbstractDetector)]));
        Assert.Throws<InvalidOperationException>(() => VehicleEventDetectorRegistry.FromTypes([typeof(PrivateDetector)]));
        Assert.Throws<InvalidOperationException>(() => VehicleEventDetectorRegistry.FromTypes([typeof(NeedsArguments)]));
    }

    [Fact]
    public void ImplementedCategories_ComeFromImplementedSlotsOnly()
    {
        var registry = VehicleEventDetectorRegistry.FromTypes([typeof(ClaimsBusError), typeof(ClaimsSignalRule)]);
        Assert.Equal([VehicleEventCategory.BusState, VehicleEventCategory.SignalRule],
            registry.ImplementedCategories.Order());
    }

    [Fact]
    public void Attribute_RejectsBlankSlotId() =>
        Assert.Throws<ArgumentException>(() => new VehicleEventDetectorAttribute(" "));

    // ------------------------------------------------------------------ services

    [Fact]
    public void Services_AreTypedImmutableAndOptional()
    {
        var empty = VehicleEventServices.Empty;
        var one = empty.With("text");
        var two = one.With(new List<int> { 1 });
        Assert.Equal(0, empty.Count);
        Assert.Null(empty.Get<string>());
        Assert.Equal("text", one.Get<string>());
        Assert.False(one.Has<List<int>>());
        Assert.True(two.Has<List<int>>());
        Assert.Equal(2, two.Count);
        Assert.Equal("other", one.With("other").Get<string>());
        Assert.Equal("text", one.Get<string>());
    }

    [Fact]
    public void Services_RejectNull() => Assert.Throws<ArgumentNullException>(() => VehicleEventServices.Empty.With<string>(null!));

    [Fact]
    public void Context_DefaultsAndNullChecks()
    {
        var c = new VehicleEventContext([], []);
        Assert.Empty(c.Markers);
        Assert.Equal(VehicleEventContext.DefaultGapThresholdNanoseconds, c.GapThresholdNanoseconds);
        Assert.Same(VehicleEventServices.Empty, c.Services);
        Assert.Throws<ArgumentNullException>(() => new VehicleEventContext(null!, []));
        Assert.Throws<ArgumentNullException>(() => new VehicleEventContext([], null!));
    }
}
