using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B6.B6TestSupport;

namespace RbgCanInsight.Tests.Events.B6;

public sealed class SpecConformanceDetectorTests
{
    private static TraceBuilder Trace() => new TraceBuilder()
        .UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41, 0x42]).Advance(5)
        .UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41, 0x42]);

    private static VehicleEventContext Context(TraceBuilder trace, bool withCatalog)
    {
        var services = withCatalog
            ? VehicleEventServices.Empty.With(new SpecConformanceCatalogs([Catalog([Did(0xF405)])]))
            : VehicleEventServices.Empty;
        return new VehicleEventContext(trace.ToFrames(), [], null, VehicleEventContext.DefaultGapThresholdNanoseconds, services);
    }

    [Fact]
    public void ProducesNothingWithoutCatalogs()
    {
        Assert.Empty(new SpecConformanceDetector().Detect(Context(Trace(), false), CancellationToken.None));
    }

    [Fact]
    public void ProducesAggregatedConformanceEventsWithEvidence()
    {
        var trace = Trace();
        var events = new SpecConformanceDetector().Detect(Context(trace, true), CancellationToken.None).ToList();
        Assert.Empty(VehicleEventValidator.Validate(events, trace.Count));
        var ev = Assert.Single(events);
        Assert.Equal("spec.conformance.spc-002", ev.KindId);
        Assert.Equal(VehicleEventCategory.Conformance, ev.Category);
        Assert.Contains("2 occurrences", ev.Description);
        Assert.Equal(VehicleEventConfidence.Observed, ev.Confidence);
    }

    [Fact]
    public void IsRegisteredInItsSlotAndRunsInTheDefaultPipeline()
    {
        var stage = VehicleEventDetectorRegistry.Default.ImplementedStages.Single(s => s.Slot.Id == VehicleEventSlots.SpecConformance);
        Assert.IsType<SpecConformanceDetector>(stage.Detector);
        var trace = Trace();
        var result = VehicleEventPipeline.Default.RunDetailed(Context(trace, true), CancellationToken.None);
        Assert.Empty(result.Failures);
        Assert.Contains(result.Events, e => e.KindId == "spec.conformance.spc-002");
    }

    [Fact]
    public void IsCancellableAndDeterministic()
    {
        var trace = Trace();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            new SpecConformanceDetector().Detect(Context(trace, true), cts.Token).ToList());
        var a = new SpecConformanceDetector().Detect(Context(trace, true), CancellationToken.None).ToList();
        var b = new SpecConformanceDetector().Detect(Context(trace, true), CancellationToken.None).ToList();
        Assert.Equal(a, b);
    }

    [Fact]
    public void ConversationInputGivesTheSameEvents()
    {
        var trace = Trace();
        var frames = trace.ToFrames();
        var conversations = DiagnosticConversationBuilder.Build(frames, UdsTransactionAnalyzer.Analyze(frames));
        var services = VehicleEventServices.Empty.With(new SpecConformanceCatalogs([Catalog([Did(0xF405)])]));
        var with = new SpecConformanceDetector().Detect(new VehicleEventContext(frames, conversations, null,
            VehicleEventContext.DefaultGapThresholdNanoseconds, services), CancellationToken.None).Select(e => e.KindId);
        var without = new SpecConformanceDetector().Detect(Context(trace, true), CancellationToken.None).Select(e => e.KindId);
        Assert.Equal(without, with);
    }
}
