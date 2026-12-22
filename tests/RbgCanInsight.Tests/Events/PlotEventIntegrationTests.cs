using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Correlation;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.Events;

public sealed class PlotEventIntegrationTests
{
    [Fact]
    public void EveryCategory_MapsToAKindWithTheSameName() =>
        Assert.All(Enum.GetValues<VehicleEventCategory>(), c =>
            Assert.Equal(c.ToString(), PlotEventBuilder.KindOf(c).ToString()));

    [Fact]
    public void CategoriesAndKinds_AreInOneToOneCorrespondence()
    {
        Assert.Equal(Enum.GetValues<VehicleEventCategory>().Length, Enum.GetValues<PlotEventKind>().Length);
        Assert.Equal(Enum.GetValues<PlotEventKind>().Length,
            Enum.GetValues<VehicleEventCategory>().Select(PlotEventBuilder.KindOf).Distinct().Count());
    }

    [Fact]
    public void KindOrder_FollowsCategoryOrder_SoTheStripSortStaysStable() =>
        Assert.Equal(Enum.GetValues<VehicleEventCategory>().Select(c => (int)c),
            Enum.GetValues<VehicleEventCategory>().Select(c => (int)PlotEventBuilder.KindOf(c)));

    [Fact]
    public void KindOf_RejectsUnknownCategory() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => PlotEventBuilder.KindOf((VehicleEventCategory)999));

    [Fact]
    public void ToPlotEvents_UsesDescriptionAndFirstEvidenceFrame()
    {
        var ev = new VehicleEvent(7, "bus.x", VehicleEventCategory.BusState, VehicleEventSeverity.Error,
            "Bus-off inferred", [9, 3]);
        var plot = Assert.Single(PlotEventBuilder.ToPlotEvents([ev]));
        Assert.Equal(new PlotEvent(7, PlotEventKind.BusState, "Bus-off inferred", 9), plot);
    }

    [Fact]
    public void ToPlotEvents_EventWithoutEvidence_HasFrameMinusOne() =>
        Assert.Equal(-1, PlotEventBuilder.ToPlotEvents([new VehicleEvent(1, "marker.b", VehicleEventCategory.Marker,
            VehicleEventSeverity.Info, "m", [])])[0].FrameIndex);

    [Fact]
    public void ToPlotEvents_RejectsNull() => Assert.Throws<ArgumentNullException>(() => PlotEventBuilder.ToPlotEvents(null!));

    [Fact]
    public void BuildAll_WithACustomPipeline_ShowsItsEventsOnTheStrip()
    {
        var registry = VehicleEventDetectorRegistry.FromTypes([typeof(StripProbe)]);
        var frames = new TraceBuilder().Periodic(0x100, [1], 10, 1).ToFrames();
        var events = PlotEventBuilder.BuildAll(frames, [], pipeline: new VehicleEventPipeline(registry));
        var e = Assert.Single(events);
        Assert.Equal(PlotEventKind.NetworkManagement, e.Kind);
        Assert.Equal("probe", e.Label);
        Assert.Equal(4, e.FrameIndex);
    }

    [VehicleEventDetector(VehicleEventSlots.NetworkManagement)]
    public sealed class StripProbe : IVehicleEventDetector
    {
        public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken) =>
            [new VehicleEvent(context.Frames[4].TimestampNanoseconds, "nm.probe", VehicleEventCategory.NetworkManagement,
                VehicleEventSeverity.Info, "probe", [4])];
    }

    [Fact]
    public void BuildAll_PassesServicesToTheDetectors()
    {
        var registry = VehicleEventDetectorRegistry.FromTypes([typeof(ServiceProbe)]);
        var events = PlotEventBuilder.BuildAll([], [], services: VehicleEventServices.Empty.With("token-xyz"),
            pipeline: new VehicleEventPipeline(registry));
        Assert.Equal("token-xyz", Assert.Single(events).Label);
    }

    [VehicleEventDetector(VehicleEventSlots.PowerState)]
    public sealed class ServiceProbe : IVehicleEventDetector
    {
        public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken) =>
            context.Services.Get<string>() is { } s
                ? [new VehicleEvent(0, "power.probe", VehicleEventCategory.PowerState, VehicleEventSeverity.Info, s, [])]
                : [];
    }

    [Fact]
    public void Build_IgnoresDetectorsOutsideTheCoreSet()
    {
        var frames = new TraceBuilder().Periodic(0x100, [1], 5, 1).ToFrames();
        Assert.Empty(PlotEventBuilder.Build(frames, []));
    }

    [Fact]
    public void BuildAll_Cancellation_IsObserved()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => PlotEventBuilder.BuildAll([], [], cancellationToken: cts.Token));
    }

    [Fact]
    public void BuildAll_Null_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => PlotEventBuilder.BuildAll(null!, []));
        Assert.Throws<ArgumentNullException>(() => PlotEventBuilder.BuildAll([], null!));
    }

    // ------------------------------------------------------------------ style / legend / filter

    [Fact]
    public void ActiveKinds_IncludeTheCoreKinds_InEnumOrder()
    {
        Assert.All(PlotEventStyle.CoreKinds, k => Assert.Contains(k, PlotEventStyle.ActiveKinds));
        Assert.Equal(PlotEventStyle.ActiveKinds.Order(), PlotEventStyle.ActiveKinds);
    }

    [Fact]
    public void ActiveKinds_CoverEveryImplementedSlotCategory() =>
        Assert.All(VehicleEventDetectorRegistry.Default.ImplementedCategories,
            c => Assert.Contains(PlotEventBuilder.KindOf(c), PlotEventStyle.ActiveKinds));

    [Fact]
    public void EveryKind_HasADistinctNameAndLegendRow()
    {
        var kinds = Enum.GetValues<PlotEventKind>();
        Assert.Equal(kinds.Length, kinds.Select(PlotEventStyle.Name).Distinct().Count());
        foreach (var kind in kinds)
        {
            var row = Assert.Single(PlotLegendEntries.All.Concat(PlotLegendEntries.VehicleEventEntries)
                .DistinctBy(e => e.Title), e => e.Title == PlotEventStyle.Name(kind));
            Assert.Equal(PlotEventStyle.Glyph(kind), row.Symbol);
        }
    }

    [Fact]
    public void LegendRows_FitTheDescriptionBudget() =>
        Assert.All(PlotLegendEntries.All.Concat(PlotLegendEntries.VehicleEventEntries),
            e => Assert.InRange(e.Description.Length, 1, PlotLegendEntries.MaxDescriptionLength));

    [Fact]
    public void Legend_ListsOnlyActiveVehicleEventKinds()
    {
        var active = PlotEventStyle.ActiveKinds.Select(PlotEventStyle.Name).ToHashSet();
        foreach (var row in PlotLegendEntries.VehicleEventEntries)
            Assert.Equal(active.Contains(row.Title), PlotLegendEntries.All.Any(e => e.Title == row.Title));
    }

    [Fact]
    public void NewKinds_RankBelowNrcAndAboveNothingThatIsUnknown()
    {
        foreach (var kind in Enum.GetValues<PlotEventKind>().Where(k => !PlotEventStyle.CoreKinds.Contains(k)))
        {
            Assert.InRange(PlotEventStyle.Priority(kind), 1, PlotEventStyle.Priority(PlotEventKind.Nrc) - 1);
            Assert.NotEqual("6E7781", PlotEventStyle.ColorHex(kind));
        }
    }

    // ------------------------------------------------------------------ grouping

    [Fact]
    public void Grouper_DominantKind_UsesPriorityOfNewKinds()
    {
        var events = new[]
        {
            new PlotEvent(100, PlotEventKind.Transfer, "t", 1),
            new PlotEvent(101, PlotEventKind.BusState, "b", 2),
            new PlotEvent(102, PlotEventKind.UdsRequest, "r", 3)
        };
        var group = Assert.Single(PlotEventGrouper.Group(events, 0, 1000, 100, minGapPixels: 50));
        Assert.Equal(PlotEventKind.BusState, group.DominantKind);
        Assert.Equal(3, group.Count);
    }

    [Fact]
    public void Grouper_FilterCanHideANewKind()
    {
        var events = new[]
        {
            new PlotEvent(100, PlotEventKind.PowerState, "p", 1),
            new PlotEvent(500, PlotEventKind.Gap, "g", 2)
        };
        var groups = PlotEventGrouper.Group(events, 0, 1000, 100, isVisible: k => k != PlotEventKind.PowerState);
        Assert.Equal(PlotEventKind.Gap, Assert.Single(groups).DominantKind);
    }

    [Fact]
    public void Grouper_MixedPipelineEvents_StayWithinThePixelBound()
    {
        var frames = new TraceBuilder().Periodic(0x100, [1], 2000, 1).ToFrames();
        var many = frames.Select((f, i) => new PlotEvent(f.TimestampNanoseconds,
            (PlotEventKind)(i % Enum.GetValues<PlotEventKind>().Length), "e", i)).ToArray();
        var groups = PlotEventGrouper.Group(many, many[0].TimestampNanoseconds, many[^1].TimestampNanoseconds, 300);
        Assert.InRange(groups.Count, 1, 300 / 10 + 1);
        Assert.Equal(many.Length, groups.Sum(g => g.Count));
    }
}
