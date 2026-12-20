using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.Events.B7;

public sealed class IsoTpConformanceDetectorTests
{
    private const uint Tester = 0x7E0, Ecu = 0x7E8;

    private static byte[] Ff(int length, params byte[] data) => [(byte)(0x10 | (length >> 8)), (byte)length, .. data];
    private static byte[] Cf(int sn, params byte[] data) => [(byte)(0x20 | (sn & 0xF)), .. data];

    /// <summary>A 20-byte message whose second consecutive frame repeats sequence number 1.</summary>
    private static TraceBuilder BadSequence() => new TraceBuilder()
        .Frame(Ecu, Ff(20, 0x62, 0xF1, 0x90, 1, 2, 3)).Advance(1)
        .Frame(Tester, [0x30, 0x00, 0x01, 0x55, 0x55, 0x55, 0x55, 0x55]).Advance(1)
        .Frame(Ecu, Cf(1, 1, 2, 3, 4, 5, 6, 7)).Advance(1)
        .Frame(Ecu, Cf(1, 8, 9, 10, 11, 12, 13, 14)).Advance(1);

    private static VehicleEventContext Context(TraceBuilder t, VehicleEventServices? services = null) =>
        new(t.ToFrames(), [], null, VehicleEventContext.DefaultGapThresholdNanoseconds, services);

    [Fact]
    public void ReportsASequenceNumberFindingWithEvidence()
    {
        var trace = BadSequence();
        var events = new IsoTpConformanceDetector().Detect(Context(trace), CancellationToken.None).ToList();
        Assert.Empty(VehicleEventValidator.Validate(events, trace.Count));
        var ev = Assert.Single(events, e => e.KindId == "isotp.conformance.itp-001");
        Assert.Equal(VehicleEventCategory.Conformance, ev.Category);
        Assert.StartsWith("ITP-001", ev.Description);
        Assert.Contains("0x7E8", ev.Source);
    }

    [Fact]
    public void IsDeterministic()
    {
        var a = new IsoTpConformanceDetector().Detect(Context(BadSequence()), CancellationToken.None).ToList();
        var b = new IsoTpConformanceDetector().Detect(Context(BadSequence()), CancellationToken.None).ToList();
        Assert.NotEmpty(a);
        Assert.Equal(a, b);
    }

    [Fact]
    public void EmptyTraceProducesNothing() =>
        Assert.Empty(new IsoTpConformanceDetector().Detect(
            new VehicleEventContext([], []), CancellationToken.None));

    [Fact]
    public void HonoursCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            new IsoTpConformanceDetector().Detect(Context(BadSequence()), cts.Token));
    }

    [Fact]
    public void UsesOptionsFromTheServiceBag()
    {
        // Disable the sequence finding noise from padding; only check that the options object is applied.
        var options = new IsoTpConformanceOptions { CheckPadding = false };
        var services = VehicleEventServices.Empty.With(new IsoTpConformanceSettings(options));
        var events = new IsoTpConformanceDetector().Detect(Context(BadSequence(), services), CancellationToken.None);
        Assert.DoesNotContain(events, e => e.KindId.EndsWith("itp-016", StringComparison.Ordinal));
    }

    [Fact]
    public void IsRegisteredInItsSlotAndRunsInTheDefaultPipeline()
    {
        var stage = VehicleEventDetectorRegistry.Default.ImplementedStages
            .Single(s => s.Slot.Id == VehicleEventSlots.IsoTpConformance);
        Assert.IsType<IsoTpConformanceDetector>(stage.Detector);
        var trace = BadSequence();
        var result = VehicleEventPipeline.Default.RunDetailed(Context(trace), CancellationToken.None);
        Assert.Empty(result.Failures);
        Assert.Contains(result.Events, e => e.DetectorId == VehicleEventSlots.IsoTpConformance);
    }
}
