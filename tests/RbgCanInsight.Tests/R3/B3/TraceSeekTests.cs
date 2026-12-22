using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.Tests.R3.B3;

/// <summary>Differential tests of the BLF / MF4 seek: a windowed load that restarts at a sidecar checkpoint must return
/// exactly what a load that reads the whole file returns (same frames, same sequence numbers).</summary>
public sealed class TraceSeekTests : IDisposable
{
    private const int Interval = 1500;
    private const int Count = 24_000;
    private readonly string _dir = Directory.CreateTempSubdirectory("rbg-seek").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }
    private string P(string name) => Path.Combine(_dir, name);

    private sealed class LastValue : IProgress<long>
    {
        public long Value;
        public void Report(long value) => Value = value;
    }

    private static List<CanFrame> Frames()
    {
        var list = new List<CanFrame>(Count);
        long t = 1_000_000;
        for (var i = 0; i < Count; i++)
        {
            t += 1_000_000 + i % 7 * 1000;
            list.Add(new CanFrame(i % 2, (uint)(0x100 + i % 9), [(byte)i, (byte)(i >> 8), 3, 4, 5, 6, 7, 8], t));
        }
        return list;
    }

    public static IEnumerable<object[]> Formats() =>
    [
        ["blf"], ["mf4"], ["mf4z"], ["mf4zt"]
    ];

    private async Task<string> Write(string kind)
    {
        var frames = Frames();
        var path = P("t." + (kind == "blf" ? "blf" : "mf4"));
        if (kind == "blf") await TraceExporter.WriteBlfAsync(path, frames);
        else await Mdf4Writer.WriteAsync(path, frames, default,
            new Mdf4WriteOptions(MaxRecordsPerDataBlock: 1000, Compress: kind != "mf4", TransposeCompression: kind == "mf4zt"));
        return path;
    }

    private static void AssertSameFrames(List<CanFrame> expected, List<CanFrame> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Sequence, actual[i].Sequence);
            Assert.Equal(expected[i].TimestampNanoseconds, actual[i].TimestampNanoseconds);
            Assert.Equal(expected[i].Identifier, actual[i].Identifier);
            Assert.Equal(expected[i].Channel, actual[i].Channel);
            Assert.True(expected[i].GetPayload().SequenceEqual(actual[i].GetPayload()));
        }
    }

    private static TraceLoadWindow Window(double fromSeconds, double toSeconds) =>
        new((long)(fromSeconds * 1e9), (long)(toSeconds * 1e9));

    public static IEnumerable<object[]> Windows() =>
    [
        [0.0, 0.5], [3.0, 3.2], [12.0, 14.5], [23.0, 40.0], [999.0, 1000.0], [8.0, 8.0], [0.0, 1000.0]
    ];

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task IndexCarriesByteOffsetsOnlyWhereReadingCanRestart(string kind)
    {
        var path = await Write(kind);
        var index = await TraceSidecarIndex.BuildAsync(path, default, Interval);
        Assert.Equal(TraceSidecarIndex.CurrentVersion, index.Version);
        Assert.Equal(Count, index.FrameCount);
        var withOffsets = index.Checkpoints.Where(c => c.ByteOffset is not null).ToList();
        Assert.True(withOffsets.Count >= 3, $"{withOffsets.Count} byte checkpoints");
        Assert.All(withOffsets, c => Assert.InRange(c.ByteOffset!.Value, 1, new FileInfo(path).Length));
        // Checkpoints stay ordered by frame number.
        Assert.Equal(index.Checkpoints.Select(c => c.FrameIndex).OrderBy(x => x), index.Checkpoints.Select(c => c.FrameIndex));
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task WindowedLoadWithSeekEqualsFullScan(string kind)
    {
        var path = await Write(kind);
        var index = await TraceSidecarIndex.BuildAsync(path, default, Interval);
        var seekedAtLeastOnce = false;
        foreach (var w in Windows())
        {
            var window = Window((double)w[0], (double)w[1]);
            var withSeekProgress = new LastValue();
            var withoutProgress = new LastValue();
            var seeked = await TraceImporter.ReadWindowAsync(path, window, index, withSeekProgress);
            // The same index without byte offsets cannot seek (this is what a version 1 index does).
            var plain = await TraceImporter.ReadWindowAsync(path, window,
                StripOffsets(index), withoutProgress);
            AssertSameFrames(plain.Frames, seeked.Frames);
            Assert.True(withSeekProgress.Value <= withoutProgress.Value);
            seekedAtLeastOnce |= withSeekProgress.Value < withoutProgress.Value;
        }
        Assert.True(seekedAtLeastOnce, "no window avoided reading the head of the file");
        // And equal to filtering a full import by hand.
        var all = new List<CanFrame>();
        await foreach (var f in TraceImporter.ReadAsync(path)) all.Add(f);
        var win = Window(12.0, 14.5);
        var expected = all.Where(f => win.Contains(f.TimestampNanoseconds)).ToList();
        AssertSameFrames(expected, (await TraceImporter.ReadWindowAsync(path, win, index)).Frames);
    }

    private static TraceSidecarIndex StripOffsets(TraceSidecarIndex index)
    {
        var copy = (TraceSidecarIndex)System.Text.Json.JsonSerializer.Deserialize(
            System.Text.Json.JsonSerializer.Serialize(index), typeof(TraceSidecarIndex))!;
        copy.Checkpoints = copy.Checkpoints.Select(c => c with { ByteOffset = null }).ToList();
        return copy;
    }

    /// <summary>Writers such as python-can pad top-level BLF objects: a seek point must still be on an object header.</summary>
    [Fact]
    public async Task PaddedBlfObjectsStillSeek()
    {
        var path = await Write("blf");
        var source = await File.ReadAllBytesAsync(path);
        var headerSize = (int)BitConverter.ToUInt32(source, 4);
        using var padded = new MemoryStream();
        padded.Write(source, 0, headerSize);
        for (var offset = headerSize; offset < source.Length;)
        {
            var size = (int)BitConverter.ToUInt32(source, offset + 8);
            padded.Write(source, offset, size);
            padded.Write(new byte[3]);
            offset += size;
            while (offset < source.Length && source[offset] == 0) offset++;
        }
        await File.WriteAllBytesAsync(path, padded.ToArray());

        var index = await TraceSidecarIndex.BuildAsync(path, default, Interval);
        var window = Window(12.0, 14.5);
        var seekedProgress = new LastValue();
        var plainProgress = new LastValue();
        var seeked = await TraceImporter.ReadWindowAsync(path, window, index, seekedProgress);
        var plain = await TraceImporter.ReadWindowAsync(path, window, StripOffsets(index), plainProgress);
        Assert.NotEmpty(plain.Frames);
        AssertSameFrames(plain.Frames, seeked.Frames);
        Assert.True(seekedProgress.Value < plainProgress.Value, "the padded file was read from the start");
    }

    [Fact]
    public async Task AscFallsBackToTheFullReadAndRecordsNoOffsets()
    {
        var path = P("t.asc");
        await TraceExporter.WriteAscAsync(path, Frames());
        var index = await TraceSidecarIndex.BuildAsync(path, default, Interval);
        Assert.All(index.Checkpoints, c => Assert.Null(c.ByteOffset));
        Assert.False(TraceImporter.SupportsSeek(path));
        var window = Window(12.0, 14.5);
        var viaIndex = await TraceImporter.ReadWindowAsync(path, window, index);
        var viaNothing = await TraceImporter.ReadWindowAsync(path, window);
        AssertSameFrames(viaNothing.Frames, viaIndex.Frames);
    }

    [Theory]
    [InlineData("blf")]
    [InlineData("mf4z")]
    public async Task StaleStampDisablesTheSeek(string kind)
    {
        var path = await Write(kind);
        var index = await TraceSidecarIndex.BuildAsync(path, default, Interval);
        Assert.True(index.Matches(path));
        File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddMinutes(5));
        Assert.False(index.Matches(path));
        var window = Window(12.0, 14.5);
        var progress = new LastValue();
        var stale = await TraceImporter.ReadWindowAsync(path, window, index, progress);
        var reference = await TraceImporter.ReadWindowAsync(path, window);
        AssertSameFrames(reference.Frames, stale.Frames);
        // Never trusted: the whole file up to the end of the window was scanned.
        Assert.True(progress.Value > Count / 2);
    }

    [Theory]
    [InlineData("blf")]
    [InlineData("mf4")]
    public async Task WrongByteOffsetsFallBackToTheFullRead(string kind)
    {
        var path = await Write(kind);
        var index = await TraceSidecarIndex.BuildAsync(path, default, Interval);
        var window = Window(12.0, 14.5);
        var reference = await TraceImporter.ReadWindowAsync(path, window);
        foreach (var shift in new long[] { 3, 1_000_003, -5 })
        {
            var bad = (TraceSidecarIndex)System.Text.Json.JsonSerializer.Deserialize(
                System.Text.Json.JsonSerializer.Serialize(index), typeof(TraceSidecarIndex))!;
            bad.Checkpoints = bad.Checkpoints.Select(c => c.ByteOffset is { } o ? c with { ByteOffset = Math.Max(1, o + shift) } : c).ToList();
            var result = await TraceImporter.ReadWindowAsync(path, window, bad);
            AssertSameFrames(reference.Frames, result.Frames);
        }
    }

    [Theory]
    [InlineData("blf")]
    [InlineData("mf4z")]
    public async Task TruncatedFileNeverUsesTheOldIndex(string kind)
    {
        var path = await Write(kind);
        var index = await TraceSidecarIndex.BuildAsync(path, default, Interval);
        index.Save(path);
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write))
            fs.SetLength(fs.Length * 2 / 3);
        Assert.False(TraceSidecarIndex.TryLoad(path, out _, out var reason));
        Assert.Contains("size", reason);
        Assert.False(index.Matches(path));
        // With the stale index the load behaves exactly as without any index (frames or the same failure).
        var window = Window(2.0, 3.0);
        async Task<(List<CanFrame>? Frames, Type? Failure)> Outcome(TraceSidecarIndex? i)
        {
            try { return ((await TraceImporter.ReadWindowAsync(path, window, i)).Frames, null); }
            catch (Exception ex) { return (null, ex.GetType()); }
        }
        var early = await Outcome(index);
        var reference = await Outcome(null);
        Assert.Equal(reference.Failure, early.Failure);
        if (reference.Frames is not null) AssertSameFrames(reference.Frames, early.Frames!);
    }

    [Fact]
    public async Task VersionOneIndexIsStillReadableButDoesNotSeek()
    {
        var path = await Write("blf");
        var index = await TraceSidecarIndex.BuildAsync(path, default, Interval);
        index.Version = 1;
        index.Checkpoints = index.Checkpoints.Select(c => c with { ByteOffset = null }).ToList();
        index.Save(path);
        Assert.True(TraceSidecarIndex.TryLoad(path, out var loaded, out var reason), reason);
        Assert.Equal(1, loaded!.Version);
        Assert.Null(loaded.SeekStartFor(12_000_000_000, 14_000_000_000));
        var window = Window(12.0, 14.5);
        AssertSameFrames((await TraceImporter.ReadWindowAsync(path, window)).Frames,
            (await TraceImporter.ReadWindowAsync(path, window, loaded)).Frames);
        // A version 1 index of a changed file is rejected like any other.
        File.AppendAllText(path, "x");
        Assert.False(TraceSidecarIndex.TryLoad(path, out _, out _));
        // A future version is not trusted.
        index.Version = TraceSidecarIndex.CurrentVersion + 1;
        index.Save(path);
        Assert.False(TraceSidecarIndex.TryLoad(path, out _, out _));
    }

    [Fact]
    public async Task ExplicitSeekStartProducesTheSameSequenceNumbers()
    {
        var path = await Write("blf");
        var index = await TraceSidecarIndex.BuildAsync(path, default, Interval);
        var cp = index.Checkpoints.Last(c => c.ByteOffset is not null);
        var tail = new List<CanFrame>();
        var options = new TraceReadOptions { Seek = new TraceSeekStart(cp.FrameIndex, cp.ByteOffset!.Value) };
        await foreach (var f in TraceImporter.ReadAsync(path, options)) tail.Add(f);
        var all = new List<CanFrame>();
        await foreach (var f in TraceImporter.ReadAsync(path)) all.Add(f);
        AssertSameFrames(all.Skip((int)cp.FrameIndex).ToList(), tail);
        // Out of range / not an object header.
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in TraceImporter.ReadAsync(path, new TraceReadOptions { Seek = new TraceSeekStart(5, new FileInfo(path).Length + 10) })) { }
        });
    }
}
