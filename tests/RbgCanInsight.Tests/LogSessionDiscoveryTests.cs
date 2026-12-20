using RbgCanInsight.TraceIO.Sessions;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class LogSessionKeyTests
{
    [Fact]
    public void KeyRoundTripsIncludingSeparatorAndPercent()
    {
        var key = new LogSessionKey("/data/a|b%c/logs", "dev/0001|x%y");
        var text = key.ToString();
        Assert.StartsWith("rbgsession:", text);
        Assert.Equal(1, text.Count(c => c == '|'));
        Assert.True(LogSessionKey.TryParse(text, out var parsed));
        Assert.Equal(key, parsed);
    }

    [Fact]
    public void KeyIsRecognisedByPrefix()
    {
        Assert.True(LogSessionKey.IsSessionKey("rbgsession:x|y"));
        Assert.False(LogSessionKey.IsSessionKey("C:\\logs\\a.mf4"));
        Assert.False(LogSessionKey.IsSessionKey(null));
        Assert.False(LogSessionKey.IsSessionKey("RBGSESSION:x|y"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("rbgsession:")]
    [InlineData("rbgsession:rootonly")]
    [InlineData("rbgsession:|id")]
    [InlineData("rbgsession:root|")]
    [InlineData("rbgsession:a|b|c")]
    [InlineData("rbgsession:ro%ot|id")]
    [InlineData("rbgsession:root|id%")]
    [InlineData("rbgsession:root|id%2")]
    [InlineData("rbgsession:root|id%ZZ")]
    [InlineData("/plain/path.mf4")]
    public void MalformedKeysDoNotParse(string? text)
    {
        Assert.False(LogSessionKey.TryParse(text, out _));
    }

    [Fact]
    public void ParseThrowsOnMalformedKey() =>
        Assert.Throws<FormatException>(() => LogSessionKey.Parse("nope"));

    [Fact]
    public void KeysAreValueComparable()
    {
        Assert.Equal(new LogSessionKey("r", "i"), new LogSessionKey("r", "i"));
        Assert.NotEqual(new LogSessionKey("r", "i"), new LogSessionKey("r", "j"));
    }
}

public sealed class NaturalStringComparerTests
{
    private static string[] Sort(params string[] items) =>
        items.OrderBy(i => i, NaturalStringComparer.Instance).ToArray();

    [Fact]
    public void NumericRunsSortByValue() =>
        Assert.Equal(new[] { "log_1", "log_2", "log_10", "log_100" }, Sort("log_10", "log_2", "log_100", "log_1"));

    [Fact]
    public void IsCaseInsensitive() =>
        Assert.Equal(new[] { "a1", "B1", "c1" }, Sort("c1", "B1", "a1"));

    [Fact]
    public void ZeroPaddingDoesNotChangeNumericOrder() =>
        Assert.Equal(new[] { "x_001", "x_02", "x_3", "x_010" }, Sort("x_3", "x_010", "x_001", "x_02"));

    [Fact]
    public void HandlesVeryLongDigitRunsWithoutOverflow() =>
        Assert.Equal(new[] { "f" + new string('9', 40), "f1" + new string('0', 40) },
            Sort("f1" + new string('0', 40), "f" + new string('9', 40)));

    [Fact]
    public void ShorterPrefixSortsFirst() =>
        Assert.Equal(new[] { "log", "log1", "log_a" }, Sort("log_a", "log1", "log"));

    [Fact]
    public void NullAndSameReferenceAreHandled()
    {
        Assert.Equal(0, NaturalStringComparer.Instance.Compare(null, null));
        Assert.True(NaturalStringComparer.Instance.Compare(null, "a") < 0);
        Assert.True(NaturalStringComparer.Instance.Compare("a", null) > 0);
        Assert.Equal(0, NaturalStringComparer.Instance.Compare("same", "same"));
    }

    [Fact]
    public void OrderIsAntisymmetricAndTotalForEquivalentStrings()
    {
        var a = "File01";
        var b = "file01";
        var ab = NaturalStringComparer.Instance.Compare(a, b);
        var ba = NaturalStringComparer.Instance.Compare(b, a);
        Assert.Equal(Math.Sign(ab), -Math.Sign(ba));
    }
}

public sealed class LogSessionDiscoveryTests
{
    private static readonly long T0 = SessionTestData.UnixNs(SessionTestData.T0);
    private static long At(double minutes) => T0 + (long)(minutes * 60_000_000_000L);

    private static Task<LogDiscoveryResult> Discover(TempLogFolder f, LogDiscoveryOptions? o = null) =>
        LogSessionDiscovery.DiscoverAsync(f.Root, o);

    // ---- CANedge ----

    [Fact]
    public async Task CanEdgeStructureYieldsOneSessionPerSessionFolder()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("2F6913DB/0001/00000001.MF4", At(0), (0, 1));
        await f.Mf4Async("2F6913DB/0001/00000002.MF4", At(10), (0, 1));
        await f.Mf4Async("2F6913DB/0002/00000001.MF4", At(600), (0, 1));
        var result = await Discover(f);
        Assert.Equal(2, result.Sessions.Count);
        var s1 = result.Sessions[0];
        Assert.Equal(LogSessionKind.CanEdge, s1.Kind);
        Assert.Equal("2F6913DB", s1.DeviceId);
        Assert.Equal("2F6913DB / 0001", s1.DisplayName);
        Assert.Equal(2, s1.FileCount);
        Assert.Equal(LogTimeBasis.Absolute, s1.TimeBasis);
        Assert.Equal(At(0), s1.StartUnixNanoseconds);
        Assert.Equal(1, result.Sessions[1].FileCount);
        Assert.Equal("2F6913DB/0002", result.Sessions[1].Key.Id);
        Assert.Equal(result.Root, s1.Key.Root);
    }

    [Fact]
    public async Task CanEdgeMultipleDevicesAreSeparateSessions()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("AAAAAAAA/0001/00000001.MF4", At(0), (0, 1));
        await f.Mf4Async("BBBBBBBB/0001/00000001.MF4", At(1), (0, 1));
        var result = await Discover(f);
        Assert.Equal(new[] { "AAAAAAAA", "BBBBBBBB" }, result.Sessions.Select(s => s.DeviceId).ToArray());
    }

    [Fact]
    public async Task CanEdgeSplitsAreOrderedByHexNameAndMergedEvenWithoutGapRules()
    {
        using var f = new TempLogFolder();
        // Starts days apart: generic rules would split them; the CANedge session folder keeps them together.
        await f.Mf4Async("2F6913DB/0001/0000000A.MF4", At(3 * 24 * 60), (0, 1));
        await f.Mf4Async("2F6913DB/0001/00000009.MF4", At(2 * 24 * 60), (0, 1));
        await f.Mf4Async("2F6913DB/0001/00000001.MF4", At(0), (0, 1));
        var session = Assert.Single((await Discover(f)).Sessions);
        Assert.Equal(3, session.FileCount);
        Assert.Equal(new[] { "00000001.MF4", "00000009.MF4", "0000000A.MF4" }, session.Files.Select(x => x.Name).ToArray());
        Assert.Empty(session.Warnings);
    }

    [Fact]
    public async Task CanEdgeNameOrderDisagreeingWithTimeOrderWarnsAndUsesTime()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("2F6913DB/0001/00000001.MF4", At(20), (0, 1));
        await f.Mf4Async("2F6913DB/0001/00000002.MF4", At(0), (0, 1));
        var session = Assert.Single((await Discover(f)).Sessions);
        Assert.Equal("00000002.MF4", session.Files[0].Name);
        Assert.Contains(session.Warnings, w => w.Contains("different order"));
    }

    [Fact]
    public async Task CanEdgeEndIsALowerBoundForMf4()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("2F6913DB/0001/00000001.MF4", At(0), (0, 1));
        await f.Mf4Async("2F6913DB/0001/00000002.MF4", At(30), (0, 1));
        var session = Assert.Single((await Discover(f)).Sessions);
        Assert.True(session.EndIsLowerBound);
        Assert.Equal(At(30), session.EndUnixNanoseconds);
        Assert.StartsWith(">= ", session.EndText);
        Assert.Equal(TimeSpan.FromMinutes(30), session.Duration);
        Assert.Equal("2024-03-05 10:00:00 UTC", session.StartText);
    }

    [Fact]
    public async Task CanEdgeWithOneSplitWithoutAbsoluteTimeIsSequentialWithWarning()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("2F6913DB/0001/00000001.MF4", At(0), (0, 1));
        await f.Mf4Async("2F6913DB/0001/00000002.MF4", null, (0, 1));
        var session = Assert.Single((await Discover(f)).Sessions);
        Assert.Equal(LogTimeBasis.Sequential, session.TimeBasis);
        Assert.Null(session.StartUnixNanoseconds);
        Assert.Contains(session.Warnings, w => w.Contains("no absolute time"));
        Assert.Equal("start unknown", session.StartText);
        Assert.Equal("end unknown", session.EndText);
        Assert.Null(session.Duration);
    }

    [Fact]
    public async Task CanEdgeSessionFolderChosenDirectlyIsStillRecognised()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("2F6913DB/0001/00000001.MF4", At(0), (0, 1));
        await f.Mf4Async("2F6913DB/0001/00000002.MF4", At(5), (0, 1));
        var result = await LogSessionDiscovery.DiscoverAsync(f.PathOf("2F6913DB/0001"));
        var s = Assert.Single(result.Sessions);
        Assert.Equal(LogSessionKind.CanEdge, s.Kind);
        Assert.Equal("2F6913DB", s.DeviceId);
        Assert.Equal("0001", s.Key.Id);
        Assert.Equal(2, s.FileCount);
    }

    [Fact]
    public async Task CanEdgeDeviceFolderChosenDirectlyIsStillRecognised()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("2F6913DB/0001/00000001.MF4", At(0), (0, 1));
        await f.Mf4Async("2F6913DB/0002/00000001.MF4", At(500), (0, 1));
        var result = await LogSessionDiscovery.DiscoverAsync(f.PathOf("2F6913DB"));
        Assert.Equal(2, result.Sessions.Count);
        Assert.All(result.Sessions, s => Assert.Equal(LogSessionKind.CanEdge, s.Kind));
        Assert.Equal(new[] { "0001", "0002" }, result.Sessions.Select(s => s.Key.Id).ToArray());
    }

    [Fact]
    public async Task CanEdgeNamingIsCaseInsensitiveForExtensionAndHex()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("2f6913db/0001/0000000a.mf4", At(0), (0, 1));
        var s = Assert.Single((await Discover(f)).Sessions);
        Assert.Equal(LogSessionKind.CanEdge, s.Kind);
    }

    [Fact]
    public async Task NonCanEdgeNamesFallBackToGenericRules()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("car/day1/trip.mf4", At(0), (0, 1));
        var s = Assert.Single((await Discover(f)).Sessions);
        Assert.Equal(LogSessionKind.Generic, s.Kind);
        Assert.Null(s.DeviceId);
    }

    [Fact]
    public async Task CompressedCanEdgeFilesAreReportedAsSkipped()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("2F6913DB/0001/00000001.MF4", At(0), (0, 1));
        f.Text("2F6913DB/0001/00000002.MFC", "x");
        f.Text("2F6913DB/0001/00000003.MFE", "x");
        var result = await Discover(f);
        Assert.Single(result.Sessions);
        Assert.Equal(2, result.Skipped.Count);
        Assert.All(result.Skipped, s => Assert.Contains("not supported", s.Reason));
    }

    // ---- generic: absolute time ----

    [Fact]
    public async Task GenericTimedFilesWithinTheGapJoinOneSession()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("a.mf4", At(0), (0, 1));
        await f.Mf4Async("b.mf4", At(100), (0, 1));
        await f.Mf4Async("c.mf4", At(219), (0, 1)); // 119 min after b
        var s = Assert.Single((await Discover(f)).Sessions);
        Assert.Equal(3, s.FileCount);
        Assert.Equal(LogTimeBasis.Absolute, s.TimeBasis);
    }

    [Fact]
    public async Task GenericTimedFilesBeyondTheGapSplitIntoSessions()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("a.mf4", At(0), (0, 1));
        await f.Mf4Async("b.mf4", At(121), (0, 1));
        var result = await Discover(f);
        Assert.Equal(2, result.Sessions.Count);
    }

    [Fact]
    public async Task GenericGapBoundaryIsInclusive()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("a.mf4", At(0), (0, 1));
        await f.Mf4Async("b.mf4", At(120), (0, 1));
        Assert.Single((await Discover(f)).Sessions);
    }

    [Fact]
    public async Task GenericGapIsConfigurable()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("a.mf4", At(0), (0, 1));
        await f.Mf4Async("b.mf4", At(10), (0, 1));
        var tight = new LogDiscoveryOptions { MaxSplitStartGap = TimeSpan.FromMinutes(5) };
        Assert.Equal(2, (await Discover(f, tight)).Sessions.Count);
    }

    [Fact]
    public async Task GenericLongBlfJoinsALaterFileThatStartsBeforeItsEnd()
    {
        using var f = new TempLogFolder();
        var t = SessionTestData.T0;
        f.Blf("long.blf", t, t.AddHours(10), (0, 1));
        f.Blf("late.blf", t.AddHours(5), t.AddHours(6), (0, 1)); // 5 h later but inside the first recording
        var s = Assert.Single((await Discover(f)).Sessions);
        Assert.Equal(2, s.FileCount);
        Assert.False(s.EndIsLowerBound);
        Assert.Equal(SessionTestData.UnixNs(t.AddHours(10)), s.EndUnixNanoseconds);
    }

    [Fact]
    public async Task GenericFileStartingWithinToleranceAfterPreviousEndJoins()
    {
        using var f = new TempLogFolder();
        var t = SessionTestData.T0;
        f.Blf("a.blf", t, t.AddHours(3), (0, 1));
        f.Blf("b.blf", t.AddHours(3).AddSeconds(59), t.AddHours(4), (0, 1));
        Assert.Single((await Discover(f)).Sessions);
    }

    [Fact]
    public async Task GenericFileStartingBeyondToleranceAfterPreviousEndStartsANewSession()
    {
        using var f = new TempLogFolder();
        var t = SessionTestData.T0;
        f.Blf("a.blf", t, t.AddHours(3), (0, 1));
        f.Blf("b.blf", t.AddHours(3).AddSeconds(61), t.AddHours(4), (0, 1));
        Assert.Equal(2, (await Discover(f)).Sessions.Count);
    }

    [Fact]
    public async Task GenericOverlapToleranceIsConfigurable()
    {
        using var f = new TempLogFolder();
        var t = SessionTestData.T0;
        f.Blf("a.blf", t, t.AddHours(3), (0, 1));
        f.Blf("b.blf", t.AddHours(3).AddMinutes(10), t.AddHours(4), (0, 1));
        Assert.Equal(2, (await Discover(f)).Sessions.Count);
        var wide = new LogDiscoveryOptions { OverlapTolerance = TimeSpan.FromMinutes(15) };
        Assert.Single((await Discover(f, wide)).Sessions);
    }

    [Fact]
    public async Task GenericTimedFilesSortByTimeNotByName()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("z_first.mf4", At(0), (0, 1));
        await f.Mf4Async("a_second.mf4", At(10), (0, 1));
        var s = Assert.Single((await Discover(f)).Sessions);
        Assert.Equal(new[] { "z_first.mf4", "a_second.mf4" }, s.Files.Select(x => x.Name).ToArray());
    }

    [Fact]
    public async Task GenericSameStartTimesTieBreakByNaturalName()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("t_10.mf4", At(0), (0, 1));
        await f.Mf4Async("t_2.mf4", At(0), (0, 1));
        var s = Assert.Single((await Discover(f)).Sessions);
        Assert.Equal(new[] { "t_2.mf4", "t_10.mf4" }, s.Files.Select(x => x.Name).ToArray());
    }

    [Fact]
    public async Task GenericDifferentFoldersNeverShareASession()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("car1/a.mf4", At(0), (0, 1));
        await f.Mf4Async("car2/a.mf4", At(1), (0, 1));
        Assert.Equal(2, (await Discover(f)).Sessions.Count);
    }

    [Fact]
    public async Task GenericDifferentFormatsInOneFolderNeverShareASession()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("a.mf4", At(0), (0, 1));
        f.Blf("a.blf", SessionTestData.T0, null, (0, 1));
        var result = await Discover(f);
        Assert.Equal(2, result.Sessions.Count);
        Assert.Equal(new[] { LogFormat.Mf4, LogFormat.Blf }, result.Sessions.Select(s => s.Format).OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task MdfAndMf4ExtensionsAreOneFormatFamily()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("a.mf4", At(0), (0, 1));
        await f.Mf4Async("b.mdf", At(5), (0, 1));
        var s = Assert.Single((await Discover(f)).Sessions);
        Assert.Equal(2, s.FileCount);
    }

    // ---- generic: no absolute time ----

    [Fact]
    public async Task UntimedFilesWithSameStemGroupInNaturalNumericOrder()
    {
        using var f = new TempLogFolder();
        f.Asc("drive_10.asc", (0.0, 1));
        f.Asc("drive_2.asc", (0.0, 1));
        f.Asc("drive_1.asc", (0.0, 1));
        var s = Assert.Single((await Discover(f)).Sessions);
        Assert.Equal(new[] { "drive_1.asc", "drive_2.asc", "drive_10.asc" }, s.Files.Select(x => x.Name).ToArray());
        Assert.Equal(LogTimeBasis.Sequential, s.TimeBasis);
        Assert.Contains(s.Warnings, w => w.Contains("no absolute time"));
    }

    [Fact]
    public async Task UntimedFilesWithDifferentStemsAreSeparateSessions()
    {
        using var f = new TempLogFolder();
        f.Asc("morning_1.asc", (0.0, 1));
        f.Asc("evening_1.asc", (0.0, 1));
        f.Asc("evening_2.asc", (0.0, 1));
        var result = await Discover(f);
        Assert.Equal(2, result.Sessions.Count);
        Assert.Equal(new[] { 1, 2 }, result.Sessions.Select(s => s.FileCount).OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task StemMatchingIgnoresCaseAndSeparators()
    {
        using var f = new TempLogFolder();
        f.Asc("Run-01.asc", (0.0, 1));
        f.Asc("run_02.asc", (0.0, 1));
        f.Asc("RUN 03.asc", (0.0, 1));
        Assert.Single((await Discover(f)).Sessions);
    }

    [Fact]
    public async Task PureNumericNamesStayDistinctFromEachOtherOnlyByStem()
    {
        using var f = new TempLogFolder();
        f.Asc("001.asc", (0.0, 1));
        f.Asc("002.asc", (0.0, 1));
        // Stripping the number would leave an empty stem, so the whole name is the stem: two sessions.
        Assert.Equal(2, (await Discover(f)).Sessions.Count);
    }

    [Fact]
    public async Task SingleUntimedFileIsASessionOfOne()
    {
        using var f = new TempLogFolder();
        f.Asc("only.asc", (0.0, 1));
        var s = Assert.Single((await Discover(f)).Sessions);
        Assert.Equal("only.asc", s.DisplayName);
        Assert.Equal(1, s.FileCount);
    }

    [Fact]
    public async Task Mf4WithoutStartTimeUsesStemGrouping()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("run_1.mf4", null, (0, 1));
        await f.Mf4Async("run_2.mf4", null, (0, 1));
        var s = Assert.Single((await Discover(f)).Sessions);
        Assert.Equal(LogTimeBasis.Sequential, s.TimeBasis);
        Assert.Equal(2, s.FileCount);
    }

    [Fact]
    public async Task TimedAndUntimedFilesOfTheSameFormatInOneFolderDoNotMix()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("run_1.mf4", At(0), (0, 1));
        await f.Mf4Async("run_2.mf4", null, (0, 1));
        var result = await Discover(f);
        Assert.Equal(2, result.Sessions.Count);
        Assert.Equal(1, result.Sessions.Count(s => s.TimeBasis == LogTimeBasis.Absolute));
    }

    // ---- skipping, options, ordering, misc ----

    [Fact]
    public async Task EmptyFolderHasNoSessionsAndNothingSkipped()
    {
        using var f = new TempLogFolder();
        var result = await Discover(f);
        Assert.Empty(result.Sessions);
        Assert.Empty(result.Skipped);
    }

    [Fact]
    public async Task FolderWithOnlyUnrelatedFilesHasNoSessions()
    {
        using var f = new TempLogFolder();
        f.Text("notes.md");
        f.Text("photo.jpg");
        f.Text("data.csv");
        f.Text("readme.txt");
        var result = await Discover(f);
        Assert.Empty(result.Sessions);
        Assert.Empty(result.Skipped);
    }

    [Fact]
    public async Task TextFormatsAreOnlyIncludedOnRequest()
    {
        using var f = new TempLogFolder();
        f.Text("table.csv", "1,2,3");
        f.Text("dump.txt", "x");
        Assert.Empty((await Discover(f)).Sessions);
        var result = await Discover(f, new LogDiscoveryOptions { IncludeTextFormats = true });
        Assert.Equal(2, result.Sessions.Count);
        Assert.Equal(new[] { LogFormat.Csv, LogFormat.Text }, result.Sessions.Select(s => s.Format).OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task EmptyFilesAreSkippedWithAReason()
    {
        using var f = new TempLogFolder();
        f.Text("zero.asc", "");
        f.Asc("ok.asc", (0.0, 1));
        var result = await Discover(f);
        Assert.Single(result.Sessions);
        var skip = Assert.Single(result.Skipped);
        Assert.Equal("zero.asc", skip.RelativePath);
        Assert.Contains("empty", skip.Reason);
    }

    [Fact]
    public async Task CorruptMf4HeaderIsSkippedWithAReasonAndDoesNotAbortDiscovery()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("run_1.mf4", At(0), (0, 1));
        f.Text("run_2.mf4", new string('x', 300));
        var result = await Discover(f);
        var s = Assert.Single(result.Sessions);
        Assert.Equal(1, s.FileCount);
        var skip = Assert.Single(result.Skipped);
        Assert.Equal("run_2.mf4", skip.RelativePath);
        Assert.Contains("unreadable", skip.Reason);
    }

    [Fact]
    public async Task CorruptBlfHeaderIsSkipped()
    {
        using var f = new TempLogFolder();
        f.Text("bad.blf", new string('x', 200));
        var result = await Discover(f);
        Assert.Empty(result.Sessions);
        Assert.Single(result.Skipped);
    }

    [Fact]
    public async Task SessionsAreOrderedByStartThenUnknownStartsLastByNaturalId()
    {
        using var f = new TempLogFolder();
        f.Asc("zz_1.asc", (0.0, 1));
        f.Asc("aa_10.asc", (0.0, 1));
        await f.Mf4Async("late/x.mf4", At(500), (0, 1));
        await f.Mf4Async("early/x.mf4", At(0), (0, 1));
        var ids = (await Discover(f)).Sessions.Select(s => s.Key.Id).ToArray();
        Assert.Equal(new[] { "early/x.mf4", "late/x.mf4", "aa_10.asc", "zz_1.asc" }, ids);
    }

    [Fact]
    public async Task DiscoveryIsDeterministicAcrossRuns()
    {
        using var f = new TempLogFolder();
        for (var i = 0; i < 6; i++) await f.Mf4Async($"dev{i}/x_{i}.mf4", At(i * 300), (0, 1));
        f.Asc("n_1.asc", (0.0, 1)); f.Asc("n_2.asc", (0.0, 1));
        var a = (await Discover(f)).Sessions.Select(s => s.Key.ToString()).ToArray();
        var b = (await Discover(f)).Sessions.Select(s => s.Key.ToString()).ToArray();
        Assert.Equal(a, b);
    }

    [Fact]
    public async Task MissingRootThrowsDirectoryNotFound()
    {
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() =>
            LogSessionDiscovery.DiscoverAsync(Path.Combine(Path.GetTempPath(), "rbg-nope-" + Guid.NewGuid())));
    }

    [Fact]
    public async Task CancellationIsHonoured()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("a.mf4", At(0), (0, 1));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            LogSessionDiscovery.DiscoverAsync(f.Root, cancellationToken: cts.Token));
    }

    [Fact]
    public async Task ResolveFindsASessionByKeyAndReturnsNullWhenGone()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("2F6913DB/0001/00000001.MF4", At(0), (0, 1));
        var key = (await Discover(f)).Sessions.Single().Key;
        Assert.NotNull(await LogSessionDiscovery.ResolveAsync(key));
        Assert.Null(await LogSessionDiscovery.ResolveAsync(new LogSessionKey(key.Root, "other")));
        Assert.True(LogSessionKey.TryParse(key.ToString(), out var parsed));
        Assert.NotNull(await LogSessionDiscovery.ResolveAsync(parsed));
    }

    [Fact]
    public async Task TrailingSeparatorInRootGivesTheSameKeys()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("a.mf4", At(0), (0, 1));
        var a = (await LogSessionDiscovery.DiscoverAsync(f.Root)).Sessions.Single().Key;
        var b = (await LogSessionDiscovery.DiscoverAsync(f.Root + Path.DirectorySeparatorChar)).Sessions.Single().Key;
        Assert.Equal(a, b);
    }

    [Fact]
    public async Task SessionExposesSizesAndFileEntries()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("a.mf4", At(0), (0, 1));
        await f.Mf4Async("b.mf4", At(1), (0, 1));
        var s = Assert.Single((await Discover(f)).Sessions);
        Assert.True(s.TotalBytes > 0);
        Assert.All(s.Files, file => Assert.True(File.Exists(file.Entry.FullPath)));
    }

    [Fact]
    public async Task NestedSessionsAtMixedDepthsAreAllFound()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("sd/2F6913DB/0001/00000001.MF4", At(0), (0, 1));
        f.Asc("export/day1/trip_1.asc", (0.0, 1));
        f.Blf("export/day2/rec.blf", SessionTestData.T0.AddDays(1), null, (0, 1));
        var result = await Discover(f);
        Assert.Equal(3, result.Sessions.Count);
        Assert.Equal(1, result.Sessions.Count(s => s.Kind == LogSessionKind.CanEdge));
    }
}
