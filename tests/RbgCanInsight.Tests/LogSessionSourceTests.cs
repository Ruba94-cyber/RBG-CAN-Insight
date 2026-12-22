using System.Buffers.Binary;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using RbgCanInsight.TraceIO.Sessions;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class LogSessionSourceTests
{
    private const long Sec = 1_000_000_000L;
    private static readonly long T0 = SessionTestData.UnixNs(SessionTestData.T0);
    private static long At(double seconds) => T0 + (long)(seconds * Sec);

    private static async Task<LogSession> OnlySession(TempLogFolder f, LogDiscoveryOptions? o = null) =>
        Assert.Single((await LogSessionDiscovery.DiscoverAsync(f.Root, o)).Sessions);

    private static async Task<List<CanFrame>> Read(LogSession s, LogSessionReport? report = null,
        TraceImportHealth? health = null, CancellationToken ct = default)
    {
        var list = new List<CanFrame>();
        await foreach (var frame in LogSessionSource.ReadAsync(s, report: report, diagnostics: health, cancellationToken: ct))
            list.Add(frame);
        return list;
    }

    private static string CanEdge(string split, string session = "0001") => $"2F6913DB/{session}/{split}.MF4";

    private static long[] Times(IEnumerable<CanFrame> frames) => frames.Select(f => f.TimestampNanoseconds).ToArray();
    private static uint[] Ids(IEnumerable<CanFrame> frames) => frames.Select(f => f.Identifier).ToArray();

    // ---- Mdf4Importer shift (D1) ----

    [Fact]
    public async Task Mf4ImporterDefaultBehaviourIgnoresTheHeaderStartTime()
    {
        using var f = new TempLogFolder();
        var path = await f.Mf4Async("a.mf4", At(0), (0, 1), (2 * Sec, 2));
        var frames = await SessionTestData.ReadAllAsync(path);
        Assert.Equal(new[] { 0L, 2 * Sec }, Times(frames));
    }

    [Fact]
    public async Task Mf4ImporterAppliesTheConfiguredShiftToEveryFrame()
    {
        using var f = new TempLogFolder();
        var path = await f.Mf4Async("a.mf4", At(0), (0, 1), (2 * Sec, 2));
        var frames = new List<CanFrame>();
        await foreach (var frame in Mdf4Importer.ReadAsync(path, options: new Mdf4ReadOptions { TimeShiftNanoseconds = 5 * Sec }))
            frames.Add(frame);
        Assert.Equal(new[] { 5 * Sec, 7 * Sec }, Times(frames));
        Assert.Equal(new[] { 1u, 2u }, Ids(frames));
    }

    [Fact]
    public async Task Mf4ImporterShiftKeepsPayloadFlagsAndChannel()
    {
        using var f = new TempLogFolder();
        var path = f.Ensure("fd.mf4");
        var input = new CanFrame(2, 0x18FEF100, Enumerable.Range(0, 12).Select(i => (byte)(i + 1)).ToArray(), Sec,
            CanFrameFlags.Extended | CanFrameFlags.FlexibleDataRate | CanFrameFlags.BitRateSwitch |
            CanFrameFlags.CanFdErrorStateKnown | CanFrameFlags.CanFdErrorPassive);
        await Mdf4Writer.WriteAsync(path, [input]);
        var plain = (await SessionTestData.ReadAllAsync(path)).Single();
        var shifted = new List<CanFrame>();
        await foreach (var frame in Mdf4Importer.ReadAsync(path, options: new Mdf4ReadOptions { TimeShiftNanoseconds = 3 * Sec }))
            shifted.Add(frame);
        var one = shifted.Single();
        Assert.Equal(plain.TimestampNanoseconds + 3 * Sec, one.TimestampNanoseconds);
        Assert.Equal(plain.GetPayload(), one.GetPayload());
        Assert.Equal(plain.Flags, one.Flags);
        Assert.Equal(plain.Channel, one.Channel);
        Assert.Equal(plain.Identifier, one.Identifier);
    }

    [Fact]
    public void ShiftHelperPreservesRemoteAndErrorFramesAndDeclaredLength()
    {
        var remote = new CanFrame(1, 0x123, [], 100, CanFrameFlags.Remote, sequence: 7, declaredDataLength: 4);
        var shifted = CanFrameTime.Shifted(remote, 50);
        Assert.Equal(150, shifted.TimestampNanoseconds);
        Assert.Equal(4, shifted.DeclaredDataLength);
        Assert.Equal(7, shifted.Sequence);
        Assert.True(shifted.Flags.HasFlag(CanFrameFlags.Remote));
        var error = new CanFrame(0, 0x1, [1, 2], 10, CanFrameFlags.Error | CanFrameFlags.Transmit);
        Assert.Equal(error.Flags, CanFrameTime.Shifted(error, 1).Flags);
        Assert.Equal(error, CanFrameTime.Shifted(error, 0));
    }

    [Fact]
    public void ShiftHelperThrowsOnOverflow()
    {
        var frame = new CanFrame(0, 1, [1], long.MaxValue - 1);
        Assert.Throws<OverflowException>(() => CanFrameTime.Shifted(frame, 10));
    }

    // ---- disposal of open splits ----

    private static bool IsReleased(string path)
    {
        try { using var _ = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return true; }
        catch (IOException) { return false; }
    }

    private static async Task<(string A, string B, LogSession Session)> OverlappingPair(TempLogFolder f)
    {
        var a = await f.Mf4Async(CanEdge("00000001"), At(0), (0, 1), (2 * Sec, 2), (4 * Sec, 3));
        var b = await f.Mf4Async(CanEdge("00000002"), At(1), (0, 10), (2 * Sec, 11), (4 * Sec, 12));
        return (a, b, await OnlySession(f));
    }

    [Fact]
    public async Task BreakingOutEarlyReleasesEveryOpenSplit()
    {
        using var f = new TempLogFolder();
        var (a, b, session) = await OverlappingPair(f);
        await foreach (var _ in LogSessionSource.ReadAsync(session))
            break;
        Assert.True(IsReleased(a));
        Assert.True(IsReleased(b));
    }

    [Fact]
    public async Task AConsumerFailureReleasesEveryOpenSplit()
    {
        using var f = new TempLogFolder();
        var (a, b, session) = await OverlappingPair(f);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            var n = 0;
            await foreach (var _ in LogSessionSource.ReadAsync(session))
                if (++n == 2) throw new InvalidOperationException("consumer failed");
        });
        Assert.True(IsReleased(a));
        Assert.True(IsReleased(b));
    }

    [Fact]
    public async Task CancellationReleasesEveryOpenSplit()
    {
        using var f = new TempLogFolder();
        var (a, b, session) = await OverlappingPair(f);
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in LogSessionSource.ReadAsync(session, cancellationToken: cts.Token))
                cts.Cancel();
        });
        Assert.True(IsReleased(a));
        Assert.True(IsReleased(b));
    }

    // ---- absolute merge ----

    [Fact]
    public async Task SplitsAreShiftedBySessionOffsetAndStartAtZero()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("00000001"), At(100), (0, 1), (1 * Sec, 2), (2 * Sec, 3));
        await f.Mf4Async(CanEdge("00000002"), At(110), (0, 4), (1 * Sec, 5));
        var frames = await Read(await OnlySession(f));
        Assert.Equal(new[] { 0L, 1 * Sec, 2 * Sec, 10 * Sec, 11 * Sec }, Times(frames));
        Assert.Equal(new uint[] { 1, 2, 3, 4, 5 }, Ids(frames));
        Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, frames.Select(x => x.Sequence).ToArray());
    }

    [Fact]
    public async Task OverlappingSplitsInterleaveByTimestamp()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("00000001"), At(0), (0, 1), (2 * Sec, 2), (4 * Sec, 3));
        await f.Mf4Async(CanEdge("00000002"), At(1), (0, 10), (2 * Sec, 11), (4 * Sec, 12));
        var frames = await Read(await OnlySession(f));
        Assert.Equal(new[] { 0L, 1 * Sec, 2 * Sec, 3 * Sec, 4 * Sec, 5 * Sec }, Times(frames));
        Assert.Equal(new uint[] { 1, 10, 2, 11, 3, 12 }, Ids(frames));
    }

    [Fact]
    public async Task EqualTimestampsKeepSplitOrder()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("00000001"), At(0), (1 * Sec, 1));
        await f.Mf4Async(CanEdge("00000002"), At(1), (0, 2));
        var frames = await Read(await OnlySession(f));
        Assert.Equal(new[] { 1 * Sec, 1 * Sec }, Times(frames));
        Assert.Equal(new uint[] { 1, 2 }, Ids(frames));
    }

    [Fact]
    public async Task SplitsAreMergedByTimeEvenWhenFileNamesAreInReverseTimeOrder()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("00000001"), At(50), (0, 9));
        await f.Mf4Async(CanEdge("00000002"), At(0), (0, 8));
        var session = await OnlySession(f);
        var frames = await Read(session);
        Assert.Equal(new uint[] { 8, 9 }, Ids(frames));
        Assert.Equal(new[] { 0L, 50 * Sec }, Times(frames));
    }

    [Fact]
    public async Task SessionTimelineStartsAtZeroEvenWhenTheFirstSplitHasAnOffsetClock()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("a.mf4", At(1_000_000), (0, 1));
        var frames = await Read(await OnlySession(f));
        Assert.Equal(0, frames.Single().TimestampNanoseconds);
    }

    [Fact]
    public async Task SingleSplitSessionEqualsADirectImport()
    {
        using var f = new TempLogFolder();
        var path = await f.Mf4Async("a.mf4", At(5), (0, 1), (Sec / 2, 2), (Sec, 3));
        var direct = await SessionTestData.ReadAllAsync(path);
        var viaSession = await Read(await OnlySession(f));
        Assert.Equal(direct.Select(x => (x.Identifier, x.TimestampNanoseconds, x.Sequence)),
            viaSession.Select(x => (x.Identifier, x.TimestampNanoseconds, x.Sequence)));
    }

    [Fact]
    public async Task SplitsAreOpenedLazilyForNonOverlappingSessions()
    {
        using var f = new TempLogFolder();
        for (var i = 0; i < 60; i++)
            await f.Mf4Async(CanEdge($"{i + 1:X8}"), At(i * 10), (0, (uint)i + 1), (5 * Sec, (uint)i + 1000));
        var session = await OnlySession(f);
        var report = new LogSessionReport();
        var frames = await Read(session, report);
        Assert.Equal(120, frames.Count);
        Assert.Equal(1, report.MaxConcurrentSplits);
        Assert.Equal(60, report.SplitsRead);
        Assert.Equal(0, report.SplitsSkipped);
        Assert.Equal(frames.Select(x => x.TimestampNanoseconds).OrderBy(x => x), frames.Select(x => x.TimestampNanoseconds));
    }

    [Fact]
    public async Task OverlappingSplitsAreOpenedTogether()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("00000001"), At(0), (0, 1), (10 * Sec, 2));
        await f.Mf4Async(CanEdge("00000002"), At(1), (0, 3), (3 * Sec, 4));
        await f.Mf4Async(CanEdge("00000003"), At(2), (0, 5), (3 * Sec, 6));
        var report = new LogSessionReport();
        var frames = await Read(await OnlySession(f), report);
        Assert.Equal(6, frames.Count);
        Assert.Equal(3, report.MaxConcurrentSplits);
    }

    [Fact]
    public async Task RandomOverlappingSplitsMatchAGlobalStableSort()
    {
        for (var seed = 1; seed <= 6; seed++)
        {
            using var f = new TempLogFolder();
            var rng = new Random(seed);
            var expected = new List<(long Ts, int Split, int Order, uint Id)>();
            var count = rng.Next(2, 8);
            var starts = Enumerable.Range(0, count).Select(_ => rng.Next(0, 20)).OrderBy(x => x).ToArray();
            for (var s = 0; s < count; s++)
            {
                var n = rng.Next(1, 30);
                var ts = 0L;
                var frames = new List<(long, uint)>();
                for (var k = 0; k < n; k++)
                {
                    ts += rng.Next(0, 4) * (Sec / 2);
                    var id = (uint)(s * 100 + k);
                    frames.Add((ts, id));
                    expected.Add((ts + starts[s] * Sec, s, k, id));
                }

                await f.Mf4Async(CanEdge($"{s + 1:X8}"), At(starts[s]), frames.ToArray());
            }

            var actual = await Read(await OnlySession(f));
            var sorted = expected.OrderBy(x => x.Ts).ThenBy(x => x.Split).ThenBy(x => x.Order).ToList();
            var offset = starts[0] * Sec; // timeline starts at the earliest split
            Assert.Equal(sorted.Select(x => (x.Ts - offset, x.Id)), actual.Select(x => (x.TimestampNanoseconds, x.Identifier)));
        }
    }

    [Fact]
    public async Task SplitWithoutFramesIsReadAndContributesNothing()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("00000001"), At(0), (0, 1));
        await f.Mf4Async(CanEdge("00000002"), At(5)); // zero frames
        var report = new LogSessionReport();
        var frames = await Read(await OnlySession(f), report);
        Assert.Single(frames);
        Assert.Equal(2, report.SplitsRead);
    }

    [Fact]
    public async Task BlfSplitsAreAlignedOnTheirHeaderStartTimes()
    {
        using var f = new TempLogFolder();
        var t = SessionTestData.T0;
        f.Blf("rec_1.blf", t, t.AddSeconds(5), (0, 1), (2 * Sec, 2));
        f.Blf("rec_2.blf", t.AddSeconds(30), t.AddSeconds(40), (0, 3), (1 * Sec, 4));
        var session = await OnlySession(f);
        Assert.Equal(LogTimeBasis.Absolute, session.TimeBasis);
        var frames = await Read(session);
        Assert.Equal(new[] { 0L, 2 * Sec, 30 * Sec, 31 * Sec }, Times(frames));
        Assert.Equal(new uint[] { 1, 2, 3, 4 }, Ids(frames));
    }

    [Fact]
    public async Task ManuallyOrderedFilesAreStillMergedByOffset()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("00000001"), At(0), (0, 1));
        await f.Mf4Async(CanEdge("00000002"), At(10), (0, 2));
        var session = await OnlySession(f);
        var reversed = session with { Files = session.Files.Reverse().ToList() };
        Assert.Equal(new uint[] { 1, 2 }, Ids(await Read(reversed)));
    }

    // ---- sequential fallback (F2.4) ----

    [Fact]
    public async Task SessionWithoutAbsoluteTimeChainsFilesInNaturalOrderWithAWarning()
    {
        using var f = new TempLogFolder();
        f.Asc("drive_10.asc", (0.0, 0x30), (1.0, 0x31));
        f.Asc("drive_2.asc", (0.0, 0x20), (2.0, 0x21));
        f.Asc("drive_1.asc", (0.0, 0x10), (1.5, 0x11));
        var session = await OnlySession(f);
        var report = new LogSessionReport();
        var health = new TraceImportHealth();
        var frames = await Read(session, report, health);
        Assert.Equal(new uint[] { 0x10, 0x11, 0x20, 0x21, 0x30, 0x31 }, Ids(frames));
        Assert.Equal(new[] { 0L, 1_500_000_000, 1_500_000_000, 3_500_000_000, 3_500_000_000, 4_500_000_000 }, Times(frames));
        Assert.Equal(LogTimeBasis.Sequential, report.TimeBasis);
        Assert.Contains(report.Warnings, w => w.Code == LogSessionSource.SequentialCode);
        Assert.Contains(health.Snapshot().IssueExamples, i => i.Code == LogSessionSource.SequentialCode);
        Assert.True(health.Snapshot().RequiresReview);
        Assert.Equal(1, report.MaxConcurrentSplits);
    }

    [Fact]
    public async Task SequentialTimelineIsMonotonic()
    {
        using var f = new TempLogFolder();
        for (var i = 1; i <= 5; i++) f.Asc($"t_{i}.asc", (0.0, 1), (0.5 * i, 2), (1.0 * i, 3));
        var frames = await Read(await OnlySession(f));
        Assert.Equal(15, frames.Count);
        Assert.Equal(frames.Select(x => x.TimestampNanoseconds).OrderBy(x => x), frames.Select(x => x.TimestampNanoseconds));
    }

    [Fact]
    public async Task Mf4SequentialSessionChainsSplitsWithoutAbsoluteTime()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("run_1.mf4", null, (0, 1), (2 * Sec, 2));
        await f.Mf4Async("run_2.mf4", null, (0, 3), (1 * Sec, 4));
        var session = await OnlySession(f);
        Assert.Equal(LogTimeBasis.Sequential, session.TimeBasis);
        var frames = await Read(session);
        Assert.Equal(new[] { 0L, 2 * Sec, 2 * Sec, 3 * Sec }, Times(frames));
        Assert.Equal(new uint[] { 1, 2, 3, 4 }, Ids(frames));
    }

    [Fact]
    public async Task MixedAbsoluteAndMissingTimeFallsBackToSequentialForTheWholeCanEdgeSession()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("00000001"), At(0), (0, 1));
        await f.Mf4Async(CanEdge("00000002"), null, (0, 2));
        var session = await OnlySession(f);
        var report = new LogSessionReport();
        var frames = await Read(session, report);
        Assert.Equal(LogTimeBasis.Sequential, report.TimeBasis);
        Assert.Equal(new uint[] { 1, 2 }, Ids(frames));
    }

    // ---- corrupt splits (D6) ----

    private static void BreakDataGroupLink(string path)
    {
        var bytes = File.ReadAllBytes(path);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(64 + 24), bytes.Length + 1000); // hd dg_first beyond EOF
        File.WriteAllBytes(path, bytes);
    }

    [Fact]
    public async Task CorruptSplitIsSkippedWithAWarningWhenAnotherSucceeds()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("00000001"), At(0), (0, 1));
        var bad = await f.Mf4Async(CanEdge("00000002"), At(10), (0, 2));
        await f.Mf4Async(CanEdge("00000003"), At(20), (0, 3));
        BreakDataGroupLink(bad);
        var session = await OnlySession(f);
        Assert.Equal(3, session.FileCount); // header probe still fine; the failure surfaces at import
        var report = new LogSessionReport();
        var health = new TraceImportHealth();
        var frames = await Read(session, report, health);
        Assert.Equal(new uint[] { 1, 3 }, Ids(frames));
        Assert.Equal(new[] { 0L, 20 * Sec }, Times(frames));
        Assert.Equal(1, report.SplitsSkipped);
        Assert.Equal(2, report.SplitsRead);
        var warning = Assert.Single(report.Warnings, w => w.Code == LogSessionSource.SplitSkippedCode);
        Assert.Contains("00000002.MF4", warning.Message);
        Assert.Equal(CanEdge("00000002"), warning.File);
        var snapshot = health.Snapshot();
        Assert.True(snapshot.Completed);
        Assert.True(snapshot.RequiresReview);
        Assert.Contains(snapshot.IssueExamples, i => i.Code == LogSessionSource.SplitSkippedCode);
    }

    [Fact]
    public async Task CorruptFirstSplitDoesNotShiftTheRemainingTimeline()
    {
        using var f = new TempLogFolder();
        var bad = await f.Mf4Async(CanEdge("00000001"), At(0), (0, 1));
        await f.Mf4Async(CanEdge("00000002"), At(10), (0, 2));
        BreakDataGroupLink(bad);
        var frames = await Read(await OnlySession(f));
        // The timeline keeps the session origin (the skipped split's start), so later splits keep their position.
        Assert.Equal(new[] { 10 * Sec }, Times(frames));
    }

    [Fact]
    public async Task SplitDeletedAfterDiscoveryIsSkipped()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("00000001"), At(0), (0, 1));
        var gone = await f.Mf4Async(CanEdge("00000002"), At(10), (0, 2));
        var session = await OnlySession(f);
        File.Delete(gone);
        var report = new LogSessionReport();
        var frames = await Read(session, report);
        Assert.Equal(new uint[] { 1 }, Ids(frames));
        Assert.Equal(1, report.SplitsSkipped);
    }

    [Fact]
    public async Task AllSplitsCorruptThrowsAndMarksTheHealthAsFailed()
    {
        using var f = new TempLogFolder();
        var a = await f.Mf4Async(CanEdge("00000001"), At(0), (0, 1));
        var b = await f.Mf4Async(CanEdge("00000002"), At(10), (0, 2));
        BreakDataGroupLink(a); BreakDataGroupLink(b);
        var session = await OnlySession(f);
        var health = new TraceImportHealth();
        var report = new LogSessionReport();
        var ex = await Assert.ThrowsAsync<LogSessionImportException>(() => Read(session, report, health));
        Assert.Contains("None of the 2 split file(s)", ex.Message);
        Assert.NotNull(ex.InnerException);
        Assert.Equal(2, report.SplitsSkipped);
        Assert.False(health.Snapshot().Completed);
        Assert.NotNull(health.Snapshot().FailureMessage);
    }

    [Fact]
    public async Task SingleCorruptFileSessionThrows()
    {
        using var f = new TempLogFolder();
        var a = await f.Mf4Async("only.mf4", At(0), (0, 1));
        BreakDataGroupLink(a);
        await Assert.ThrowsAsync<LogSessionImportException>(async () => await Read(await OnlySession(f)));
    }

    [Fact]
    public async Task CorruptSequentialSplitIsSkippedToo()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("run_1.mf4", null, (0, 1));
        var bad = await f.Mf4Async("run_2.mf4", null, (0, 2));
        await f.Mf4Async("run_3.mf4", null, (0, 3));
        BreakDataGroupLink(bad);
        var report = new LogSessionReport();
        var frames = await Read(await OnlySession(f), report);
        Assert.Equal(new uint[] { 1, 3 }, Ids(frames));
        Assert.Equal(1, report.SplitsSkipped);
    }

    // ---- misc ----

    [Fact]
    public async Task EmptySessionIsRejected()
    {
        var session = new LogSession(new LogSessionKey("r", "i"), LogSessionKind.Generic, "x", null, LogFormat.Mf4, [],
            LogTimeBasis.Sequential, null, null, false, []);
        await Assert.ThrowsAsync<ArgumentException>(() => Read(session));
    }

    [Fact]
    public async Task NullSessionIsRejected()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(async () =>
        {
            await foreach (var _ in LogSessionSource.ReadAsync(null!)) { }
        });
    }

    [Fact]
    public async Task CancellationStopsTheRead()
    {
        using var f = new TempLogFolder();
        for (var i = 0; i < 5; i++)
            await f.Mf4Async(CanEdge($"{i + 1:X8}"), At(i * 10), (0, 1), (Sec, 2));
        var session = await OnlySession(f);
        using var cts = new CancellationTokenSource();
        var count = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in LogSessionSource.ReadAsync(session, cancellationToken: cts.Token))
            {
                if (++count == 3) cts.Cancel();
            }
        });
        Assert.Equal(3, count);
    }

    [Fact]
    public async Task ReadAllAsyncReturnsFramesAndHealth()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("00000001"), At(0), (0, 1), (Sec, 2));
        await f.Mf4Async(CanEdge("00000002"), At(5), (0, 3));
        var result = await LogSessionSource.ReadAllAsync(await OnlySession(f));
        Assert.Equal(3, result.CanFrames.Count);
        Assert.True(result.Health.Completed);
        Assert.Equal(3, result.Health.Frames);
        Assert.False(result.Health.RequiresReview);
    }

    [Fact]
    public async Task CleanAbsoluteSessionRaisesNoWarnings()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async(CanEdge("00000001"), At(0), (0, 1));
        await f.Mf4Async(CanEdge("00000002"), At(5), (0, 2));
        var report = new LogSessionReport();
        await Read(await OnlySession(f), report);
        Assert.Empty(report.Warnings);
        Assert.Equal(2, report.Frames);
        Assert.Equal(LogTimeBasis.Absolute, report.TimeBasis);
    }

    [Fact]
    public async Task EndToEndNestedCanEdgeFolderMergesInOrder()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("card/2F6913DB/0001/00000001.MF4", At(0), (0, 1), (Sec, 2));
        await f.Mf4Async("card/2F6913DB/0001/00000002.MF4", At(2), (0, 3), (Sec, 4));
        await f.Mf4Async("card/2F6913DB/0001/00000003.MF4", At(4), (0, 5));
        await f.Mf4Async("card/2F6913DB/0002/00000001.MF4", At(100_000), (0, 99));
        var discovery = await LogSessionDiscovery.DiscoverAsync(f.Root);
        Assert.Equal(2, discovery.Sessions.Count);
        var frames = await Read(discovery.Sessions[0]);
        Assert.Equal(new uint[] { 1, 2, 3, 4, 5 }, Ids(frames));
        Assert.Equal(new[] { 0L, 1 * Sec, 2 * Sec, 3 * Sec, 4 * Sec }, Times(frames));
        var second = await Read(discovery.Sessions[1]);
        Assert.Equal(0, second.Single().TimestampNanoseconds);
    }
}
