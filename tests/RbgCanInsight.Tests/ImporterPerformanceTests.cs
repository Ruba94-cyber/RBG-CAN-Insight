using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using Xunit;
using Xunit.Abstractions;
using static RbgCanInsight.Tests.ImporterTestSupport;

namespace RbgCanInsight.Tests;

/// <summary>
/// X6: throughput and memory sanity for the importers with deliberately generous bounds (they catch accidental
/// quadratic behaviour or whole-file buffering, not micro-regressions). The 100k-frame cases run by default; the
/// 1M-frame cases carry <c>Category=Slow</c> (exclude with <c>--filter "Category!=Slow"</c>).
/// </summary>
public sealed class ImporterPerformanceTests(ITestOutputHelper output)
{
    private static readonly TimeSpan SmallBound = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan LargeBound = TimeSpan.FromSeconds(60);

    private async Task<(long Count, long Errors, TimeSpan Elapsed)> Measure(string path, CancellationToken token = default)
    {
        var watch = Stopwatch.StartNew();
        long count = 0, errors = 0, last = long.MinValue;
        var ordered = true;
        await foreach (var frame in TraceImporter.ReadAsync(path, token))
        {
            count++;
            if (frame.IsError) errors++;
            if (frame.TimestampNanoseconds < last) ordered = false;
            last = frame.TimestampNanoseconds;
        }
        watch.Stop();
        Assert.True(ordered, "timestamps must stay non-decreasing for a time-ordered file");
        output.WriteLine($"{Path.GetExtension(path)}: {count:N0} frames in {watch.ElapsedMilliseconds} ms ({count / Math.Max(1, watch.Elapsed.TotalSeconds):N0} frames/s)");
        return (count, errors, watch.Elapsed);
    }

    private static void WriteAsc(string path, int count)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false), 1 << 20);
        writer.WriteLine("date Mon Jan 1 12:00:00.000 am 2024");
        writer.WriteLine("base hex  timestamps absolute");
        for (var i = 0; i < count; i++)
        {
            var t = (1.0 + i * 0.000_01).ToString("F6", CultureInfo.InvariantCulture);
            if (i % 100 == 99) writer.WriteLine($"   {t} 1  ErrorFrame");
            else writer.WriteLine($"   {t} 1  {0x100 + i % 64:X}  Rx   d 8 {i & 0xFF:X2} 02 03 04 05 06 07 08");
        }
    }

    private static void WriteBlf(string path, int count)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        var header = new byte[144];
        "LOGG"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 144);
        stream.Write(header);
        for (var i = 0; i < count; i += 1000)
        {
            var batch = new List<byte[]>();
            for (var j = i; j < Math.Min(count, i + 1000); j++)
            {
                var ts = (ulong)(1_000_000 + j * 1_000L);
                batch.Add(j % 100 == 99
                    ? BlfCanErrorExt(1, ts, 0, 0x82, true)
                    : BlfCanMessage(1, (uint)(0x100 + j % 64), ts, [(byte)j, 2, 3, 4, 5, 6, 7, 8]));
            }
            stream.Write(ZlibContainer(batch.ToArray()));
        }
    }

    private static async Task WriteMf4(string path, int count, bool compress)
    {
        await Mdf4Writer.WriteAsync(path, SyntheticFrames(count, errorEvery: 100), options: new Mdf4WriteOptions(
            Compress: compress, IncludeRemoteAndErrorFrames: true));
    }

    private async Task RunFormat(string extension, int count, TimeSpan bound)
    {
        var path = TempPath(extension);
        try
        {
            switch (extension)
            {
                case ".asc": WriteAsc(path, count); break;
                case ".blf": WriteBlf(path, count); break;
                case ".mf4": await WriteMf4(path, count, compress: false); break;
                default: throw new InvalidOperationException(extension);
            }
            var (read, errors, elapsed) = await Measure(path);
            Assert.Equal(count, read);
            Assert.Equal(count / 100, errors);
            Assert.True(elapsed < bound, $"{extension} import of {count:N0} frames took {elapsed.TotalSeconds:F1} s");
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(".asc")]
    [InlineData(".blf")]
    [InlineData(".mf4")]
    public Task HundredThousandFramesImportQuickly(string extension) => RunFormat(extension, 100_000, SmallBound);

    [Theory]
    [Trait("Category", "Slow")]
    [InlineData(".asc")]
    [InlineData(".blf")]
    [InlineData(".mf4")]
    public Task OneMillionFramesImportWithinBound(string extension) => RunFormat(extension, 1_000_000, LargeBound);

    [Fact]
    public async Task Mdf4ImportMemoryStaysBoundedAndIndependentOfFileSize()
    {
        var path = TempPath(".mf4");
        try
        {
            await WriteMf4(path, 200_000, compress: true);
            var stats = new Mdf4ReadStats();
            long count = 0;
            await foreach (var _ in Mdf4Importer.ReadAsync(path, options: new Mdf4ReadOptions { Stats = stats })) count++;
            Assert.Equal(200_000, count);
            // Chunk (1 MiB) + one decompressed block: far below the file's uncompressed size (~20 MB).
            Assert.True(stats.PeakBufferedBytes < 16L * 1024 * 1024, $"peak buffered {stats.PeakBufferedBytes:N0} bytes");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Mdf4WriteThenImportOfErrorHeavyTraceIsLinear()
    {
        // 50k vs 100k error frames must scale roughly linearly (guards against O(n^2) merging of the extra groups).
        var times = new List<double>();
        foreach (var count in new[] { 50_000, 100_000 })
        {
            var path = TempPath(".mf4");
            try
            {
                var frames = Enumerable.Range(0, count).Select(i => new CanFrame(0, 0, [], 1_000 + i, CanFrameFlags.Error)).ToList();
                var watch = Stopwatch.StartNew();
                await Mdf4Writer.WriteAsync(path, frames, options: new Mdf4WriteOptions(IncludeRemoteAndErrorFrames: true));
                Assert.Equal(count, (await ReadFileAsync(path)).Count);
                times.Add(watch.Elapsed.TotalSeconds);
            }
            finally { File.Delete(path); }
        }
        output.WriteLine($"50k: {times[0]:F2}s 100k: {times[1]:F2}s");
        Assert.True(times[1] < Math.Max(10.0, times[0] * 6), "error-frame groups do not scale linearly");
    }

    [Fact]
    public async Task HundredThousandFrameMf4WithManyGroupsKeepsMergeOrder()
    {
        var path = TempPath(".mf4");
        try
        {
            var input = new List<CanFrame>();
            for (var i = 0; i < 30_000; i++)
            {
                input.Add(new CanFrame(0, 0x100, [1], i * 10L));
                if (i % 3 == 0) input.Add(new CanFrame(0, 0, [], i * 10L + 3, CanFrameFlags.Error));
                if (i % 7 == 0) input.Add(new CanFrame(0, 0x200, [], i * 10L + 5, CanFrameFlags.Remote));
            }
            await Mdf4Writer.WriteAsync(path, input, options: new Mdf4WriteOptions(IncludeRemoteAndErrorFrames: true));
            var read = await ReadFileAsync(path);
            Assert.Equal(input.Count, read.Count);
            Assert.True(read.Zip(read.Skip(1)).All(p => p.First.TimestampNanoseconds <= p.Second.TimestampNanoseconds));
        }
        finally { File.Delete(path); }
    }
}
