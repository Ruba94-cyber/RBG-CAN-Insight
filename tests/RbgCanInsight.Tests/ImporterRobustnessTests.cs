using System.Diagnostics;
using System.Text;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using Xunit;
using static RbgCanInsight.Tests.ImporterTestSupport;

namespace RbgCanInsight.Tests;

/// <summary>
/// X6: seeded mutation fuzzing of every trace importer, focused on the error / remote frame paths added by X1.
/// Hostile input may succeed or fail with a documented bad-input exception, must finish within a bounded time and must
/// not allocate unbounded memory. (Complements <see cref="ParserFuzzTests"/>, which fuzzes the wider parser set.)
/// </summary>
public sealed class ImporterRobustnessTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private const long MaxAllocatedBytes = 128L * 1024 * 1024;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rbg-robust-" + Guid.NewGuid().ToString("N"));

    public ImporterRobustnessTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static bool IsAllowed(Exception ex) => ex is InvalidDataException or FormatException or NotSupportedException
        or ArgumentException or IOException or OperationCanceledException or EndOfStreamException;

    // ------------------------------------------------------------------ seeds

    private static byte[] Mf4Seed(bool compress = false)
    {
        var frames = SyntheticFrames(120, errorEvery: 9).ToList();
        frames.Add(new CanFrame(0, 0x55, [], 90_000, CanFrameFlags.Remote, declaredDataLength: 4));
        frames.Add(new CanFrame(1, 0, [], 91_000, CanFrameFlags.Error) { ErrorCode = CanErrorCodes.DriverReport, TransmitErrorCount = 128, ReceiveErrorCount = 3 });
        return WriteMf4Async(frames, new Mdf4WriteOptions(MaxRecordsPerDataBlock: 40, Compress: compress,
            IncludeRemoteAndErrorFrames: true)).GetAwaiter().GetResult();
    }

    private static byte[] BlfSeed() => BuildBlf(
        BlfCanMessage(1, 0x100, 1_000, [1, 2, 3]),
        BlfCanError(1, 2_000),
        BlfCanErrorExt(1, 3_000, 0x123, 0x82, true, [1, 2]),
        BlfDriverError(1, 4_000, 130, 4, true),
        BlfFdError64(2, 5_000, 0x77, 0xC8, 0x7000, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]),
        ZlibContainer(BlfCanMessage(1, 0x101, 6_000, [9]), BlfCanErrorExt(1, 7_000, 0x1, 0x40, true)));

    private static byte[] AscSeed() => Encoding.UTF8.GetBytes(
        "date Mon Jan 1 12:00:00.000 am 2024\nbase hex  timestamps absolute\n" +
        "   1.000000 1  100  Rx   d 3 01 02 03\n   1.100000 1  ErrorFrame ECC: 10100010\n" +
        "   1.200000 CANFD   1 Rx ErrorFrame ECC: 01000000\n   1.300000 CAN 1 Status:chip status error passive - TxErr: 132 RxErr: 7\n" +
        "   1.400000 2  18FEF100x Tx   d 8 01 02 03 04 05 06 07 08\n");

    private static byte[] TrcSeed() => Encoding.UTF8.GetBytes(
        ";$FILEVERSION=2.0\n;$STARTTIME=45000.0\n 1 1059.900 DT 0100 Rx 8 01 02 03 04 05 06 07 08\n" +
        " 2 1060.900 ER 0000 Rx 0\n 3 1061.000 EC 0000 Rx 2 80 05\n 4 1061.100 RR 0200 Rx 0\n");

    private static byte[] CsvSeed() => Encoding.UTF8.GetBytes("time,channel,id,data\n0.5,0,0x1A0,11 22 33\n0.6,1,2C4,44\n0.7,1,ERR,\n");

    private static byte[] LogSeed() => Encoding.UTF8.GetBytes("(1600000000.123456) can0 123#DEADBEEF\n(1600000000.2) can1 18FEF100#0102\n(1600000000.3) can0 20000001#\n");

    public static IEnumerable<object[]> Seeds() =>
    [
        ["mf4", ".mf4"], ["mf4z", ".mf4"], ["blf", ".blf"], ["asc", ".asc"], ["trc", ".trc"], ["csv", ".csv"], ["log", ".log"]
    ];

    private static byte[] SeedBytes(string name) => name switch
    {
        "mf4" => Mf4Seed(), "mf4z" => Mf4Seed(true), "blf" => BlfSeed(), "asc" => AscSeed(),
        "trc" => TrcSeed(), "csv" => CsvSeed(), _ => LogSeed()
    };

    // ------------------------------------------------------------------ harness

    private const string AllocationProblem = "allocation above the guard for a tiny input";

    /// <summary>GC.GetTotalAllocatedBytes is process wide and other test classes run in parallel, so an apparent
    /// overrun is re-measured: a real runaway allocation is deterministic and repeats.</summary>
    private async Task<string?> RunOne(byte[] input, string extension, string tag)
    {
        var result = await RunOnce(input, extension, tag);
        for (var retry = 0; retry < 2 && result == AllocationProblem; retry++)
            result = await RunOnce(input, extension, tag + "r");
        return result;
    }

    private async Task<string?> RunOnce(byte[] input, string extension, string tag)
    {
        var path = Path.Combine(_dir, tag + extension);
        await File.WriteAllBytesAsync(path, input);
        using var cts = new CancellationTokenSource(Timeout);
        var before = GC.GetTotalAllocatedBytes(false);
        var task = Task.Run(async () =>
        {
            var count = 0;
            await foreach (var _ in TraceImporter.ReadAsync(path, cts.Token, new TraceImportHealth())) count++;
            return count;
        });
        try
        {
            if (!await Task.WhenAny(task, Task.Delay(Timeout + TimeSpan.FromSeconds(2))).ContinueWith(t => t.Result == task))
                return "hang: importer ignored cancellation";
            await task;
        }
        catch (Exception ex) when (IsAllowed(ex))
        {
            if (ex is OperationCanceledException && cts.IsCancellationRequested) return "hang: only stopped by the timeout";
        }
        catch (Exception ex)
        {
            var where = (ex.StackTrace ?? "").Split('\n').FirstOrDefault(l => l.Contains("RbgCanInsight.TraceIO", StringComparison.Ordinal))?.Trim();
            return $"{ex.GetType().Name}: {ex.Message} @ {where}";
        }
        finally { File.Delete(path); }
        return GC.GetTotalAllocatedBytes(false) - before > MaxAllocatedBytes
            ? AllocationProblem : null;
    }

    private static int StableHash(string text) => text.Aggregate(17, (h, c) => unchecked(h * 31 + c));

    private static byte[] Mutate(byte[] seed, Random rng)
    {
        var data = (byte[])seed.Clone();
        var rounds = rng.Next(1, 6);
        for (var r = 0; r < rounds && data.Length > 0; r++)
        {
            switch (rng.Next(7))
            {
                case 0: data[rng.Next(data.Length)] ^= (byte)(1 << rng.Next(8)); break;
                case 1: data[rng.Next(data.Length)] = (byte)rng.Next(256); break;
                case 2: data = data[..rng.Next(1, data.Length + 1)]; break;
                case 3:
                {
                    var at = rng.Next(data.Length); var len = Math.Min(rng.Next(1, 64), data.Length - at);
                    Array.Fill(data, (byte)(rng.Next(2) == 0 ? 0x00 : 0xFF), at, len); break;
                }
                case 4:
                {
                    var at = rng.Next(data.Length); var len = Math.Min(rng.Next(1, 200), data.Length - at);
                    data = data.Concat(data.Skip(at).Take(len)).ToArray(); break;
                }
                case 5:
                {
                    if (data.Length < 4) break;
                    var at = rng.Next(data.Length - 3);
                    BitConverter.TryWriteBytes(data.AsSpan(at), rng.Next(2) == 0 ? 0xFFFF_FFFFu : 0x7FFF_FFFFu); break;
                }
                default:
                {
                    var at = rng.Next(data.Length); var len = Math.Min(rng.Next(1, 32), data.Length - at);
                    data = data[..at].Concat(data[(at + len)..]).ToArray(); break;
                }
            }
        }
        return data;
    }

    // ------------------------------------------------------------------ tests

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task SeedsImportCleanly(string name, string extension)
    {
        var frames = await ReadBytesAsync(SeedBytes(name), extension);
        Assert.NotEmpty(frames);
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task RandomMutationsNeverCrashHangOrBlowUp(string name, string extension)
    {
        var seed = SeedBytes(name);
        var failures = new List<string>();
        for (var i = 0; i < 120; i++)
        {
            var rng = new Random(StableHash(name) * 31 + i);
            var input = Mutate(seed, rng);
            if (await RunOne(input, extension, $"{name}-{i}") is { } problem)
                failures.Add($"iteration {i}: {problem}");
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures.Take(5)));
    }

    [Theory]
    [InlineData("mf4")]
    [InlineData("blf")]
    public async Task EveryTruncationPrefixIsHandled(string name)
    {
        var seed = SeedBytes(name);
        var step = Math.Max(1, seed.Length / 400);
        var failures = new List<string>();
        for (var length = 0; length < seed.Length; length += step)
            if (await RunOne(seed[..length], name == "blf" ? ".blf" : ".mf4", $"{name}-cut{length}") is { } problem)
                failures.Add($"prefix {length}: {problem}");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures.Take(5)));
    }

    [Theory]
    [InlineData("mf4", ".mf4", (byte)0xFF)]
    [InlineData("mf4", ".mf4", (byte)0x00)]
    [InlineData("mf4", ".mf4", (byte)0x80)]
    [InlineData("blf", ".blf", (byte)0xFF)]
    [InlineData("blf", ".blf", (byte)0x00)]
    [InlineData("blf", ".blf", (byte)0x80)]
    public async Task EveryHeaderByteReplacedByExtremesIsHandled(string name, string extension, byte value)
    {
        var seed = SeedBytes(name);
        var limit = Math.Min(seed.Length, 400);
        var failures = new List<string>();
        for (var at = 0; at < limit; at++)
        {
            var input = (byte[])seed.Clone();
            input[at] = value;
            if (await RunOne(input, extension, $"{name}-b{at}-{value}") is { } problem)
                failures.Add($"byte {at}: {problem}");
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures.Take(5)));
    }

    [Fact]
    public async Task PureNoiseFilesOfEveryExtensionAreRejectedQuickly()
    {
        var rng = new Random(1234);
        foreach (var extension in new[] { ".mf4", ".mdf", ".blf", ".asc", ".trc", ".csv", ".log", ".pcap", ".pcapng" })
        {
            var noise = new byte[4096];
            rng.NextBytes(noise);
            Assert.Null(await RunOne(noise, extension, "noise" + extension.TrimStart('.')));
            Assert.Null(await RunOne([], extension, "empty" + extension.TrimStart('.')));
        }
    }

    [Fact]
    public async Task TextImportersSurviveVeryLongAndBinaryLines()
    {
        var longLine = "   1.000000 1  100  Rx   d 8 " + string.Join(' ', Enumerable.Repeat("AA", 20_000)) + "\n";
        var binary = Encoding.Latin1.GetString(Enumerable.Range(0, 2000).Select(i => (byte)(i * 7)).ToArray());
        foreach (var extension in new[] { ".asc", ".trc", ".csv", ".log" })
        {
            Assert.Null(await RunOne(Encoding.UTF8.GetBytes(longLine), extension, "long" + extension.TrimStart('.')));
            Assert.Null(await RunOne(Encoding.Latin1.GetBytes(binary), extension, "bin" + extension.TrimStart('.')));
        }
    }

    [Theory]
    [InlineData(0xFFFF_FFFFu)]
    [InlineData(0x8000_0000u)]
    [InlineData(0x7FFF_FFFFu)]
    public async Task EveryWordOfTheMdf4MetadataSetToExtremeValueIsHandled(uint value)
    {
        // Regression: a wrapped negative channel byte offset used to index outside the record.
        foreach (var seedName in new[] { "mf4", "mf4z" })
        {
            var seed = SeedBytes(seedName);
            for (var at = 0; at + 4 <= Math.Min(seed.Length, 1600); at += 4)
            {
                var input = (byte[])seed.Clone();
                BitConverter.TryWriteBytes(input.AsSpan(at), value);
                var problem = await RunOne(input, ".mf4", $"word{at}");
                Assert.True(problem is null, $"{seedName} word {at}: {problem}");
            }
        }
    }

    [Theory]
    [InlineData(0xFFFF_FFFFu)]
    [InlineData(0x8000_0000u)]
    [InlineData(0u)]
    public async Task EveryWordOfTheBlfStreamSetToExtremeValueIsHandled(uint value)
    {
        var seed = BlfSeed();
        for (var at = 0; at + 4 <= seed.Length; at += 4)
        {
            var input = (byte[])seed.Clone();
            BitConverter.TryWriteBytes(input.AsSpan(at), value);
            var problem = await RunOne(input, ".blf", $"blfword{at}");
            Assert.True(problem is null, $"blf word {at}: {problem}");
        }
    }

    [Fact]
    public async Task OversizedMdf4BlockDeclarationIsRejectedWithinTheBudget()
    {
        var seed = Mf4Seed();
        // Declare absurd link counts / block lengths in the first metadata block headers.
        for (var at = 64; at < Math.Min(seed.Length - 16, 600); at += 8)
        {
            var input = (byte[])seed.Clone();
            BitConverter.TryWriteBytes(input.AsSpan(at), ulong.MaxValue / 2);
            Assert.Null(await RunOne(input, ".mf4", "bomb" + at));
        }
    }

    [Fact]
    public async Task MutatedErrorFramesNeverProduceInvalidFrames()
    {
        // Whatever survives mutation must still satisfy the CanFrame invariants (the constructor enforces them) and
        // keep error flag/ErrorCode consistent.
        var seed = Mf4Seed();
        for (var i = 0; i < 80; i++)
        {
            var input = Mutate(seed, new Random(900 + i));
            List<CanFrame> frames;
            try { frames = await ReadBytesAsync(input, ".mf4"); }
            catch (Exception ex) when (IsAllowed(ex)) { continue; }
            foreach (var frame in frames)
            {
                Assert.True(frame.DataLength <= 64);
                Assert.True(frame.Identifier <= 0x1FFF_FFFFu);
                if (frame.ErrorCode != 0 && frame.IsError is false) Assert.Fail("ErrorCode set on a non-error frame");
            }
        }
    }

    [Fact]
    public async Task TimeoutGuardActuallyBoundsASlowEnumeration()
    {
        // Sanity check for the harness: cancellation stops a long import quickly.
        var path = TempPath(".asc");
        await File.WriteAllTextAsync(path, string.Concat(Enumerable.Repeat("   1.000000 1  100  Rx   d 1 01\n", 200_000)));
        try
        {
            using var cts = new CancellationTokenSource();
            var watch = Stopwatch.StartNew();
            var count = 0;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await foreach (var _ in TraceImporter.ReadAsync(path, cts.Token))
                    if (++count == 100) cts.Cancel();
            });
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30)); // generous: count < 200_000 below is the real cancellation check
            Assert.True(count < 200_000);
        }
        finally { File.Delete(path); }
    }
}
