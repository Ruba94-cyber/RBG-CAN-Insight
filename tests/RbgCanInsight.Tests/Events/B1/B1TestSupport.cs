using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Domain;
using Xunit;

namespace RbgCanInsight.Tests.Events.B1;

internal static class B1TestSupport
{
    public static VehicleEventContext Context(IReadOnlyList<CanFrame> frames, VehicleEventServices? services = null) =>
        new(frames, [], null, VehicleEventContext.DefaultGapThresholdNanoseconds, services);

    public static List<VehicleEvent> Run(IVehicleEventDetector detector, IReadOnlyList<CanFrame> frames,
        VehicleEventServices? services = null)
    {
        var events = detector.Detect(Context(frames, services), CancellationToken.None).ToList();
        Assert.Empty(VehicleEventValidator.Validate(events, frames.Count));
        return events;
    }

    public static void AssertCancellable(IVehicleEventDetector detector, IReadOnlyList<CanFrame> frames,
        VehicleEventServices? services = null)
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            detector.Detect(Context(frames, services), cts.Token).ToList());
    }

    public static void AssertDeterministic(IVehicleEventDetector detector, IReadOnlyList<CanFrame> frames,
        VehicleEventServices? services = null)
    {
        var a = detector.Detect(Context(frames, services), CancellationToken.None).ToList();
        var b = detector.Detect(Context(frames, services), CancellationToken.None).ToList();
        Assert.Equal(a, b);
    }

    /// <summary>The detector must be found by the default registry for its slot.</summary>
    public static void AssertRegistered<T>(string slot) where T : IVehicleEventDetector
    {
        var stage = VehicleEventDetectorRegistry.Default.ImplementedStages.Single(s => s.Slot.Id == slot);
        Assert.IsType<T>(stage.Detector);
    }
}
