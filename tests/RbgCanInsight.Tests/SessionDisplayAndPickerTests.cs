using RbgCanInsight.Analysis;
using RbgCanInsight.TraceIO;
using RbgCanInsight.TraceIO.Sessions;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>Display names of session sources, the session picker model and the Dashboard warning texts.</summary>
public sealed class SessionDisplayAndPickerTests : IDisposable
{
    private const long Sec = 1_000_000_000L;
    private static readonly long T0 = SessionTestData.UnixNs(SessionTestData.T0);
    private static long At(double seconds) => T0 + (long)(seconds * Sec);
    private readonly TempLogFolder _folder = new();

    public SessionDisplayAndPickerTests() => SourceDisplayName.ClearRegistered();
    public void Dispose()
    {
        SourceDisplayName.ClearRegistered();
        _folder.Dispose();
    }

    private static string Key(string root, string id) => SessionReferenceKey.Format(root, id);

    // ---- SourceDisplayName ----

    [Fact]
    public void OrdinaryPathUsesTheFileName() =>
        Assert.Equal("trace.asc", SourceDisplayName.Label(Path.Combine("folder", "trace.asc")));

    [Fact]
    public void SessionKeyIsNeverShownRaw()
    {
        var label = SourceDisplayName.Label(Key("/data/card", "2F6913DB/00000042"));
        Assert.DoesNotContain("rbgsession", label, StringComparison.Ordinal);
        Assert.DoesNotContain("|", label, StringComparison.Ordinal);
    }

    [Fact]
    public void FolderLikeIdShowsDeviceAndSession() =>
        Assert.Equal("2F6913DB / 00000042", SourceDisplayName.Label(Key("/data/card", "2F6913DB/00000042")));

    [Fact]
    public void FileLikeIdShowsTheFileName() =>
        Assert.Equal("run_01.blf", SourceDisplayName.Label(Key("/data/card", "sub/run_01.blf")));

    [Fact]
    public void SingleSegmentIdIsShownAsIs() =>
        Assert.Equal("session7", SourceDisplayName.Label(Key("/data/card", "session7")));

    [Fact]
    public void RegisteredNameWins()
    {
        var key = Key("/data/card", "A/B");
        SourceDisplayName.Register(key, "  Nice name ");
        Assert.Equal("Nice name", SourceDisplayName.Label(key));
    }

    [Fact]
    public void RegisterIgnoresOrdinaryPathsAndBlankNames()
    {
        SourceDisplayName.Register("plain.asc", "x");
        SourceDisplayName.Register(Key("/r", "A/B"), "  ");
        Assert.Equal("plain.asc", SourceDisplayName.Label("plain.asc"));
        Assert.Equal("A / B", SourceDisplayName.Label(Key("/r", "A/B")));
    }

    [Fact]
    public void MalformedKeyFallsBackToGenericText() =>
        Assert.Equal("Log session", SourceDisplayName.Label("rbgsession:broken"));

    [Fact]
    public void EmptyAndNullLabelsAreEmpty()
    {
        Assert.Equal(string.Empty, SourceDisplayName.Label(null));
        Assert.Equal(string.Empty, SourceDisplayName.Label(""));
    }

    [Fact]
    public void FolderOfASessionIsItsRoot() =>
        Assert.Equal("/data/card", SourceDisplayName.Folder(Key("/data/card", "A/B")));

    [Fact]
    public void FolderOfAFileIsItsDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "x", "t.asc");
        Assert.Equal(Path.GetDirectoryName(Path.GetFullPath(path)), SourceDisplayName.Folder(path));
    }

    [Fact]
    public void FolderOfBlankIsEmpty() => Assert.Equal(string.Empty, SourceDisplayName.Folder(" "));

    [Fact]
    public void LocationOfASessionIsPlainWords()
    {
        var text = SourceDisplayName.Location(Key("/data/card", "A/B"));
        Assert.Contains("A / B", text, StringComparison.Ordinal);
        Assert.Contains("/data/card", text, StringComparison.Ordinal);
        Assert.DoesNotContain("rbgsession", text, StringComparison.Ordinal);
    }

    [Fact]
    public void LocationOfAFileIsItsPath() => Assert.Equal("a/b.asc", SourceDisplayName.Location("a/b.asc"));

    [Fact]
    public void LabelWithFolderAppendsTheRootFolderName() =>
        Assert.Equal("A / B — card", SourceDisplayName.LabelWithFolder(Key("/data/card", "A/B")));

    [Fact]
    public void LabelWithoutExtensionKeepsASessionName() =>
        Assert.Equal("A / B", SourceDisplayName.LabelWithoutExtension(Key("/r", "A/B")));

    [Fact]
    public void LabelWithoutExtensionStripsAFileExtension() =>
        Assert.Equal("trace", SourceDisplayName.LabelWithoutExtension("/x/trace.asc"));

    [Fact]
    public void SamePathTreatsKeysAsIdentitiesOnly()
    {
        var a = Key("/data/card", "A/B");
        Assert.True(TraceSourceRemoval.SamePath(a, a));
        Assert.False(TraceSourceRemoval.SamePath(a, Key("/data/card", "A/C")));
        Assert.False(TraceSourceRemoval.SamePath(a, "/data/card"));
    }

    [Fact]
    public void ListingItemShowsWordsAsTooltip()
    {
        var key = Key("/data/card", "A/B");
        var item = TraceSourceListing.Format(key, SourceDisplayName.Label(key), "MF4", 10, 1.5, 1);
        Assert.Equal("A / B", item.FileName);
        Assert.DoesNotContain("rbgsession", item.Location, StringComparison.Ordinal);
        Assert.DoesNotContain("rbgsession", item.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void ListingResolvesAKeyInTheWorkspaceAsOneUnit()
    {
        var a = Key("/r", "A/1");
        var b = Key("/r", "A/2");
        Assert.Equal(a, TraceSourceListing.ResolveSource([a, b], a));
        Assert.True(TraceSourceListing.CanShowOnly([a, b], b));
        Assert.Equal([b], TraceSourceRemoval.Remaining([a, b], [a]));
    }

    // ---- SessionPickerModel ----

    private async Task<LogDiscoveryResult> SeedAsync()
    {
        await _folder.Mf4Async("1111AAAA/00000002/00000001.MF4", At(3600), (0, 1), (Sec, 2));
        await _folder.Mf4Async("1111AAAA/00000001/00000001.MF4", At(0), (0, 1));
        await _folder.Mf4Async("1111AAAA/00000001/00000002.MF4", At(10), (0, 2));
        await _folder.Mf4Async("2222BBBB/00000009/00000001.MF4", At(100000), (0, 5));
        return await LogSessionDiscovery.DiscoverAsync(_folder.Root);
    }

    [Fact]
    public async Task SortByStartIsChronological()
    {
        var found = await SeedAsync();
        var rows = SessionPickerModel.Sort(found.Sessions.Reverse());
        Assert.Equal(["1111AAAA / 00000001", "1111AAAA / 00000002", "2222BBBB / 00000009"], rows.Select(r => r.DisplayName));
    }

    [Fact]
    public async Task SortByStartDescendingReverses()
    {
        var found = await SeedAsync();
        var rows = SessionPickerModel.Sort(found.Sessions, SessionPickerSort.Start, descending: true);
        Assert.Equal("2222BBBB / 00000009", rows[0].DisplayName);
    }

    [Fact]
    public async Task SortByFilesPutsTheBiggestSessionLastWhenAscending()
    {
        var found = await SeedAsync();
        var rows = SessionPickerModel.Sort(found.Sessions, SessionPickerSort.Files);
        Assert.Equal(2, rows[^1].FileCount);
        Assert.Equal("1111AAAA / 00000001", rows[^1].DisplayName);
    }

    [Fact]
    public async Task SortByDeviceGroupsDevices()
    {
        var found = await SeedAsync();
        var rows = SessionPickerModel.Sort(found.Sessions, SessionPickerSort.Device, descending: true);
        Assert.Equal("2222BBBB", rows[0].Device);
    }

    [Fact]
    public async Task SortBySizeAndDurationDoNotThrow()
    {
        var found = await SeedAsync();
        Assert.Equal(3, SessionPickerModel.Sort(found.Sessions, SessionPickerSort.Size).Count);
        Assert.Equal(3, SessionPickerModel.Sort(found.Sessions, SessionPickerSort.Duration, true).Count);
    }

    [Fact]
    public async Task SessionsWithoutAbsoluteTimeAreListedAfterDatedOnesInBothDirections()
    {
        await _folder.Mf4Async("1111AAAA/00000001/00000001.MF4", At(0), (0, 1));
        _folder.Asc("plain/run_1.asc", (0.0, 0x100));
        var found = await LogSessionDiscovery.DiscoverAsync(_folder.Root);
        foreach (var descending in new[] { false, true })
        {
            var rows = SessionPickerModel.Sort(found.Sessions, SessionPickerSort.Start, descending);
            Assert.Equal("-", rows[^1].Device);
            Assert.Equal("start unknown", rows[^1].Start);
        }
    }

    [Fact]
    public void SortOfNothingIsEmpty() => Assert.Empty(SessionPickerModel.Sort([]));

    [Fact]
    public async Task RowsAreDisplayReadyEnglish()
    {
        var found = await SeedAsync();
        var row = SessionPickerModel.Sort(found.Sessions)[0];
        Assert.Equal("2024-03-05 10:00:00 UTC", row.Start);
        Assert.StartsWith(">= ", row.End, StringComparison.Ordinal);
        Assert.Equal(2, row.FileCount);
        Assert.DoesNotContain("rbgsession", row.DisplayName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SelectionSummaryCountsFilesAndSize()
    {
        var found = await SeedAsync();
        var rows = SessionPickerModel.Sort(found.Sessions);
        Assert.Equal("No session selected.", SessionPickerModel.SelectionSummary([], found.Sessions));
        var one = SessionPickerModel.SelectionSummary([rows[0]], found.Sessions);
        Assert.StartsWith("1 session selected · 2 files · ", one, StringComparison.Ordinal);
        Assert.DoesNotContain("merged", one, StringComparison.Ordinal);
        var two = SessionPickerModel.SelectionSummary([rows[0], rows[1]], found.Sessions);
        Assert.StartsWith("2 sessions selected · 3 files", two, StringComparison.Ordinal);
        Assert.Contains("merged", two, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SingleFileSessionSaysOneFile()
    {
        var found = await SeedAsync();
        var rows = SessionPickerModel.Sort(found.Sessions);
        Assert.StartsWith("1 session selected · 1 file · ", SessionPickerModel.SelectionSummary([rows[2]], found.Sessions), StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeysInOrderFollowTheDisplayOrderNotTheClickOrder()
    {
        var found = await SeedAsync();
        var rows = SessionPickerModel.Sort(found.Sessions);
        var keys = SessionPickerModel.KeysInOrder([rows[2], rows[0]], rows);
        Assert.Equal([rows[0].KeyText, rows[2].KeyText], keys);
    }

    [Fact]
    public void EmptyFolderMessageNamesSupportedFormats()
    {
        var text = SessionPickerModel.EmptyFolderMessage(new LogDiscoveryResult("/x", [], []));
        Assert.Contains("No log sessions were found", text, StringComparison.Ordinal);
        Assert.Contains("MF4", text, StringComparison.Ordinal);
        Assert.DoesNotContain("left out", text, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyFolderMessageListsSkippedFiles()
    {
        var text = SessionPickerModel.EmptyFolderMessage(new LogDiscoveryResult("/x", [],
            [new LogSkippedFile("a/b.MFC", "not supported")]));
        Assert.Contains("1 file was left out:", text, StringComparison.Ordinal);
        Assert.Contains("a/b.MFC: not supported", text, StringComparison.Ordinal);
    }

    [Fact]
    public void SkippedSummaryIsBoundedAndCountsTheRest()
    {
        var skipped = Enumerable.Range(0, 8).Select(i => new LogSkippedFile($"f{i}.MFC", "no")).ToList();
        var text = SessionPickerModel.SkippedSummary(skipped, 3);
        Assert.StartsWith("8 files were left out:", text, StringComparison.Ordinal);
        Assert.Contains("f2.MFC", text, StringComparison.Ordinal);
        Assert.DoesNotContain("f3.MFC", text, StringComparison.Ordinal);
        Assert.Contains("and 5 more", text, StringComparison.Ordinal);
        Assert.Equal(string.Empty, SessionPickerModel.SkippedSummary([]));
    }

    [Theory]
    [InlineData("/data/card", 1, "Open log session - card (1 session)")]
    [InlineData("/data/card/", 3, "Open log session - card (3 sessions)")]
    [InlineData("/", 2, "Open log session - selected folder (2 sessions)")]
    public void TitleUsesTheFolderNameNotTheFullPath(string root, int count, string expected) =>
        Assert.Equal(expected, SessionPickerModel.Title(root, count));

    // ---- SessionImportNotices ----

    private static TraceImportHealthSnapshot Health(params TraceImportIssue[] issues) =>
        new("MF4", true, null, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, [], issues);

    [Fact]
    public async Task NoticesIncludeTheNoAbsoluteTimeWarning()
    {
        _folder.Asc("plain/run_1.asc", (0.0, 0x100));
        _folder.Asc("plain/run_2.asc", (0.0, 0x101));
        var found = await LogSessionDiscovery.DiscoverAsync(_folder.Root);
        var key = found.Sessions[0].Key.ToString();
        var health = new TraceImportHealth();
        var result = await TraceSession.ImportIntoAsync([key], TraceMergeMode.ByTime, health, _ => { });
        var warnings = SessionImportNotices.Build(result.Sources, health.Snapshot());
        Assert.Contains(warnings, w => w.Contains("no absolute time", StringComparison.OrdinalIgnoreCase));
        // the catalog warning and the health issue of the same cause are reported once
        Assert.Single(warnings, w => w.Contains("no absolute time", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task NoticesIncludeSkippedSplits()
    {
        await _folder.Mf4Async("1111AAAA/00000001/00000001.MF4", At(0), (0, 1));
        var bad = await _folder.Mf4Async("1111AAAA/00000001/00000002.MF4", At(10), (0, 2));
        await _folder.Mf4Async("1111AAAA/00000001/00000003.MF4", At(20), (0, 3));
        var bytes = File.ReadAllBytes(bad);
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(64 + 24), bytes.Length + 1000);
        File.WriteAllBytes(bad, bytes);
        var found = await LogSessionDiscovery.DiscoverAsync(_folder.Root);
        var health = new TraceImportHealth();
        var result = await TraceSession.ImportIntoAsync([found.Sessions[0].Key.ToString()], TraceMergeMode.ByTime, health, _ => { });
        var warnings = SessionImportNotices.Build(result.Sources, health.Snapshot());
        Assert.Contains(warnings, w => w.Contains("00000002", StringComparison.Ordinal));
    }

    [Fact]
    public void NoticesForOrdinaryFilesAreEmpty() =>
        Assert.Empty(SessionImportNotices.Build([new TraceSessionSourceSummary("a.asc", 1, 1, 0, false, "ASC")], Health()));

    [Fact]
    public void NoticesAddTheNotAlignedInformation()
    {
        var warnings = SessionImportNotices.Build([], Health(
            new TraceImportIssue(TraceImportIssueSeverity.Information, SessionImportNotices.NotAlignedCode, "Not aligned."),
            new TraceImportIssue(TraceImportIssueSeverity.Information, "OTHER", "Other.")));
        Assert.Equal(["Not aligned."], warnings);
    }

    [Fact]
    public void SummarizeHandlesNoneOneAndMany()
    {
        Assert.Null(SessionImportNotices.Summarize([]));
        Assert.Equal("one", SessionImportNotices.Summarize(["one"]));
        Assert.Contains("+2 more", SessionImportNotices.Summarize(["one", "two", "three"]), StringComparison.Ordinal);
    }

    [Fact]
    public void SummarizeTruncatesLongText()
    {
        var text = SessionImportNotices.Summarize([new string('x', 500)], 50)!;
        Assert.Equal(50, text.Length);
        Assert.EndsWith("…", text, StringComparison.Ordinal);
    }
}
