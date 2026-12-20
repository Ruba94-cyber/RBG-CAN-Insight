using System.Buffers.Binary;
using RbgCanInsight.TraceIO;
using RbgCanInsight.TraceIO.Sessions;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class LogFileProviderAndProbeTests
{
    private static readonly long T0Ns = SessionTestData.UnixNs(SessionTestData.T0);

    // ---- provider ----

    [Fact]
    public async Task ListsFilesRecursivelyWithRelativeForwardSlashPaths()
    {
        using var f = new TempLogFolder();
        f.Text("a.asc");
        f.Text("dev/s1/00000001.MF4", "abc");
        f.Text("dev/s1/deep/er/x.blf");
        var list = await LocalLogFileProvider.Instance.ListAsync(f.Root);
        var rel = list.Select(e => e.RelativePath).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { "a.asc", "dev/s1/00000001.MF4", "dev/s1/deep/er/x.blf" }, rel);
        Assert.Equal(3, list.Single(e => e.RelativePath.EndsWith("MF4")).Length);
        Assert.Equal("00000001.MF4", list.Single(e => e.RelativePath.EndsWith("MF4")).Name);
    }

    [Fact]
    public async Task EmptyFolderListsNothing()
    {
        using var f = new TempLogFolder();
        Assert.Empty(await LocalLogFileProvider.Instance.ListAsync(f.Root));
    }

    [Fact]
    public async Task MissingFolderThrowsDirectoryNotFound()
    {
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() =>
            LocalLogFileProvider.Instance.ListAsync(Path.Combine(Path.GetTempPath(), "rbg-missing-" + Guid.NewGuid())));
    }

    [Fact]
    public async Task ResourceForkFilesAreIgnored()
    {
        using var f = new TempLogFolder();
        f.Text("._hidden.mf4");
        f.Text("real.mf4");
        var list = await LocalLogFileProvider.Instance.ListAsync(f.Root);
        Assert.Equal("real.mf4", Assert.Single(list).RelativePath);
    }

    [Fact]
    public async Task DepthIsBounded()
    {
        using var f = new TempLogFolder();
        f.Text(string.Join('/', Enumerable.Repeat("d", LocalLogFileProvider.MaxDepth + 3)) + "/far.mf4");
        f.Text("near.mf4");
        var list = await LocalLogFileProvider.Instance.ListAsync(f.Root);
        Assert.Equal("near.mf4", Assert.Single(list).RelativePath);
    }

    [Fact]
    public void NormalizeRootTrimsTrailingSeparatorsAndIsStable()
    {
        var p = LocalLogFileProvider.Instance;
        var a = p.NormalizeRoot(Path.Combine(Path.GetTempPath(), "x"));
        var b = p.NormalizeRoot(Path.Combine(Path.GetTempPath(), "x") + Path.DirectorySeparatorChar);
        Assert.Equal(a, b);
        Assert.Equal(a, p.NormalizeRoot(Path.Combine(Path.GetTempPath(), "y", "..", "x")));
        Assert.False(a.EndsWith(Path.DirectorySeparatorChar));
        Assert.Throws<ArgumentException>(() => p.NormalizeRoot(" "));
    }

    [Fact]
    public async Task OpenReadAndLocalPathWork()
    {
        using var f = new TempLogFolder();
        f.Text("a.log", "hello");
        var entry = (await LocalLogFileProvider.Instance.ListAsync(f.Root)).Single();
        await using var s = await LocalLogFileProvider.Instance.OpenReadAsync(entry);
        Assert.Equal(5, s.Length);
        Assert.Equal(entry.FullPath, await LocalLogFileProvider.Instance.GetLocalPathAsync(entry));
    }

    // ---- formats ----

    [Theory]
    [InlineData(".mf4", LogFormat.Mf4)]
    [InlineData("MF4", LogFormat.Mf4)]
    [InlineData(".MDF", LogFormat.Mf4)]
    [InlineData(".blf", LogFormat.Blf)]
    [InlineData(".asc", LogFormat.Asc)]
    [InlineData(".trc", LogFormat.Trc)]
    [InlineData(".pcap", LogFormat.Pcap)]
    [InlineData(".PCAPNG", LogFormat.Pcap)]
    [InlineData(".log", LogFormat.Candump)]
    public void KnownExtensionsMap(string ext, LogFormat expected) =>
        Assert.Equal(expected, LogFormats.FromExtension(ext, includeTextFormats: false));

    [Theory]
    [InlineData(".csv")]
    [InlineData(".txt")]
    [InlineData(".zip")]
    [InlineData(".mfc")]
    [InlineData("")]
    [InlineData(null)]
    public void TextAndUnknownExtensionsAreOffByDefault(string? ext) =>
        Assert.Null(LogFormats.FromExtension(ext, false));

    [Fact]
    public void TextFormatsAreOptIn()
    {
        Assert.Equal(LogFormat.Csv, LogFormats.FromExtension(".csv", true));
        Assert.Equal(LogFormat.Text, LogFormats.FromExtension(".TXT", true));
        Assert.Null(LogFormats.FromExtension(".dat", true));
    }

    [Fact]
    public void CompressedLoggerExtensionsAreRecognisedAsUnsupported()
    {
        Assert.True(LogFormats.IsUnsupportedLoggerExtension(".MFC"));
        Assert.True(LogFormats.IsUnsupportedLoggerExtension("mfe"));
        Assert.False(LogFormats.IsUnsupportedLoggerExtension(".mf4"));
        Assert.False(LogFormats.IsUnsupportedLoggerExtension(null));
    }

    // ---- MF4 probe ----

    [Fact]
    public async Task Mf4StartTimeIsReadFromHeaderBlock()
    {
        using var f = new TempLogFolder();
        var path = await f.Mf4Async("a.mf4", T0Ns, (0, 1), (1_000_000, 2));
        await using var s = File.OpenRead(path);
        var info = LogTimeProbe.Probe(s, LogFormat.Mf4);
        Assert.Equal(T0Ns, info.StartUnixNanoseconds);
        Assert.Null(info.EndUnixNanoseconds);
        Assert.True(info.HasAbsoluteStart);
        Assert.False(info.IsUnreadable);
    }

    [Fact]
    public async Task Mf4StartTimeMatchesTheHeaderOffsetOfTheSpec()
    {
        // MDF 4.1: ##HD block at 64, 6 links => data at 64 + 24 + 48 = 136, hd_start_time_ns first.
        using var f = new TempLogFolder();
        var path = await f.Mf4Async("a.mf4", T0Ns, (0, 1));
        var bytes = File.ReadAllBytes(path);
        Assert.Equal("##HD", System.Text.Encoding.ASCII.GetString(bytes, 64, 4));
        Assert.Equal(6UL, BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(64 + 16)));
        Assert.Equal((ulong)T0Ns, BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(136)));
    }

    [Fact]
    public async Task Mf4ZeroStartMeansNoAbsoluteTime()
    {
        using var f = new TempLogFolder();
        var path = await f.Mf4Async("a.mf4", null, (0, 1));
        await using var s = File.OpenRead(path);
        var info = LogTimeProbe.Probe(s, LogFormat.Mf4);
        Assert.False(info.HasAbsoluteStart);
        Assert.False(info.IsUnreadable);
    }

    [Fact]
    public async Task Mf4LocalTimeWithValidOffsetsIsConvertedToUtc()
    {
        using var f = new TempLogFolder();
        var path = await f.Mf4Async("a.mf4", T0Ns, (0, 1));
        // Local flag + offsets valid; local = UTC + 60 min tz + 60 min dst => UTC = local - 120 min.
        SessionTestData.PatchMdfTime(path, T0Ns + 7_200_000_000_000L, 60, 60, flags: 3);
        await using var s = File.OpenRead(path);
        Assert.Equal(T0Ns, LogTimeProbe.Probe(s, LogFormat.Mf4).StartUnixNanoseconds);
    }

    [Fact]
    public async Task Mf4LocalTimeWithoutValidOffsetsIsTakenAsIs()
    {
        using var f = new TempLogFolder();
        var path = await f.Mf4Async("a.mf4", T0Ns, (0, 1));
        SessionTestData.PatchMdfTime(path, T0Ns, 60, 60, flags: 1);
        await using var s = File.OpenRead(path);
        Assert.Equal(T0Ns, LogTimeProbe.Probe(s, LogFormat.Mf4).StartUnixNanoseconds);
    }

    [Fact]
    public async Task Mf4OffsetsAreIgnoredForUtcStartTime()
    {
        using var f = new TempLogFolder();
        var path = await f.Mf4Async("a.mf4", T0Ns, (0, 1));
        SessionTestData.PatchMdfTime(path, T0Ns, 60, 60, flags: 2); // offsets valid but time is UTC
        await using var s = File.OpenRead(path);
        Assert.Equal(T0Ns, LogTimeProbe.Probe(s, LogFormat.Mf4).StartUnixNanoseconds);
    }

    [Fact]
    public async Task Mf4NegativeTimeZoneOffsetsAreHonoured()
    {
        using var f = new TempLogFolder();
        var path = await f.Mf4Async("a.mf4", T0Ns, (0, 1));
        SessionTestData.PatchMdfTime(path, T0Ns - 5 * 3_600_000_000_000L, -300, 0, flags: 3);
        await using var s = File.OpenRead(path);
        Assert.Equal(T0Ns, LogTimeProbe.Probe(s, LogFormat.Mf4).StartUnixNanoseconds);
    }

    [Fact]
    public async Task UnfinalizedMf4StillExposesItsStartTime()
    {
        using var f = new TempLogFolder();
        var path = await f.Mf4Async("a.mf4", T0Ns, (0, 1));
        var bytes = File.ReadAllBytes(path);
        System.Text.Encoding.ASCII.GetBytes("UnFinMF ").CopyTo(bytes, 0);
        File.WriteAllBytes(path, bytes);
        await using var s = File.OpenRead(path);
        Assert.Equal(T0Ns, LogTimeProbe.Probe(s, LogFormat.Mf4).StartUnixNanoseconds);
    }

    [Fact]
    public void Mf4ProbeReportsErrorsInsteadOfThrowing()
    {
        foreach (var bytes in new[]
                 {
                     Array.Empty<byte>(),
                     new byte[10],
                     System.Text.Encoding.ASCII.GetBytes("this is not an mdf file at all, just text, long enough to pass the length gate!!!!!!!!!!!!!!!!!!!!"),
                 })
        {
            using var s = new MemoryStream(bytes);
            var info = LogTimeProbe.Probe(s, LogFormat.Mf4);
            Assert.True(info.IsUnreadable);
            Assert.False(info.HasAbsoluteStart);
        }
    }

    [Fact]
    public async Task Mf4WithWrongVersionOrMissingHeaderBlockIsUnreadable()
    {
        using var f = new TempLogFolder();
        var path = await f.Mf4Async("a.mf4", T0Ns, (0, 1));
        var good = File.ReadAllBytes(path);

        var v3 = (byte[])good.Clone();
        System.Text.Encoding.ASCII.GetBytes("3.30").CopyTo(v3, 8);
        Assert.True(LogTimeProbe.Probe(new MemoryStream(v3), LogFormat.Mf4).IsUnreadable);

        var noHd = (byte[])good.Clone();
        noHd[64] = (byte)'X';
        Assert.True(LogTimeProbe.Probe(new MemoryStream(noHd), LogFormat.Mf4).IsUnreadable);

        var badLinks = (byte[])good.Clone();
        BinaryPrimitives.WriteUInt64LittleEndian(badLinks.AsSpan(80), 5000);
        Assert.True(LogTimeProbe.Probe(new MemoryStream(badLinks), LogFormat.Mf4).IsUnreadable);
    }

    [Fact]
    public async Task Mf4HeaderWithTooShortDataSectionHasNoTime()
    {
        using var f = new TempLogFolder();
        var path = await f.Mf4Async("a.mf4", T0Ns, (0, 1));
        var bytes = File.ReadAllBytes(path);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(72), 24 + 48 + 4); // block length: 4 data bytes
        var info = LogTimeProbe.Probe(new MemoryStream(bytes), LogFormat.Mf4);
        Assert.False(info.HasAbsoluteStart);
        Assert.False(info.IsUnreadable);
    }

    [Fact]
    public async Task Mf4HeaderWithOnlyStartTimeFieldsStillWorks()
    {
        using var f = new TempLogFolder();
        var path = await f.Mf4Async("a.mf4", T0Ns, (0, 1));
        var bytes = File.ReadAllBytes(path);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(72), 24 + 48 + 8);
        Assert.Equal(T0Ns, LogTimeProbe.Probe(new MemoryStream(bytes), LogFormat.Mf4).StartUnixNanoseconds);
    }

    [Fact]
    public async Task ProbeAsyncGoesThroughTheProvider()
    {
        using var f = new TempLogFolder();
        await f.Mf4Async("a.mf4", T0Ns, (0, 1));
        var entry = (await LocalLogFileProvider.Instance.ListAsync(f.Root)).Single();
        var info = await LogTimeProbe.ProbeAsync(LocalLogFileProvider.Instance, entry, LogFormat.Mf4);
        Assert.Equal(T0Ns, info.StartUnixNanoseconds);
    }

    [Fact]
    public async Task ProbeAsyncSkipsFormatsWithoutAbsoluteTime()
    {
        using var f = new TempLogFolder();
        f.Asc("a.asc", (0.0, 1));
        var entry = (await LocalLogFileProvider.Instance.ListAsync(f.Root)).Single();
        Assert.Same(LogFileTimeInfo.None,
            await LogTimeProbe.ProbeAsync(LocalLogFileProvider.Instance, entry, LogFormat.Asc));
    }

    [Fact]
    public async Task ProbeAsyncReportsAVanishedFile()
    {
        using var f = new TempLogFolder();
        var path = f.Text("a.mf4");
        var entry = (await LocalLogFileProvider.Instance.ListAsync(f.Root)).Single();
        File.Delete(path);
        var info = await LogTimeProbe.ProbeAsync(LocalLogFileProvider.Instance, entry, LogFormat.Mf4);
        Assert.True(info.IsUnreadable);
    }

    // ---- BLF probe ----

    [Fact]
    public void BlfStartAndStopTimeAreReadFromTheLoggHeader()
    {
        var start = new DateTime(2024, 3, 5, 10, 0, 0, 250, DateTimeKind.Utc);
        var stop = start.AddMinutes(7);
        var bytes = SessionTestData.BuildBlf(start, stop, (0, 1));
        var info = LogTimeProbe.Probe(new MemoryStream(bytes), LogFormat.Blf);
        Assert.Equal(SessionTestData.UnixNs(start), info.StartUnixNanoseconds);
        Assert.Equal(SessionTestData.UnixNs(stop), info.EndUnixNanoseconds);
    }

    [Fact]
    public void BlfWithoutStopTimeHasOnlyStart()
    {
        var bytes = SessionTestData.BuildBlf(SessionTestData.T0, null, (0, 1));
        var info = LogTimeProbe.Probe(new MemoryStream(bytes), LogFormat.Blf);
        Assert.Equal(SessionTestData.UnixNs(SessionTestData.T0), info.StartUnixNanoseconds);
        Assert.Null(info.EndUnixNanoseconds);
    }

    [Fact]
    public void BlfWithZeroStartHasNoAbsoluteTime()
    {
        var bytes = SessionTestData.BuildBlf(null, null, (0, 1));
        var info = LogTimeProbe.Probe(new MemoryStream(bytes), LogFormat.Blf);
        Assert.False(info.HasAbsoluteStart);
        Assert.False(info.IsUnreadable);
    }

    [Fact]
    public void BlfStopBeforeStartIsDiscarded()
    {
        var bytes = SessionTestData.BuildBlf(SessionTestData.T0, SessionTestData.T0.AddHours(-1), (0, 1));
        Assert.Null(LogTimeProbe.Probe(new MemoryStream(bytes), LogFormat.Blf).EndUnixNanoseconds);
    }

    [Fact]
    public void BlfWithInvalidSystemTimeFieldsIsTreatedAsNoTime()
    {
        var bytes = SessionTestData.BuildBlf(SessionTestData.T0, null, (0, 1));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(40 + 2), 13); // month 13
        Assert.False(LogTimeProbe.Probe(new MemoryStream(bytes), LogFormat.Blf).HasAbsoluteStart);
        bytes = SessionTestData.BuildBlf(SessionTestData.T0, null, (0, 1));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(40), 1601); // pre-1970
        Assert.False(LogTimeProbe.Probe(new MemoryStream(bytes), LogFormat.Blf).HasAbsoluteStart);
        bytes = SessionTestData.BuildBlf(SessionTestData.T0, null, (0, 1));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(40 + 6), 31); // 31 March is valid
        Assert.True(LogTimeProbe.Probe(new MemoryStream(bytes), LogFormat.Blf).HasAbsoluteStart);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(40 + 2), 2); // 31 February is not
        Assert.False(LogTimeProbe.Probe(new MemoryStream(bytes), LogFormat.Blf).HasAbsoluteStart);
    }

    [Fact]
    public void BlfProbeReportsCorruptHeaders()
    {
        Assert.True(LogTimeProbe.Probe(new MemoryStream(), LogFormat.Blf).IsUnreadable);
        Assert.True(LogTimeProbe.Probe(new MemoryStream(new byte[100]), LogFormat.Blf).IsUnreadable);
        var bytes = SessionTestData.BuildBlf(SessionTestData.T0, null);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 10); // header size too small
        Assert.True(LogTimeProbe.Probe(new MemoryStream(bytes), LogFormat.Blf).IsUnreadable);
        var truncated = SessionTestData.BuildBlf(SessionTestData.T0, null).AsSpan(0, 30).ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(truncated.AsSpan(4), 30);
        Assert.True(LogTimeProbe.Probe(new MemoryStream(truncated), LogFormat.Blf).IsUnreadable);
    }

    [Fact]
    public void OtherFormatsReportNoTime()
    {
        Assert.Same(LogFileTimeInfo.None, LogTimeProbe.Probe(new MemoryStream(new byte[4]), LogFormat.Asc));
    }
}
