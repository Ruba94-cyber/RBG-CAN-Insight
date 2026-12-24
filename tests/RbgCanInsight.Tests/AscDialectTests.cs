using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class AscDialectTests
{
    private static async Task<(List<CanFrame> Frames, TraceImportHealth Health)> Read(string text)
    {
        var path = Path.Combine(Path.GetTempPath(), $"asc-{Guid.NewGuid():N}.asc");
        await File.WriteAllTextAsync(path, text);
        try
        {
            var health = new TraceImportHealth();
            var frames = new List<CanFrame>();
            await foreach (var frame in TraceImporter.ReadAsync(path, default, health)) frames.Add(frame);
            return (frames, health);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task RelativeTimesAreAddedUpAcrossEveryTimedLine()
    {
        var (frames, _) = await Read("""
            date Thu Dec 24 13:20:10.000 2026
            base hex  timestamps relative
            internal events logged
               0.100000 1  123             Rx   d 2 01 02
               0.200000 CAN 1 Status:chip status error active
               0.300000 1  Statistic: D 1 R 0 XD 0 XR 0 E 0 O 0 B 1.00%
               0.000250 1  18FEF100x       Tx   d 2 03 04
               0.010000 CANFD 1 Rx 123 1 0 9 12 01 02 03 04 05 06 07 08 09 0A 0B 0C
            """);
        Assert.Equal([100_000_000L, 600_250_000L, 610_250_000L], frames.Select(f => f.TimestampNanoseconds));
    }

    [Fact]
    public async Task AbsoluteTimesAreLeftAsWritten()
    {
        var (frames, _) = await Read("base hex  timestamps absolute\n 0.1 1 123 Rx d 1 01\n 0.3 1 123 Rx d 1 02\n");
        Assert.Equal([100_000_000L, 300_000_000L], frames.Select(f => f.TimestampNanoseconds));
    }

    [Fact]
    public async Task DecimalFilesGiveTheSameFramesAsHexadecimalOnes()
    {
        var (hex, _) = await Read("""
            base hex  timestamps absolute
             0.1 1 123 Rx d 2 10 FF
             0.2 1 CF00400x Rx d 2 01 63
             0.3 1 7FF Rx d 1 10
             0.4 CANFD 1 Rx 123 1 0 a 16 10 11 12 13 14 15 16 17 18 19 1A 1B 1C 1D 1E FF
             0.5 CANFD 1 Rx CF00400x BRS 1 ESI 0 9 12 10 11 12 13 14 15 16 17 18 19 1A 1B
            """);
        var (dec, health) = await Read("""
            base dec  timestamps absolute
             0.1 1 291 Rx d 2 16 255
             0.2 1 217056256x Rx d 2 1 99
             0.3 1 2047 Rx d 1 16
             0.4 CANFD 1 Rx 291 1 0 10 16 16 17 18 19 20 21 22 23 24 25 26 27 28 29 30 255
             0.5 CANFD 1 Rx 217056256x BRS 1 ESI 0 9 12 16 17 18 19 20 21 22 23 24 25 26 27
            """);
        Assert.Equal(5, hex.Count);
        Assert.Equal(hex.Select(Text), dec.Select(Text));
        Assert.Equal(0, health.Snapshot().RejectedRecords);

        static string Text(CanFrame f) =>
            $"{f.TimestampNanoseconds} {f.Identifier:X} {f.Flags} {Convert.ToHexString(f.GetPayload())}";
    }
}
