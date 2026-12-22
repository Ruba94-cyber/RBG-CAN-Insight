using System.Diagnostics;
using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Reports;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.Tests.R2.C2;

public sealed class LargeTraceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rbg-large").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }
    private string P(string name) => Path.Combine(_dir, name);

    private static List<CanFrame> Synthetic(int count, bool withGapAndErrors)
    {
        var frames = new List<CanFrame>(count);
        long t = 1_000_000;
        for (var i = 0; i < count; i++)
        {
            t += 1_000_000; // 1 ms
            if (withGapAndErrors && i == count / 2) t += 3_000_000_000L; // 3 s silence
            if (withGapAndErrors && i is 10 or 11) frames.Add(new CanFrame(0, 0, ReadOnlySpan<byte>.Empty, t, CanFrameFlags.Error));
            else frames.Add(new CanFrame(i % 2, (uint)(0x100 + i % 5), [(byte)i, 1, 2, 3], t));
        }
        return frames;
    }

    private async Task<string> Asc(string name, List<CanFrame> frames)
    {
        var path = P(name);
        await TraceExporter.WriteAscAsync(path, frames);
        return path;
    }

    // ---- sidecar index ----

    [Fact]
    public async Task IndexRoundTripsAndDescribesTheTrace()
    {
        var frames = Synthetic(200_000, true);
        var path = await Asc("a.asc", frames);
        var index = await TraceSidecarIndex.BuildAsync(path);
        index.Save(path);
        Assert.True(File.Exists(TraceSidecarIndex.PathFor(path)));

        Assert.True(TraceSidecarIndex.TryLoad(path, out var loaded, out var reason), reason);
        Assert.Equal(index.FrameCount, loaded!.FrameCount);
        Assert.Equal(frames.Count, loaded.FrameCount);
        Assert.True(loaded.TimestampsInOrder);
        Assert.Equal(frames[0].TimestampNanoseconds, loaded.FirstTimestampNanoseconds);
        Assert.Equal(frames[^1].TimestampNanoseconds, loaded.LastTimestampNanoseconds);
        Assert.Equal(frames.Count / TraceSidecarIndex.DefaultCheckpointInterval + 1, loaded.Checkpoints.Count);
        Assert.Equal(frames.Count, loaded.IdHistogram.Sum(h => h.Frames)); // every frame, error frames included
        Assert.Equal(5 * 2 + 1, loaded.IdHistogram.Count); // 5 ids x 2 channels, plus the error pseudo id
        var gap = Assert.Single(loaded.GapSpans);
        Assert.True(gap.EndNanoseconds - gap.StartNanoseconds >= 3_000_000_000L);
        var errors = Assert.Single(loaded.ErrorSpans);
        Assert.Equal(2, errors.Frames);
    }

    [Fact]
    public async Task IndexMatchesTheDirectBuild()
    {
        var frames = Synthetic(5000, true);
        var path = await Asc("b.asc", frames);
        var viaFile = await TraceSidecarIndex.BuildAsync(path);
        var direct = TraceSidecarIndex.Build(path, frames);
        Assert.Equal(direct.FrameCount, viaFile.FrameCount);
        Assert.Equal(direct.IdHistogram.Select(h => (h.Channel, h.Identifier, h.Frames)), viaFile.IdHistogram.Select(h => (h.Channel, h.Identifier, h.Frames)));
    }

    [Fact]
    public async Task StaleIndexIsRejected()
    {
        var path = await Asc("c.asc", Synthetic(1000, false));
        (await TraceSidecarIndex.BuildAsync(path)).Save(path);
        Assert.True(TraceSidecarIndex.TryLoad(path, out _, out _));

        // Same size, new modification time.
        File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddMinutes(5));
        Assert.False(TraceSidecarIndex.TryLoad(path, out var none, out var reason));
        Assert.Null(none);
        Assert.Contains("modification time", reason);

        // New size.
        (await TraceSidecarIndex.BuildAsync(path)).Save(path);
        File.AppendAllText(path, "\n");
        Assert.False(TraceSidecarIndex.TryLoad(path, out _, out reason));
        Assert.Contains("size", reason);
    }

    [Fact]
    public async Task BrokenOrForeignIndexesAreIgnored()
    {
        var path = await Asc("d.asc", Synthetic(100, false));
        Assert.False(TraceSidecarIndex.TryLoad(path, out _, out var reason));
        Assert.Contains("no index", reason);
        File.WriteAllText(TraceSidecarIndex.PathFor(path), "not json");
        Assert.False(TraceSidecarIndex.TryLoad(path, out _, out reason));
        Assert.Contains("unreadable", reason);
        var index = await TraceSidecarIndex.BuildAsync(path);
        index.Version = 99;
        index.Save(path);
        Assert.False(TraceSidecarIndex.TryLoad(path, out _, out reason));
        Assert.Contains("version", reason);
        File.WriteAllText(TraceSidecarIndex.PathFor(path), "null");
        Assert.False(TraceSidecarIndex.TryLoad(path, out _, out _));
    }

    [Fact]
    public async Task FrameRangeBracketsTheWindow()
    {
        var frames = Synthetic(300_000, false);
        var path = await Asc("e.asc", frames);
        var index = await TraceSidecarIndex.BuildAsync(path);
        var from = frames[150_000].TimestampNanoseconds;
        var to = frames[160_000].TimestampNanoseconds;
        var (first, end) = index.FrameRangeFor(from, to);
        Assert.True(first <= 150_000 && end >= 160_001);
        Assert.True(end - first < frames.Count);
        index.TimestampsInOrder = false;
        Assert.Equal((0, frames.Count), index.FrameRangeFor(from, to));
    }

    [Fact]
    public void SpansAreBounded()
    {
        var frames = new List<CanFrame>();
        for (var i = 0; i < TraceSidecarIndex.MaxSpans + 50; i++)
            frames.Add(new CanFrame(0, 1, [1], (long)i * 5_000_000_000L)); // every gap is 5 s
        var index = TraceSidecarIndex.Build(P("none.asc"), frames);
        Assert.Equal(TraceSidecarIndex.MaxSpans, index.GapSpans.Count);
        Assert.True(index.SpansTruncated);
        Assert.Equal(frames.Count - 1, index.GapSpans.Sum(g => g.Frames));
    }

    [Fact]
    public void OutOfOrderTimestampsDisableEarlyStop()
    {
        var frames = new List<CanFrame> { new(0, 1, [1], 10), new(0, 1, [1], 5) };
        Assert.False(TraceSidecarIndex.Build(P("x.asc"), frames).TimestampsInOrder);
    }

    // ---- partial load ----

    [Fact]
    public async Task WindowLoadKeepsOnlyTheWindowAndSaysSo()
    {
        var frames = Synthetic(20_000, false);
        var path = await Asc("w.asc", frames);
        var window = new TraceLoadWindow(frames[5000].TimestampNanoseconds, frames[5999].TimestampNanoseconds);
        var (loaded, info) = await TraceImporter.ReadWindowAsync(path, window);
        Assert.Equal(1000, loaded.Count);
        Assert.All(loaded, f => Assert.True(window.Contains(f.TimestampNanoseconds)));
        Assert.Equal(1000, info.FramesLoaded);
        Assert.Equal(19_000, info.FramesOutsideWindow);
        Assert.False(info.StoppedEarly);
        Assert.Contains("Partial load", info.BannerText);
        Assert.Contains("1,000 frames", info.BannerText);
        Assert.Contains("19,000 frames outside", info.BannerText);
    }

    [Fact]
    public async Task WindowLoadStopsEarlyWithAValidIndex()
    {
        var frames = Synthetic(20_000, false);
        var path = await Asc("w2.asc", frames);
        var index = await TraceSidecarIndex.BuildAsync(path);
        var window = new TraceLoadWindow(frames[100].TimestampNanoseconds, frames[199].TimestampNanoseconds);
        var (loaded, info) = await TraceImporter.ReadWindowAsync(path, window, index);
        Assert.Equal(100, loaded.Count);
        Assert.True(info.StoppedEarly);
        Assert.True(info.FramesOutsideWindow < 20_000 - 100);
        Assert.Contains("19,900 frames of the file are outside this window", info.BannerText);
    }

    [Fact]
    public async Task WindowLoadValidatesAndCancels()
    {
        var path = await Asc("w3.asc", Synthetic(1000, false));
        await Assert.ThrowsAsync<ArgumentException>(() => TraceImporter.ReadWindowAsync(path, new TraceLoadWindow(10, 5)));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TraceImporter.ReadWindowAsync(path, new TraceLoadWindow(0, long.MaxValue), null, null, cts.Token));
    }

    [Fact]
    public async Task WindowLoadReportsProgress()
    {
        var path = await Asc("w4.asc", Synthetic(70_000, false));
        long last = 0;
        // Progress<T> posts each callback to the thread pool (no SynchronizationContext), so reports can run late or
        // out of order and the assertion raced them. A synchronous IProgress<T> observes exactly what was reported.
        var progress = new SyncProgress<long>(v => last = v);
        await TraceImporter.ReadWindowAsync(path, new TraceLoadWindow(0, long.MaxValue), null, progress);
        Assert.Equal(70_000, last);
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    // ---- prescan ----

    [Fact]
    public void PrescanRunsEachPassOnceAndMatchesDirectResults()
    {
        var frames = C2Fixtures.DiagnosticTrace();
        var prescan = new DiagnosticPrescan(frames);
        var direct = RbgCanInsight.Diagnostics.UdsTransactionAnalyzer.Analyze(frames, null, null, default);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(direct.Count, prescan.UdsTransactions().Count);
            _ = prescan.Conversations();
            _ = prescan.Identities();
            _ = prescan.DtcStories();
            _ = prescan.ObdTransactions();
        }
        Assert.All(prescan.Runs, kv => Assert.Equal(1, kv.Value));
        Assert.Equal(5, prescan.Runs.Count);
        Assert.Equal(DiagnosticConversationBuilder.Build(frames, direct).Count, prescan.Conversations().Count);
        Assert.Equal(2, prescan.Identities().Count);
        Assert.Single(prescan.DtcStories());
    }

    [Fact]
    public void PrescanIsSharedByTheReportData()
    {
        var frames = C2Fixtures.DiagnosticTrace();
        var prescan = new DiagnosticPrescan(frames);
        var shared = DiagnosticReportData.Compute(frames, null, null, default, prescan);
        var plain = DiagnosticReportData.Compute(frames);
        Assert.Equal(1, prescan.Runs["uds"]);
        Assert.Equal(1, prescan.Runs["obd"]);
        Assert.Equal(1, prescan.Runs["identities"]);
        Assert.Equal(plain.Conversations.Count, shared.Conversations.Count);
        Assert.Equal(plain.Insight.Events.Count, shared.Insight.Events.Count);
        Assert.Equal(plain.Insight.Identities.Count, shared.Insight.Identities.Count);
        Assert.Equal(plain.Insight.DtcStories.Count, shared.Insight.DtcStories.Count);
        // A prescan of another frame list is not used.
        var other = new DiagnosticPrescan(C2Fixtures.DiagnosticTrace());
        DiagnosticReportData.Compute(frames, null, null, default, other);
        Assert.Empty(other.Runs);
    }

    [Fact]
    public void PrescanIsThreadSafeAndCancellationLeavesNothingCached()
    {
        var frames = C2Fixtures.DiagnosticTrace();
        var prescan = new DiagnosticPrescan(frames);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => prescan.UdsTransactions(cts.Token));
        Assert.Empty(prescan.Runs);
        Parallel.For(0, 16, _ => prescan.Conversations());
        Assert.Equal(1, prescan.Runs["uds"]);
        Assert.Equal(1, prescan.Runs["conversations"]);
    }

    [Fact]
    public void PrescanIsAnEventServiceWithoutTouchingTheContext()
    {
        var prescan = new DiagnosticPrescan(C2Fixtures.DiagnosticTrace());
        var services = RbgCanInsight.Analysis.Events.VehicleEventServices.Empty.With(prescan);
        Assert.Same(prescan, services.Get<DiagnosticPrescan>());
    }

    // ---- budget (opt-in) ----

    [Fact]
    [Trait("Category", "Slow")]
    public void MillionFrameIndexStaysWithinTimeAndMemoryBudget()
    {
        const int n = 1_000_000;
        IEnumerable<CanFrame> Stream()
        {
            for (var i = 0; i < n; i++)
                yield return new CanFrame(i & 1, (uint)(0x100 + i % 64), [(byte)i, 2, 3, 4, 5, 6, 7, 8], 1_000_000L * i);
        }
        var sw = Stopwatch.StartNew();
        var index = TraceSidecarIndex.Build(P("big.asc"), Stream());
        sw.Stop();
        Assert.Equal(n, index.FrameCount);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), sw.Elapsed.ToString());
        // The index is a bounded summary, independent of the frame count: it never holds the frames.
        Assert.Equal(n / TraceSidecarIndex.DefaultCheckpointInterval + 1, index.Checkpoints.Count);
        Assert.Equal(64, index.IdHistogram.Count);
        Assert.True(index.ErrorSpans.Count + index.GapSpans.Count <= 2 * TraceSidecarIndex.MaxSpans);
    }
}
