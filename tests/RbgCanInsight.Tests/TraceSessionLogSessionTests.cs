using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using RbgCanInsight.TraceIO.Sessions;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>Log sessions as sources of the multi-source trace session: one session is one source.</summary>
public sealed class TraceSessionLogSessionTests
{
    private const long Sec = 1_000_000_000L;
    private static readonly long T0 = SessionTestData.UnixNs(SessionTestData.T0);
    private static long At(double seconds) => T0 + (long)(seconds * Sec);
    private static string CanEdge(string session, string split) => $"2F6913DB/{session}/{split}.MF4";

    private static async Task<string> KeyOf(TempLogFolder f, string idContains = "")
    {
        var result = await LogSessionDiscovery.DiscoverAsync(f.Root);
        return result.Sessions.First(s => s.Key.Id.Contains(idContains, StringComparison.Ordinal)).Key.ToString();
    }

    private static async Task<(List<CanFrame> Frames, TraceSessionImportResult Result, TraceImportHealth Health)> Import(
        IReadOnlyList<string> paths, TraceMergeMode mode)
    {
        var health = new TraceImportHealth();
        var frames = new List<CanFrame>();
        var result = await TraceSession.ImportIntoAsync(paths, mode, health, frames.Add);
        return (frames, result, health);
    }

    [Fact]
    public async Task SingleSessionIsOneSourceWithItsCatalogEntry()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("0001", "00000001"), At(0), (0, 1), (Sec, 2));
        await f.Mf4Async(CanEdge("0001", "00000002"), At(10), (0, 3));
        var key = await KeyOf(f);
        var (frames, result, _) = await Import([key], TraceMergeMode.ByTime);
        Assert.Equal(3, frames.Count);
        Assert.Equal(1, result.SourceIndex.SourceCount);
        var source = Assert.Single(result.Sources);
        Assert.Equal(key, source.Path);
        Assert.True(source.IsLogSession);
        Assert.Equal(2, source.LogSession!.FileCount);
        Assert.Equal(new[] { 1u, 2u, 3u }, frames.Select(x => x.Identifier));
        Assert.All(Enumerable.Range(0, frames.Count), i => Assert.Equal(0, result.SourceIndex.SourceAt(i)));
    }

    [Fact]
    public async Task SessionSourceIndexLocatesFramesInOriginalSessionOrder()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("0001", "00000001"), At(0), (0, 1), (Sec, 2));
        var (_, result, _) = await Import([await KeyOf(f)], TraceMergeMode.ByTime);
        var location = result.SourceIndex.Locate(1);
        Assert.Equal(1, location.SourceFrameIndex);
        Assert.Equal(0, location.TimeShiftNanoseconds);
    }

    [Fact]
    public async Task SessionFramesAreNumberedConsecutively()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("0001", "00000001"), At(0), (0, 1), (Sec, 2));
        await f.Mf4Async(CanEdge("0001", "00000002"), At(5), (0, 3));
        var (frames, _, _) = await Import([await KeyOf(f)], TraceMergeMode.ByTime);
        Assert.Equal(new long[] { 0, 1, 2 }, frames.Select(x => x.Sequence));
    }

    [Fact]
    public async Task TwoAbsoluteSessionsAreAlignedOnTheRecordedClockByTime()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("0001", "00000001"), At(0), (0, 1), (4 * Sec, 2));
        await f.Mf4Async(CanEdge("0002", "00000001"), At(2), (0, 3), (Sec, 4));
        var result = await LogSessionDiscovery.DiscoverAsync(f.Root);
        var keys = result.Sessions.Select(s => s.Key.ToString()).ToList();
        Assert.Equal(2, keys.Count);
        var (frames, import, health) = await Import(keys, TraceMergeMode.ByTime);
        // second session starts 2 s after the first: 3 at 2 s, 4 at 3 s, 2 at 4 s
        Assert.Equal(new uint[] { 1, 3, 4, 2 }, frames.Select(x => x.Identifier));
        Assert.Equal(new[] { 0L, 2 * Sec, 3 * Sec, 4 * Sec }, frames.Select(x => x.TimestampNanoseconds));
        Assert.Equal(2 * Sec, import.SourceIndex.Locate(1).TimeShiftNanoseconds);
        Assert.Contains(health.Snapshot().IssueExamples, i => i.Code == "SESSION_ALIGNED_ON_RECORDED_CLOCK");
        Assert.DoesNotContain(health.Snapshot().IssueExamples, i => i.Code == "SESSION_NOT_ALIGNED_ON_CLOCK");
    }

    [Fact]
    public async Task SessionOrderInTheListDoesNotChangeTheAlignment()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("0001", "00000001"), At(0), (0, 1));
        await f.Mf4Async(CanEdge("0002", "00000001"), At(2), (0, 3));
        var keys = (await LogSessionDiscovery.DiscoverAsync(f.Root)).Sessions.Select(s => s.Key.ToString()).Reverse().ToList();
        var (frames, _, _) = await Import(keys, TraceMergeMode.ByTime);
        Assert.Equal(new[] { 0L, 2 * Sec }, frames.Select(x => x.TimestampNanoseconds));
        Assert.Equal(new uint[] { 1, 3 }, frames.Select(x => x.Identifier));
    }

    [Fact]
    public async Task SeparateChannelsAlsoAlignsAbsoluteSessionsAndOffsetsChannels()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("0001", "00000001"), At(0), (0, 1));
        await f.Mf4Async(CanEdge("0002", "00000001"), At(3), (0, 2));
        var keys = (await LogSessionDiscovery.DiscoverAsync(f.Root)).Sessions.Select(s => s.Key.ToString()).ToList();
        var (frames, _, _) = await Import(keys, TraceMergeMode.SeparateChannels);
        Assert.Equal(new[] { 0L, 3 * Sec }, frames.Select(x => x.TimestampNanoseconds));
        Assert.NotEqual(frames[0].Channel, frames[1].Channel);
    }

    [Fact]
    public async Task SequentialModeChainsSessionsWithoutClockAlignment()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("0001", "00000001"), At(0), (0, 1), (2 * Sec, 2));
        await f.Mf4Async(CanEdge("0002", "00000001"), At(100), (0, 3), (Sec, 4));
        var keys = (await LogSessionDiscovery.DiscoverAsync(f.Root)).Sessions.Select(s => s.Key.ToString()).ToList();
        var (frames, _, health) = await Import(keys, TraceMergeMode.Sequential);
        Assert.Equal(new uint[] { 1, 2, 3, 4 }, frames.Select(x => x.Identifier));
        Assert.Equal(new[] { 0L, 2 * Sec, 2 * Sec, 3 * Sec }, frames.Select(x => x.TimestampNanoseconds));
        Assert.DoesNotContain(health.Snapshot().IssueExamples, i => i.Code.StartsWith("SESSION_ALIGNED", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AbsoluteAndSequentialSessionAreNotAlignedAndAnInformationIssueSaysSo()
    {
        using var abs = new TempLogFolder();
        using var seq = new TempLogFolder();
        await abs.Mf4Async(CanEdge("0001", "00000001"), At(0), (0, 1));
        await seq.Mf4Async("run_1.mf4", null, (0, 2), (Sec, 3));
        var keys = new[] { await KeyOf(abs), await KeyOf(seq) };
        var (frames, import, health) = await Import(keys, TraceMergeMode.ByTime);
        Assert.Equal(3, frames.Count);
        Assert.All(Enumerable.Range(0, 2), i => Assert.Equal(0, import.SourceIndex.Locate(i).TimeShiftNanoseconds));
        var issue = Assert.Single(health.Snapshot().IssueExamples, i => i.Code == "SESSION_NOT_ALIGNED_ON_CLOCK");
        Assert.Equal(TraceImportIssueSeverity.Information, issue.Severity);
    }

    [Fact]
    public async Task AbsoluteSessionAndOrdinaryFileAreNotAligned()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("0001", "00000001"), At(50), (0, 1));
        var plain = f.Asc("plain.asc", (0.0, 7), (1.0, 8));
        var (frames, import, health) = await Import([await KeyOf(f), plain], TraceMergeMode.ByTime);
        Assert.Equal(3, frames.Count);
        Assert.Equal(2, import.Sources.Count);
        Assert.True(import.Sources[0].IsLogSession);
        Assert.False(import.Sources[1].IsLogSession);
        Assert.Contains(health.Snapshot().IssueExamples, i => i.Code == "SESSION_NOT_ALIGNED_ON_CLOCK");
    }

    [Fact]
    public async Task OrdinaryFilesOnlyProduceNoSessionIssues()
    {
        using var f = new TempLogFolder();
        var a = f.Asc("a.asc", (0.0, 1));
        var b = f.Asc("b.asc", (0.5, 2));
        var (_, _, health) = await Import([a, b], TraceMergeMode.ByTime);
        Assert.DoesNotContain(health.Snapshot().IssueExamples, i => i.Code.StartsWith("SESSION_ALIGNED", StringComparison.Ordinal));
        Assert.DoesNotContain(health.Snapshot().IssueExamples, i => i.Code == "SESSION_NOT_ALIGNED_ON_CLOCK");
    }

    [Fact]
    public async Task SingleSessionAloneNeverReportsAlignmentIssues()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("0001", "00000001"), At(0), (0, 1));
        var (_, _, health) = await Import([await KeyOf(f)], TraceMergeMode.ByTime);
        Assert.DoesNotContain(health.Snapshot().IssueExamples, i => i.Code.Contains("ALIGNED", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SequentialSessionCarriesItsMissingTimeWarningIntoTheSessionHealth()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("run_1.mf4", null, (0, 1));
        await f.Mf4Async("run_2.mf4", null, (0, 2));
        var (frames, import, health) = await Import([await KeyOf(f)], TraceMergeMode.ByTime);
        Assert.Equal(2, frames.Count);
        Assert.Equal(LogTimeBasis.Sequential, import.Sources[0].LogSession!.TimeBasis);
        Assert.Contains(health.Snapshot().IssueExamples, i => i.Code == LogSessionSource.SequentialCode);
        Assert.True(health.Snapshot().RequiresReview);
    }

    [Fact]
    public async Task SkippedSplitWarningReachesTheSessionHealth()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("0001", "00000001"), At(0), (0, 1));
        var bad = await f.Mf4Async(CanEdge("0001", "00000002"), At(5), (0, 2));
        var bytes = File.ReadAllBytes(bad);
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(64 + 24), bytes.Length + 1000);
        File.WriteAllBytes(bad, bytes);
        var (frames, _, health) = await Import([await KeyOf(f)], TraceMergeMode.ByTime);
        Assert.Single(frames);
        Assert.Contains(health.Snapshot().IssueExamples, i => i.Code == LogSessionSource.SplitSkippedCode);
    }

    [Fact]
    public async Task MissingSessionFailsWithAClearError()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("0001", "00000001"), At(0), (0, 1));
        var key = await KeyOf(f);
        Directory.Delete(f.PathOf("2F6913DB"), recursive: true);
        var ex = await Assert.ThrowsAnyAsync<IOException>(() => Import([key], TraceMergeMode.ByTime));
        Assert.Contains("no longer exists", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MalformedSessionKeyFails()
    {
        await Assert.ThrowsAsync<FormatException>(() => Import(["rbgsession:nobar"], TraceMergeMode.ByTime));
    }

    [Fact]
    public async Task SessionCoverageUsesTheSessionAsOneSource()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("0001", "00000001"), At(0), (0, 1));
        await f.Mf4Async(CanEdge("0001", "00000002"), At(5), (0, 1));
        await f.Mf4Async(CanEdge("0002", "00000001"), At(30), (0, 2));
        var keys = (await LogSessionDiscovery.DiscoverAsync(f.Root)).Sessions.Select(s => s.Key.ToString()).ToList();
        var (frames, import, _) = await Import(keys, TraceMergeMode.ByTime);
        var report = TraceSourceCoverage.Analyze(frames, import.SourceIndex, TraceMergeMode.ByTime);
        Assert.Equal(2, report.SourcePaths.Count);
        Assert.Equal(2, report.TotalIdentifiers);
        Assert.Equal(2, report.SingleSourceIdentifiers);
    }

    // ---- catalog ----

    [Fact]
    public async Task CatalogRowShowsDeviceStartEndDurationAndFileCount()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("0001", "00000001"), At(0), (0, 1));
        await f.Mf4Async(CanEdge("0001", "00000002"), At(3725), (0, 2));
        var session = Assert.Single((await LogSessionDiscovery.DiscoverAsync(f.Root)).Sessions);
        var row = LogSessionCatalog.Describe(session);
        Assert.Equal("2F6913DB", row.Device);
        Assert.Equal(2, row.FileCount);
        Assert.StartsWith("2024-03-05 10:00:00", row.Start, StringComparison.Ordinal);
        Assert.StartsWith(">= ", row.End, StringComparison.Ordinal);
        Assert.Equal(">= 1h 02m 05s", row.Duration);
        Assert.Equal(session.Key.ToString(), row.KeyText);
        Assert.False(row.HasWarnings);
    }

    [Fact]
    public async Task CatalogRowForSequentialSessionHasUnknownStartAndDurationAndWarning()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("run_1.mf4", null, (0, 1));
        await f.Mf4Async("run_2.mf4", null, (0, 2));
        var row = LogSessionCatalog.Describe(Assert.Single((await LogSessionDiscovery.DiscoverAsync(f.Root)).Sessions));
        Assert.Equal("start unknown", row.Start);
        Assert.Equal("unknown", row.Duration);
        Assert.Equal("-", row.Device);
        Assert.True(row.HasWarnings);
    }

    [Fact]
    public async Task CatalogFromImportedSourceMatchesDiscovery()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("0001", "00000001"), At(0), (0, 1));
        var (_, import, _) = await Import([await KeyOf(f)], TraceMergeMode.ByTime);
        var row = LogSessionCatalog.Describe(import.Sources[0]);
        Assert.NotNull(row);
        Assert.Equal(1, row!.FileCount);
        Assert.Null(LogSessionCatalog.Describe(new TraceSessionSourceSummary("x.asc", 1, 1, 0, false, "ASC")));
    }

    [Theory]
    [InlineData(0.4, "0.4s")]
    [InlineData(59, "59s")]
    [InlineData(61, "1m 01s")]
    [InlineData(3600, "1h 00m 00s")]
    [InlineData(90061, "25h 01m 01s")]
    public void FormatSpanIsCompact(double seconds, string expected) =>
        Assert.Equal(expected, LogSessionCatalog.FormatSpan(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData(10, "10 B")]
    [InlineData(2048, "2 KB")]
    [InlineData(5L * 1024 * 1024, "5 MB")]
    [InlineData(3L * 1024 * 1024 * 1024, "3 GB")]
    public void SizeTextUsesBinaryUnits(long bytes, string expected) =>
        Assert.Equal(expected, LogSessionCatalog.SizeText(bytes));

    [Fact]
    public void FormatSpanClampsNegativeSpansToZero() =>
        Assert.Equal("0s", LogSessionCatalog.FormatSpan(TimeSpan.FromSeconds(-5)));
}
