using RbgCanInsight.TraceIO;
using RbgCanInsight.TraceIO.Sessions;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>Performance sanity checks for a session made of many splits (synthetic data only): the importer must hold at most
/// one split open at a time and stay well within a generous time bound, so a long recording cannot exhaust file handles or memory.</summary>
public sealed class SessionImportScaleTests
{
    private const long Sec = 1_000_000_000L;
    private static readonly long T0 = SessionTestData.UnixNs(SessionTestData.T0);
    private const int Splits = 50;
    private const int FramesPerSplit = 200;

    private static async Task<TempLogFolder> BuildAsync()
    {
        var f = new TempLogFolder();
        for (var split = 0; split < Splits; split++)
        {
            var frames = Enumerable.Range(0, FramesPerSplit)
                .Select(i => ((long)i * Sec / 100, (uint)(0x100 + (i % 16)))).ToArray();
            await f.Mf4Async($"2F6913DB/00000001/{split + 1:X8}.MF4", T0 + split * 10 * Sec, frames);
        }

        return f;
    }

    [Fact]
    public async Task FiftySplitSessionImportsWithOneSplitOpenAtATime()
    {
        using var f = await BuildAsync();
        var session = Assert.Single((await LogSessionDiscovery.DiscoverAsync(f.Root)).Sessions);
        Assert.Equal(Splits, session.FileCount);

        var report = new LogSessionReport();
        long count = 0;
        long previous = long.MinValue;
        await foreach (var frame in LogSessionSource.ReadAsync(session, report: report))
        {
            Assert.True(frame.TimestampNanoseconds >= previous, "frames stay in time order across splits");
            previous = frame.TimestampNanoseconds;
            count++;
        }

        Assert.Equal((long)Splits * FramesPerSplit, count);
        Assert.Equal(1, report.MaxConcurrentSplits);
        Assert.Equal(Splits, report.SplitsRead);
        Assert.Equal(0, report.SplitsSkipped);
    }

    [Fact]
    public async Task FiftySplitSessionImportsThroughTheTraceSessionWithinAGenerousTimeBound()
    {
        using var f = await BuildAsync();
        var key = (await LogSessionDiscovery.DiscoverAsync(f.Root)).Sessions[0].Key.ToString();
        var health = new TraceImportHealth();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var frames = 0L;
        var result = await TraceSession.ImportIntoAsync([key], TraceMergeMode.ByTime, health, _ => frames++);
        watch.Stop();

        Assert.Equal((long)Splits * FramesPerSplit, frames);
        Assert.Equal(1, result.SourceIndex.SourceCount);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), $"import took {watch.Elapsed}");
    }

    [Fact]
    public async Task DiscoveryOfAFiftySplitFolderIsQuickAndGroupsOneSession()
    {
        using var f = await BuildAsync();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var found = await LogSessionDiscovery.DiscoverAsync(f.Root);
        watch.Stop();
        Assert.Single(found.Sessions);
        Assert.Empty(found.Skipped);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"discovery took {watch.Elapsed}");
    }
}
