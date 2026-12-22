using RbgCanInsight.Analysis.E2E;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Correlation;
using RbgCanInsight.Dbc;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B1.B1TestSupport;

namespace RbgCanInsight.Tests.R3.B4;

public sealed class EventCategoryTests
{
    private static readonly VehicleEventCategory[] Legacy =
    [
        VehicleEventCategory.UdsRequest, VehicleEventCategory.UdsResponse, VehicleEventCategory.Nrc, VehicleEventCategory.Dtc,
        VehicleEventCategory.ErrorFrame, VehicleEventCategory.Gap, VehicleEventCategory.Marker, VehicleEventCategory.BusState,
        VehicleEventCategory.NetworkManagement, VehicleEventCategory.PowerState, VehicleEventCategory.SignalRule,
        VehicleEventCategory.DiagnosticState, VehicleEventCategory.Transfer, VehicleEventCategory.Conformance
    ];

    [Fact]
    public void PersistedValues_OfExistingMembers_AreStable_AndNewOnesAreAppended()
    {
        for (var i = 0; i < Legacy.Length; i++) Assert.Equal(i, (int)Legacy[i]);
        Assert.Equal(14, (int)VehicleEventCategory.Timing);
        Assert.Equal(15, (int)VehicleEventCategory.Gateway);
        Assert.Equal(16, (int)VehicleEventCategory.E2E);
        Assert.Equal(17, (int)VehicleEventCategory.Plausibility);
        Assert.Equal(18, Enum.GetValues<VehicleEventCategory>().Length);
        for (var i = 0; i < Legacy.Length; i++) Assert.Equal(i, (int)Enum.Parse<PlotEventKind>(Legacy[i].ToString()));
        Assert.Equal(18, Enum.GetValues<PlotEventKind>().Length);
    }

    [Fact]
    public void KindOf_IsTotal_AndInjective_AndNamesMatch()
    {
        var kinds = Enum.GetValues<VehicleEventCategory>().Select(PlotEventBuilder.KindOf).ToList();
        Assert.Equal(kinds.Count, kinds.Distinct().Count());
        foreach (var c in Enum.GetValues<VehicleEventCategory>())
            Assert.Equal(c.ToString(), PlotEventBuilder.KindOf(c).ToString());
    }

    [Fact]
    public void Style_IsDefinedAndDistinctForEveryKind()
    {
        var kinds = Enum.GetValues<PlotEventKind>();
        foreach (var k in kinds)
        {
            Assert.NotEqual("?", PlotEventStyle.Glyph(k));
            Assert.False(string.IsNullOrWhiteSpace(PlotEventStyle.Name(k)));
        }
        Assert.Equal(kinds.Length, kinds.Select(PlotEventStyle.Glyph).Distinct().Count());
        Assert.Equal(kinds.Length, kinds.Select(PlotEventStyle.Name).Distinct().Count());
        Assert.Equal(kinds.Length, kinds.Select(PlotEventStyle.ColorHex).Distinct().Count());
    }

    [Fact]
    public void Legend_ListsEveryActiveKind_WithinLengthLimit()
    {
        foreach (var kind in PlotEventStyle.ActiveKinds)
            Assert.Contains(PlotLegendEntries.All, e => e.Title == PlotEventStyle.Name(kind) && e.Symbol == PlotEventStyle.Glyph(kind));
        foreach (var kind in new[] { PlotEventKind.Timing, PlotEventKind.Gateway, PlotEventKind.E2E, PlotEventKind.Plausibility })
            Assert.Contains(kind, PlotEventStyle.ActiveKinds);
        Assert.All(PlotLegendEntries.All, e => Assert.InRange(e.Description.Length, 1, PlotLegendEntries.MaxDescriptionLength));
        Assert.Equal(PlotLegendEntries.All.Count, PlotLegendEntries.All.Select(e => e.Title).Distinct().Count());
    }

    [Fact]
    public void ActiveKinds_AreExactlyCoreKindsPlusImplementedCategories()
    {
        var expected = PlotEventStyle.CoreKinds
            .Concat(VehicleEventDetectorRegistry.Default.ImplementedCategories.Select(PlotEventBuilder.KindOf))
            .Distinct().OrderBy(k => (int)k).ToList();
        Assert.Equal(expected, PlotEventStyle.ActiveKinds.ToList());
    }

    [Fact]
    public void Slots_DeclareTheirOwnCategories()
    {
        Assert.Equal([VehicleEventCategory.Timing], VehicleEventSlots.Find(VehicleEventSlots.CycleTiming)!.Categories);
        Assert.Equal([VehicleEventCategory.Gateway], VehicleEventSlots.Find(VehicleEventSlots.Gateway)!.Categories);
        Assert.Equal([VehicleEventCategory.E2E], VehicleEventSlots.Find(VehicleEventSlots.E2e)!.Categories);
        Assert.Equal([VehicleEventCategory.Plausibility], VehicleEventSlots.Find(VehicleEventSlots.SignalPlausibility)!.Categories);
        Assert.Equal([VehicleEventCategory.SignalRule], VehicleEventSlots.Find(VehicleEventSlots.SignalRule)!.Categories);
    }

    // ---- each detector emits its own category

    private static readonly byte[] Payload = [1, 2, 3, 4, 5, 6, 7, 8];

    private static DbcDatabase Db(uint id, int? cycle, params DbcSignal[] signals) =>
        new("Synthetic", new Dictionary<uint, DbcMessage>
        {
            [id] = new DbcMessage(id, "Msg", 8, "ECU", false, signals, NominalCycleTimeMilliseconds: cycle)
        });

    [Fact]
    public void CycleTimeDetector_EmitsTiming()
    {
        var frames = new TraceBuilder().At(0).Periodic(0x100, Payload, 5, 10).Advance(15).Periodic(0x100, Payload, 5, 10).ToFrames();
        var services = VehicleEventServices.Empty.With(new VehicleEventDatabases([Db(0x100, 10)]));
        var events = Run(new CycleTimeDetector(), frames, services);
        Assert.NotEmpty(events);
        Assert.All(events, e => Assert.Equal(VehicleEventCategory.Timing, e.Category));
        Assert.All(events, e => Assert.Equal(PlotEventKind.Timing, PlotEventBuilder.KindOf(e.Category)));
    }

    [Fact]
    public void GatewayDetector_EmitsGateway()
    {
        var frames = new List<CanFrame>();
        var n = 1;
        for (var i = 0; i < 20; i++)
        {
            var t = i * 10_000_000L;
            var p = new byte[] { (byte)i, 0, 3, 4, 5, 6, 7, 8 };
            frames.Add(new CanFrame(0, 0x100, p, t, CanFrameFlags.None, n++));
            if (i != 7) frames.Add(new CanFrame(1, 0x100, p, t + 1_000_000, CanFrameFlags.None, n++));
        }
        var settings = new GatewayEventSettings { Routes = [new(0, 0x100, false, 1, 0x100, false)] };
        var events = Run(new GatewayEventDetector(), frames, VehicleEventServices.Empty.With(settings));
        Assert.NotEmpty(events);
        Assert.All(events, e => Assert.Equal(VehicleEventCategory.Gateway, e.Category));
    }

    [Fact]
    public void E2eDetector_EmitsE2E()
    {
        var c = E2eConfig.P06(0, 0x100, false, 3, 8);
        var frames = new List<CanFrame>();
        for (var i = 0; i < 12; i++)
        {
            var data = E2eProtector.Protect(c, [0x11, 0x22, 0x33, 0x44, 0x55, 0x66], i);
            if (i == 5) data[7] ^= 0xFF;
            frames.Add(new CanFrame(0, 0x100, data, i * 10_000_000L, CanFrameFlags.None, i + 1));
        }
        var events = Run(new E2eEventDetector(), frames, VehicleEventServices.Empty.With(new E2eEventSettings { Configs = [c] }));
        Assert.NotEmpty(events);
        Assert.All(events, e => Assert.Equal(VehicleEventCategory.E2E, e.Category));
    }

    [Fact]
    public void PlausibilityDetector_EmitsPlausibility_AndSignalRuleStaysSignalRule()
    {
        var sig = new DbcSignal("Temp", 0, 8, DbcByteOrder.Intel, false, 1, 0, 0, 100, "", "");
        var b = new TraceBuilder().At(0);
        for (var i = 0; i < 40; i++) b.Frame(0x100, [(byte)(i is >= 10 and <= 14 ? 200 : 50 + i % 3), 0, 0, 0, 0, 0, 0, 0]).Advance(10);
        var services = VehicleEventServices.Empty.With(new VehicleEventDatabases([Db(0x100, null, sig)]));
        var events = Run(new PlausibilityDetector(), b.ToFrames(), services);
        Assert.Contains(events, e => e.KindId == PlausibilityDetector.OutOfRangeKind);
        Assert.All(events, e => Assert.Equal(VehicleEventCategory.Plausibility, e.Category));
        Assert.DoesNotContain(events, e => e.Category == VehicleEventCategory.SignalRule);
        Assert.Contains(VehicleEventCategory.SignalRule, VehicleEventSlots.Find(VehicleEventSlots.SignalRule)!.Categories);
    }

    // ---- strip regression and grouping

    [Fact]
    public void ToPlotEvents_PreExistingCategories_MapUnchanged()
    {
        var events = Legacy.Select((c, i) => new VehicleEvent(i * 1000L, "k", c, VehicleEventSeverity.Info,
            "d" + i, [i + 1], "src")).ToList();
        var plot = PlotEventBuilder.ToPlotEvents(events);
        Assert.Equal(Legacy.Length, plot.Count);
        for (var i = 0; i < plot.Count; i++)
        {
            Assert.Equal(Legacy[i].ToString(), plot[i].Kind.ToString());
            Assert.Equal("d" + i, plot[i].Label);
        }
    }

    [Fact]
    public void Grouper_KeepsNewKindsSeparate_WhenFarApart_AndFiltersByKind()
    {
        PlotEvent[] events =
        [
            new(0, PlotEventKind.Timing, "t", 1), new(500_000_000, PlotEventKind.Gateway, "g", 2),
            new(1_000_000_000, PlotEventKind.E2E, "e", 3), new(1_500_000_000, PlotEventKind.Plausibility, "p", 4)
        ];
        var groups = PlotEventGrouper.Group(events, 0, 2_000_000_000, 1000);
        Assert.Equal([PlotEventKind.Timing, PlotEventKind.Gateway, PlotEventKind.E2E, PlotEventKind.Plausibility],
            groups.Select(g => g.DominantKind).ToArray());
        var filtered = PlotEventGrouper.Group(events, 0, 2_000_000_000, 1000, isVisible: k => k != PlotEventKind.Gateway);
        Assert.DoesNotContain(filtered, g => g.DominantKind == PlotEventKind.Gateway);
        var merged = Assert.Single(PlotEventGrouper.Group(
            [new(0, PlotEventKind.Plausibility, "p", 1), new(1, PlotEventKind.Timing, "t", 2)], 0, 2_000_000_000, 1000));
        Assert.Equal(PlotEventKind.Timing, merged.DominantKind);
    }

    // ---- R3-20 serialization / ordering

    [Fact]
    public void CategoryNames_GoldenStrings_AndOrder()
    {
        Assert.Equal(
            ["All categories", "UDS request", "UDS response", "Negative response", "DTC", "Error frame", "Traffic gap", "Bookmark",
             "Bus state", "Network management", "Power state", "Signal rule", "ECU state", "Flash transfer", "Conformance",
             "Timing", "Gateway", "E2E", "Plausibility"],
            VehicleEventList.CategoryChoices.ToArray());
        Assert.Equal("Timing,Gateway,E2E,Plausibility",
            string.Join(',', new[] { VehicleEventCategory.Timing, VehicleEventCategory.Gateway, VehicleEventCategory.E2E, VehicleEventCategory.Plausibility }));
    }

    [Fact]
    public void CategoryFilter_SelectsNewCategoryByIndex()
    {
        var list = new VehicleEventList();
        list.SetEvents(
        [
            new VehicleEvent(1, "k", VehicleEventCategory.Timing, VehicleEventSeverity.Info, "a", [1], "s"),
            new VehicleEvent(2, "k", VehicleEventCategory.BusState, VehicleEventSeverity.Info, "b", [2], "s")
        ]);
        list.SetFilter(VehicleEventList.CategoryChoices.ToList().IndexOf("Timing"), 0, null);
        Assert.Equal("a", Assert.Single(list.Visible).Description);
        list.SetFilter(VehicleEventList.CategoryChoices.ToList().IndexOf("Bus state"), 0, null);
        Assert.Equal("b", Assert.Single(list.Visible).Description);
    }

    [Fact]
    public void PipelineOrder_SameTimestamp_IsDeterministicByCategoryValue()
    {
        var a = new VehicleEvent(5, "k", VehicleEventCategory.Plausibility, VehicleEventSeverity.Info, "p", [1], "s");
        var b = new VehicleEvent(5, "k", VehicleEventCategory.BusState, VehicleEventSeverity.Info, "b", [1], "s");
        var sorted = new[] { a, b }.OrderBy(e => e.TimestampNanoseconds).ThenBy(e => e.Category).Select(e => e.Description).ToArray();
        Assert.Equal(["b", "p"], sorted);
    }
}
