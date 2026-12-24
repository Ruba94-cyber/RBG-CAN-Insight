using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.FaultTests;
using RbgCanInsight.Cli;
using RbgCanInsight.Dbc;
using RbgCanInsight.DiagData;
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

    private static readonly DidCatalog KwpCatalog = new("K", "ECU", "k.cdd", [],
        Services: [new DiagnosticServiceDefinition(0x21, null, null, "Read", "Read", "", "ECU", "k.cdd")]);

    /// <summary>One DTC test: fault at 1000 ms, limit 500 ms, removed at 1600 ms; one reading every 100 ms.</summary>
    private static FaultReactionResult DtcRun(string dtc, params (uint Response, byte[] Before, byte[] After, int From)[] ecus)
    {
        var row = $"1;1;R;M;1;5;300;500;0;PASS;;;DTC;500;1000;1600;1600;R;M;;;;0;0;{dtc};1;0;1;1;0;0;0;500;0;500;0;0;0;0;1;0;0";
        var report = FaultTestReport.Parse("dtc", "loop;test;requirement;message;fault;\n" + row);
        var frames = new List<CanFrame>();
        for (var ms = 0; ms <= 2000; ms += 100)
            foreach (var (id, before, after, from) in ecus)
            {
                var at = (ms + (id - 0x7E8) * 20) * 1_000_000L;
                frames.Add(new(1, id - 8, before[0] == 0x58 ? [4, 0x18, 0, 0xFF, 0, 0, 0, 0] : [3, 0x19, 2, 0xFF, 0, 0, 0, 0], at));
                var a = ms >= from ? after : before;
                frames.Add(new(1, id, [(byte)a.Length, .. a, .. new byte[7 - a.Length]], at + 5_000_000));
            }
        var kwp = ecus[0].Before[0] == 0x58;
        return new FaultReactionVerifier(frames, [], () => UdsTransactionAnalyzer.Analyze(frames, kwp ? [KwpCatalog] : [])).Verify(report)[0];
    }

    [Fact]
    public void DtcOfAKwp2000EcuIsFound()
    {
        var r = DtcRun("0123", (0x7E8, [0x58, 0], [0x58, 1, 0x01, 0x23, 0x60], 1300));
        Assert.Equal((TraceVerdict.Pass, 305.0), (r.Verdict, r.ReactionMs));
        Assert.Equal(TraceVerdict.Fail, DtcRun("0124", (0x7E8, [0x58, 0], [0x58, 1, 0x01, 0x23, 0x60], 1300)).Verdict);
    }

    [Fact]
    public void AnotherEcuWithoutTheDtcDoesNotDecide()
    {
        byte[] none = [0x59, 2, 0xFF], active = [0x59, 2, 0xFF, 0x01, 0x23, 0x11, 0x09], stored = [0x59, 2, 0xFF, 0x01, 0x23, 0x11, 0x08];
        var r = DtcRun("012311", (0x7E8, none, none, 0), (0x7E9, none, active, 1300));
        Assert.Equal((TraceVerdict.Pass, 325.0), (r.Verdict, r.ReactionMs));
        // Stored but not active is no reaction, as on the bench.
        Assert.Equal(TraceVerdict.Fail, DtcRun("012311", (0x7E8, none, stored, 1300)).Verdict);
        // Read as active only after the limit, although readings without it covered the limit.
        Assert.Equal(TraceVerdict.Fail, DtcRun("012311", (0x7E8, none, active, 1600)).Verdict);
        Assert.Equal(TraceVerdict.Inconclusive, DtcRun("012311", (0x7E8, active, active, 0)).Verdict);
    }

    [Fact]
    public void MultiplexedSignalDoesNotMakeTheMessageMissing()
    {
        const string dbc = "VERSION \"\"\n\nBU_: A\n\nBO_ 291 Msg: 8 A\n SG_ Mux M : 0|8@1+ (1,0) [0|255] \"\" A\n SG_ Sig m1 : 8|8@1+ (1,0) [0|255] \"\" A\n";
        // Msg every 50 ms, page 1 with Sig only every 400 ms; expected: silence of 200 ms.
        var frames = Enumerable.Range(0, 60).Select(i => new CanFrame(1, 291, [(byte)(i % 8 == 0 ? 1 : 0), 5, 0, 0, 0, 0, 0, 0], i * 50_000_000L)).ToArray();
        var row = "1;1;R;M;1;5;0;500;0;FAIL;;;x;500;1000;1500;1500;R;M;;Msg;Sig;0;0;;1;0;1;3;0;0;0;500;0;500;200;0;0;0;1;0;0";
        var report = FaultTestReport.Parse("mux", "loop;test;requirement;message;fault;\n" + row);
        FaultReactionResult Run(CanFrame[] f) => new FaultReactionVerifier(f,
            SignalTimelineBuilder.Build(f, [new DbcDecoder(new DbcParser().Parse("mux", new StringReader(dbc)))]), () => []).Verify(report)[0];

        Assert.Equal(TraceVerdict.Fail, Run(frames).Verdict);
        var silent = Run(frames.Where(f => f.TimestampNanoseconds is < 1_100_000_000 or > 1_450_000_000).ToArray());
        Assert.Equal(TraceVerdict.Pass, silent.Verdict);
        Assert.Equal(250, silent.ReactionMs);
    }

    [Fact]
    public void ToleranceIsThatOfTheExpectedSignal()
    {
        const string dbc = "VERSION \"\"\n\nBU_: A\n\nBO_ 291 Msg: 8 A\n SG_ SpeedMax : 8|8@1+ (100,0) [0|25500] \"\" A\n SG_ Speed : 0|8@1+ (1,0) [0|255] \"\" A\n";
        // Speed goes from 0 to 20 at 1200 ms; expected: Speed > 10. SpeedMax has steps of 100.
        var frames = Enumerable.Range(0, 60).Select(i => new CanFrame(1, 291, [(byte)(i >= 24 ? 20 : 0), 5, 0, 0, 0, 0, 0, 0], i * 50_000_000L)).ToArray();
        var row = "1;1;R;M;1;5;200;500;0;PASS;;;x;500;1000;1500;1500;R;M;;Msg;Speed;0;10;;1;0;1;0;2;0;0;500;0;500;0;0;0;0;1;0;0";
        var report = FaultTestReport.Parse("t", "loop;test;requirement;message;fault;\n" + row);
        var timelines = SignalTimelineBuilder.Build(frames, [new DbcDecoder(new DbcParser().Parse("t", new StringReader(dbc)))]);
        var r = new FaultReactionVerifier(frames, timelines, () => []).Verify(report)[0];
        Assert.Equal((TraceVerdict.Pass, 200.0), (r.Verdict, r.ReactionMs));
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
