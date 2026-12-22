using Xunit;
using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Projects;

namespace RbgCanInsight.Tests.R2.C2;

public sealed class TraceAlignmentTests
{
    private const long Ms = 1_000_000L;

    [Fact]
    public void Anchors_recover_offset_and_drift()
    {
        // Candidate clock: baseline = cand + 2.5 s, plus 50 ppm drift relative to the first anchor.
        var anchors = new List<AlignmentAnchor>();
        for (var i = 0; i < 6; i++)
        {
            var cand = 1_000L * Ms + i * 10_000L * Ms;
            var baseline = cand + 2_500L * Ms + (long)((cand - 1_000L * Ms) * 50e-6);
            anchors.Add(new(baseline, cand));
        }
        var r = TraceAlignment.FromAnchors(anchors)!;
        Assert.InRange(r.OffsetNanoseconds, 2_500L * Ms - 1000, 2_500L * Ms + 1000);
        Assert.InRange(r.DriftPpm, 49.9, 50.1);
        Assert.False(r.LowConfidence);
        Assert.InRange(r.ToBaseline(anchors[4].CandidateNanoseconds) - anchors[4].BaselineNanoseconds, -1000L, 1000L);
    }

    [Fact]
    public void No_anchor_gives_no_result_and_single_anchor_is_low_confidence()
    {
        Assert.Null(TraceAlignment.FromAnchors([]));
        Assert.Null(TraceAlignment.CrossCorrelate([], [1, 2], Ms));
        var one = TraceAlignment.FromAnchors([new(3_000L * Ms, 500L * Ms)])!;
        Assert.Equal(2_500L * Ms, one.OffsetNanoseconds);
        Assert.True(one.LowConfidence);
    }

    [Fact]
    public void Inconsistent_anchors_flag_low_confidence()
    {
        var r = TraceAlignment.FromAnchors([new(1000L * Ms, 0), new(2900L * Ms, 1000L * Ms), new(2000L * Ms, 2000L * Ms), new(9000L * Ms, 3000L * Ms)])!;
        Assert.True(r.LowConfidence);
    }

    [Fact]
    public void Cross_correlation_finds_offset_of_an_irregular_signal()
    {
        var rnd = new Random(7);
        var baseline = new List<long>();
        long t = 0;
        for (var i = 0; i < 400; i++) { t += (5 + rnd.Next(40)) * Ms; baseline.Add(t); }
        var candidate = baseline.Select(x => x - 2_500L * Ms).ToList();
        var r = TraceAlignment.CrossCorrelate(baseline, candidate, 5_000L * Ms)!;
        Assert.InRange(r.OffsetNanoseconds, 2_500L * Ms - Ms, 2_500L * Ms + Ms);
        Assert.False(r.LowConfidence);
    }

    [Fact]
    public void Cross_correlation_of_a_pure_periodic_signal_is_ambiguous()
    {
        var baseline = Enumerable.Range(0, 300).Select(i => i * 100L * Ms).ToList();
        var candidate = baseline.Select(x => x - 1_000L * Ms).ToList();
        var r = TraceAlignment.CrossCorrelate(baseline, candidate, 3_000L * Ms)!;
        Assert.True(r.LowConfidence);
        Assert.Contains("Ambiguous", r.Note);
    }

    [Fact]
    public void Request_anchors_and_diff_use_aligned_time()
    {
        var baseFrames = C2Fixtures.DiagnosticTrace(100);
        var candFrames = C2Fixtures.DiagnosticTrace(100 + 2_500);
        var a = new DiagnosticPrescan(baseFrames, []).UdsTransactions();
        var b = new DiagnosticPrescan(candFrames, []).UdsTransactions();
        var anchors = TraceAlignment.RequestAnchors(a, b, [0x22, 0xF1, 0x90]);
        Assert.Single(anchors);
        var align = TraceAlignment.FromAnchors(anchors)!;
        Assert.Equal(-2_500L * Ms, align.OffsetNanoseconds);
        Assert.Equal(anchors[0].BaselineNanoseconds, align.ToBaseline(anchors[0].CandidateNanoseconds));

        // With the right alignment no start shift is reported; unaligned (wrong) offset is.
        var ok = DiagnosticTraceDiff.Compare(a, b, null, new DiagnosticDiffOptions(Alignment: align));
        Assert.DoesNotContain(ok, f => f.Kind == DiagnosticDiffKind.StartTimeShifted);
        var wrong = align with { OffsetNanoseconds = 0 };
        var bad = DiagnosticTraceDiff.Compare(a, b, null, new DiagnosticDiffOptions(Alignment: wrong));
        Assert.Contains(bad, f => f.Kind == DiagnosticDiffKind.StartTimeShifted);
        Assert.DoesNotContain(DiagnosticTraceDiff.Compare(a, b), f => f.Kind == DiagnosticDiffKind.StartTimeShifted);
    }

    [Fact]
    public void Project_round_trips_alignment_and_old_projects_load_unaligned()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rbg-align-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "p.rbgproj.json");
            var p = new AnalysisProject { Name = "x" };
            p.TraceFiles.Add(new TraceFileRef { Path = "a.asc", External = true, AlignmentOffsetNanoseconds = -2_500L * Ms, AlignmentDriftPpm = 50 });
            p.TraceFiles.Add(new TraceFileRef { Path = "b.asc", External = true });
            ProjectStore.Save(path, p);
            var text = File.ReadAllText(path);
            Assert.Equal(1, AnalysisProject.CurrentSchemaVersion);
            var loaded = ProjectStore.Load(path).Project;
            Assert.Equal(-2_500L * Ms, loaded.TraceFiles[0].AlignmentOffsetNanoseconds);
            Assert.Equal(50, loaded.TraceFiles[0].AlignmentDriftPpm);
            Assert.Null(loaded.TraceFiles[1].AlignmentOffsetNanoseconds);
            Assert.Contains("alignmentOffsetNanoseconds", text, StringComparison.OrdinalIgnoreCase);
        }
        finally { Directory.Delete(dir, true); }
    }
}
