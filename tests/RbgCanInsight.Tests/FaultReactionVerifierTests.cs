using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.FaultTests;
using RbgCanInsight.Cli;
using RbgCanInsight.Dbc;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>The fixture was produced by the CAPL code of the RBG CANalyzer Suite in its offline interpreter, not on a vehicle.</summary>
public sealed class FaultReactionVerifierTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", "fault_tests", name);
    private static readonly string ReportPath = Fixture("RBG_Report_20261224_132010.csv");

    private static async Task<IReadOnlyList<CanFrame>> FramesAsync() => (await TraceImporter.ReadAllAsync(Fixture("fault_run.asc"))).CanFrames;

    private static IReadOnlyList<FaultReactionResult> Verify(IReadOnlyList<CanFrame> frames, FaultTestReport? report = null, double offset = 0, bool dbc = true)
    {
        var timelines = dbc
            ? SignalTimelineBuilder.Build(frames, [new DbcDecoder(new DbcParser().ParseFile(Fixture("fault_run.dbc")), new DbcDecoderOptions(true))])
            : [];
        return new FaultReactionVerifier(frames, timelines, () => UdsTransactionAnalyzer.Analyze(frames))
            .Verify(report ?? FaultTestReport.Load(ReportPath), offset);
    }

    private static FaultTestReport Edit(Func<string, string> change) => FaultTestReport.Parse("edited", change(File.ReadAllText(ReportPath)));

    [Fact]
    public async Task EveryReactionKindIsMeasuredAgainFromTheFrames()
    {
        var results = Verify(await FramesAsync());

        Assert.Equal([TraceVerdict.Pass, TraceVerdict.Fail, TraceVerdict.Pass, TraceVerdict.Pass, TraceVerdict.Pass], results.Select(r => r.Verdict));
        Assert.All(results, r => Assert.Equal(VerdictComparison.Same, r.Comparison));
        foreach (var r in results.Where(r => r.Verdict == TraceVerdict.Pass))
            Assert.InRange(r.ReactionMs!.Value, r.Run.BenchReactionMs - 20, r.Run.BenchReactionMs + 1);
    }

    [Fact]
    public async Task WrongBenchVerdictIsReportedAsDifferent()
    {
        var report = Edit(t => t.Replace(";300;500;20;PASS;", ";0;500;0;FAIL;"));
        var first = Verify(await FramesAsync(), report)[0];
        Assert.Equal((TraceVerdict.Pass, VerdictComparison.Different), (first.Verdict, first.Comparison));
    }

    [Fact]
    public async Task ReactionLaterThanTheStoredLimitFails()
    {
        // Same recording, stricter limit in the stored test: 300 ms measured, 200 ms allowed.
        var report = Edit(t => t.Replace(";0;0;0;32;500;800;", ";0;0;0;32;200;800;"));
        var first = Verify(await FramesAsync(), report)[0];
        Assert.Equal(TraceVerdict.Fail, first.Verdict);
        Assert.InRange(first.ReactionMs!.Value, 280, 301);
    }

    [Fact]
    public async Task MissingEvidenceNeverBecomesAVerdict()
    {
        var frames = await FramesAsync();
        Assert.Equal(TraceVerdict.NotVerifiable, Verify(frames, dbc: false)[0].Verdict);
        Assert.All(Verify(frames, offset: 1e6), r => Assert.Equal(TraceVerdict.NotVerifiable, r.Verdict));
        Assert.All(Verify([]), r => Assert.Equal(TraceVerdict.NotVerifiable, r.Verdict));

        // Recording cut 50 ms after the second fault: its limit is 100 ms.
        var cut = Verify(frames.Where(f => f.TimestampNanoseconds < 2_050_000_000).ToArray());
        Assert.Equal(TraceVerdict.Pass, cut[0].Verdict);
        Assert.DoesNotContain(cut.Skip(1), r => r.Verdict is TraceVerdict.Pass or TraceVerdict.Fail);
    }

    [Fact]
    public async Task ShiftedRecordingNeedsTheOffset()
    {
        var shifted = (await FramesAsync()).Select(f => new CanFrame(f.Channel, f.Identifier, f.GetPayload(), f.TimestampNanoseconds + 7_000_000_000, f.Flags)).ToArray();
        Assert.All(Verify(shifted, offset: 7000), r => Assert.Equal(VerdictComparison.Same, r.Comparison));
    }

    [Fact]
    public async Task ReportOfAnOlderSuiteIsShownWithoutVerdict()
    {
        var old = Edit(t => string.Join('\n', t.Split('\n').Select(l => string.Join(';', l.Split(';').Take(13)))));
        Assert.False(old.HasTimes);
        Assert.All(Verify(await FramesAsync(), old), r => Assert.Equal(VerdictComparison.NotComparable, r.Comparison));
    }

    [Fact]
    public void ReportIsRecognisedByContent()
    {
        Assert.True(FaultTestReport.IsReport(ReportPath));
        Assert.False(FaultTestReport.IsReport(Fixture("fault_run.asc")));
        Assert.Throws<InvalidDataException>(() => FaultTestReport.Parse("x", "time;id;data\n1;2;3"));
        Assert.Equal(1, FaultTestReport.Parse("x", "loop;test;requirement;message;fault;\nbroken line").SkippedLines);
    }

    [Fact]
    public async Task CommandLineWritesTheTable()
    {
        var output = Path.Combine(Path.GetTempPath(), "fault-check-" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            using var o = new StringWriter();
            using var e = new StringWriter();
            var code = await CliCommands.RunAsync(["fault-check", Fixture("fault_run.asc"), ReportPath, output, "--dbc", Fixture("fault_run.dbc")], o, e);
            Assert.Equal(1, code); // one test failed on the bench and in the recording
            Assert.Contains("5 confirmed, 0 different", o.ToString());
            Assert.Equal(6, File.ReadAllLines(output).Length);
        }
        finally { File.Delete(output); }
    }
}
