using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.Tests.R3.B3;

/// <summary>PCAN-TRC ER / EC / ST rows. The exact column layout of these rows cannot be verified offline; these tests
/// pin the conservative shape the importer accepts (documented on <see cref="TrcImporter"/>) with synthetic rows.</summary>
public sealed class TrcStatusRowTests
{
    private static async Task<(List<CanFrame> Frames, TraceImportHealthSnapshot Health)> Import(string text)
    {
        var path = Path.Combine(Path.GetTempPath(), $"rbg-trc-{Guid.NewGuid():N}.trc");
        await File.WriteAllTextAsync(path, text);
        try
        {
            var health = new TraceImportHealth();
            var frames = new List<CanFrame>();
            await foreach (var f in TraceImporter.ReadAsync(path, default, health)) { frames.Add(f); }
            return (frames, health.Snapshot());
        }
        finally { File.Delete(path); }
    }

    private const string Columns2 = ";$FILEVERSION=2.0\n;$COLUMNS=N,O,T,B,I,d,R,L,D\n";

    [Fact]
    public async Task Version2ErrorRowBecomesAnErrorFrameOnItsBus()
    {
        var (frames, health) = await Import(Columns2 +
            "1 10.000 DT 1 0100 Rx - 2 AA BB\n" +
            "2 11.000 ER 2 Rx\n" +
            "3 12.000 DT 1 0100 Rx - 2 CC DD\n");
        Assert.Equal(3, frames.Count);
        Assert.True(frames[1].IsError);
        Assert.Equal(2, frames[1].Channel);
        Assert.Equal(11_000_000, frames[1].TimestampNanoseconds);
        Assert.Empty(frames[1].GetPayload());
        Assert.False(frames[0].IsError || frames[2].IsError);
        Assert.Equal(0, health.RejectedRecords);
        Assert.Equal(0, health.SkippedStatusRows);
        Assert.Equal(1, health.Channels.Single(c => c.Channel == 2).ErrorFrames);
    }

    [Fact]
    public async Task Version1ErrorRowUsingTheClassicLayout()
    {
        var (frames, health) = await Import(";$FILEVERSION=1.1\n1) 5.0 Rx 0100 1 11\n2) 6.0 ER\n3) 7.0 Rx 0100 1 22\n");
        Assert.Equal([false, true, false], frames.Select(f => f.IsError).ToArray());
        Assert.Equal(0, health.RejectedRecords);
    }

    [Fact]
    public async Task Version3StyleColumnsWithoutBusUseChannelZero()
    {
        var (frames, _) = await Import(";$FILEVERSION=3.0\n;$COLUMNS=N,O,T,I,L,D\n1 1.500 ER\n2 2.000 DT 0100 1 11\n");
        Assert.True(frames[0].IsError);
        Assert.Equal(0, frames[0].Channel);
        Assert.Equal(1_500_000, frames[0].TimestampNanoseconds);
    }

    [Fact]
    public async Task ErrorCounterRowBecomesControllerStatusMetadata()
    {
        var (frames, health) = await Import(Columns2 + "1 10.000 DT 1 0100 Rx - 1 AA\n2 20.000 EC 1 96 0\n");
        Assert.Single(frames);
        var status = Assert.Single(health.LoggedControllerStatuses!);
        Assert.Equal(20_000_000, status.TimestampNanoseconds);
        Assert.Equal(1, status.Channel);
        Assert.Equal(96, status.TxErrorCounter);
        Assert.Equal(0, status.RxErrorCounter);
        Assert.Equal(0, health.SkippedStatusRows);
    }

    [Fact]
    public async Task StatusRowsAndUnrecognisedLayoutsAreCountedNotSilent()
    {
        var (frames, health) = await Import(Columns2 +
            "1 10.000 DT 1 0100 Rx - 1 AA\n" +
            "2 11.000 ST 1 bus heavy\n" +       // status text is never interpreted
            "3 12.000 EC 1 notanumber\n" +      // counters not recognised
            "4 x ER 1\n" +                      // bad time offset
            "5 13.000 ER nope\n");              // bad bus column
        Assert.Single(frames);
        Assert.Equal(4, health.SkippedStatusRows);
        Assert.Equal(0, health.RejectedRecords);
        Assert.Contains("skipped 4 status row", health.Summary);
        Assert.Contains(health.IssueExamples, i => i.Code == "STATUS_ROWS_SKIPPED" && i.Severity == TraceImportIssueSeverity.Information);
        Assert.False(health.RequiresReview);
    }

    [Fact]
    public async Task MixedRxAndErrorRowsKeepFileOrder()
    {
        var text = Columns2 + string.Concat(Enumerable.Range(0, 20).Select(i =>
            i % 3 == 2 ? $"{i + 1} {i + 10}.000 ER 1 Rx\n" : $"{i + 1} {i + 10}.000 DT 1 0100 Rx - 1 {i:X2}\n"));
        var (frames, health) = await Import(text);
        Assert.Equal(20, frames.Count);
        Assert.Equal(Enumerable.Range(0, 20).Select(i => i % 3 == 2).ToArray(), frames.Select(f => f.IsError).ToArray());
        Assert.Equal(frames.Select(f => f.TimestampNanoseconds).OrderBy(t => t), frames.Select(f => f.TimestampNanoseconds));
        Assert.Equal(Enumerable.Range(1, 20).Select(i => (long)i), frames.Select(f => f.Sequence));
        Assert.Equal(0, health.OutOfOrderTimestamps);
    }

    [Fact]
    public async Task BusErrorDetectorFiresFromTrcErrorRows()
    {
        var text = Columns2 + string.Concat(Enumerable.Range(0, 12).Select(i =>
            FormattableString.Invariant($"{i + 1} {10 + i * 0.5:F3} ER 1 Rx\n"))) + "13 30.000 DT 1 0100 Rx - 1 AA\n";
        var (frames, _) = await Import(text);
        var context = new VehicleEventContext(frames, [], null, VehicleEventContext.DefaultGapThresholdNanoseconds);
        var events = new BusErrorDetector().Detect(context, CancellationToken.None).ToList();
        Assert.Contains(events, e => e.KindId == BusErrorDetector.BurstKind);
    }

    [Fact]
    public void MalformedStatusRowsNeverThrow()
    {
        var random = new Random(7);
        string[] junk = ["ER", "EC", "ST", "1", "-5", "1e999", "NaN", "x", ")", "99999999999999999999", "", "1)", "Rx"];
        for (var i = 0; i < 2000; i++)
        {
            var line = string.Join(' ', Enumerable.Range(0, random.Next(0, 8)).Select(_ => junk[random.Next(junk.Length)]));
            foreach (var columns in new string[]?[] { null, ["N", "O", "T", "B"], ["N", "O", "T", "B", "I", "d", "R", "L", "D"], ["T"] })
                TrcImporter.TryReadStatusRow(line, columns, out _, out _, out _);
        }
    }
}
