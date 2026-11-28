using RbgCanInsight.Analysis;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class CancellableTaskRegistryTests
{
    [Fact]
    public async Task DrainWaitsForEveryCancelledWorkerBeforeReturning()
    {
        using var registry = new CancellableTaskRegistry();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationObservedAfterRelease = false;
        Task<bool>? worker = registry.Run(token =>
        {
            started.TrySetResult();
            release.Task.GetAwaiter().GetResult();
            cancellationObservedAfterRelease = token.IsCancellationRequested;
            return true;
        });

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        registry.Cancel(worker);
        worker = null; // Simulate a rebuild invalidating the current-task handle.
        var drain = registry.CancelAndDrainAsync();
        Assert.False(drain.IsCompleted);

        release.TrySetResult();
        await drain.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(cancellationObservedAfterRelease);
    }
}
