using System.Diagnostics;
using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using Xunit;

namespace RbgCanInsight.Tests.R4.B;

/// <summary>R4-11: seeded random captures (diagnostic identifiers mixed with noise, CAN FD lengths, duplicate and
/// non-monotonic time stamps, channels 0..7) through the whole diagnostic pipeline. Properties: no exception, finishes well
/// inside the time budget, every finding and event points at an existing frame, and two runs agree exactly.</summary>
public sealed class WholePipelineRandomTraceTests
{
    private sealed record Outcome(string Digest, int Transactions, int Conversations, int Events, int Findings);

    private static Outcome RunPipeline(List<CanFrame> frames, bool withCatalogs)
    {
        var catalogs = withCatalogs ? FuzzSupport.Catalogs() : [];
        var prescan = new DiagnosticPrescan(frames, catalogs);
        var transactions = prescan.UdsTransactions();
        var conversations = prescan.Conversations();
        var stories = prescan.DtcStories();
        var identities = prescan.Identities();
        var digest = new List<string>();
        var count = frames.Count;

        void Check(IEnumerable<int> indices, string what)
        {
            foreach (var i in indices)
                Assert.True(i >= 0 && i < count, $"{what}: frame index {i} outside 0..{count - 1}");
        }

        foreach (var t in transactions)
        {
            Check(t.FrameIndices, $"transaction {t.Sequence}");
            digest.Add($"T{t.Sequence}|{t.Outcome}|{t.Decoded.ServiceId:X2}|{t.StartTimestampNanoseconds}|{string.Join(',', t.FrameIndices)}");
        }
        foreach (var c in conversations)
        {
            Check(c.FrameIndices, $"conversation {c.Sequence}");
            digest.Add($"C{c.Sequence}|{c.Service}|{c.OutcomeKind}|{c.Subject}");
        }
        foreach (var s in stories)
        {
            Check(s.FrameIndices, "dtc story");
            digest.Add($"S{s.Ecu}|{s.CodeText}|{s.Steps.Count}");
        }
        digest.Add("I" + identities.Count);

        var findings = 0;
        var conformance = UdsConformanceChecker.Check(transactions);
        foreach (var f in conformance) { Check(f.FrameIndices, "conformance " + f.RuleId); digest.Add("F" + f.RuleId + f.Message); }
        var spec = SpecConformanceChecker.Check(transactions, catalogs);
        foreach (var f in spec.Findings) { Check(f.FrameIndices, "spec " + f.RuleId); digest.Add("P" + f.RuleId + f.Message); }
        var auth = AuthenticationAnalyzer.Analyze(transactions);
        foreach (var f in auth.Findings) { Check(f.FrameIndices, "auth " + f.RuleId); digest.Add("A" + f.RuleId + f.Message); }
        var transfer = UdsTransferAnalyzer.Analyze(transactions);
        foreach (var f in transfer.Findings) { Check(f.FrameIndices, "transfer " + f.RuleId); digest.Add("X" + f.RuleId + f.Message); }
        findings += conformance.Count + spec.Findings.Count + auth.Findings.Count + transfer.Findings.Count;
        var isoTp = IsoTpConformanceAnalyzer.Analyze(frames);
        foreach (var f in isoTp.Findings) { Check(f.FrameIndices, "isotp " + f.RuleId); digest.Add("N" + f.RuleId + f.Message); }
        findings += isoTp.Findings.Count;

        var services = VehicleEventServices.Empty.With(prescan);
        if (withCatalogs) services = services.With(new SpecConformanceCatalogs(catalogs));
        var context = new VehicleEventContext(frames, conversations, services: services);
        var run = VehicleEventPipeline.Default.RunDetailed(context);
        Assert.Empty(run.Failures); // a detector that throws is isolated by the pipeline; random input must not trigger that
        foreach (var e in run.Events)
        {
            Check(e.FrameIndices, $"event {e.KindId}");
            digest.Add($"E{e.KindId}|{e.TimestampNanoseconds}|{e.Description}|{string.Join(',', e.FrameIndices)}");
        }
        return new Outcome(string.Join("\n", digest), transactions.Count, conversations.Count, run.Events.Count, findings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RandomTraces_ThroughEveryStage_AreSafeBoundedAndDeterministic(bool withCatalogs)
    {
        var watch = Stopwatch.StartNew();
        int transactions = 0, conversations = 0, events = 0, findings = 0;
        for (var seed = 0; seed < 14; seed++)
        {
            var frames = FrameFuzz.RandomTrace(new Random(47000 + seed), 700);
            var first = RunPipeline(frames, withCatalogs);
            var second = RunPipeline(frames, withCatalogs);
            Assert.Equal(first.Digest, second.Digest);
            transactions += first.Transactions;
            conversations += first.Conversations;
            events += first.Events;
            findings += first.Findings;
        }
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"pipeline too slow: {watch.Elapsed}");
        // Guard against a generator that stops exercising the stages.
        Assert.True(transactions > 0, "no UDS transactions were formed");
        Assert.True(conversations > 0, "no conversations were built");
        Assert.True(events > 0, "no vehicle events were produced");
    }

    [Fact]
    public void ExtremeTraces_EmptySingleFrameAndAllIdenticalTimestamps_AreHandled()
    {
        RunPipeline([], false);
        RunPipeline([new CanFrame(0, 0x7E0, [0x02, 0x10, 0x01], 5)], true);
        var identical = Enumerable.Range(0, 300)
            .Select(i => new CanFrame(i % 8, i % 2 == 0 ? 0x7E0u : 0x7E8u, [0x03, 0x22, 0xF1, (byte)i], 1_000, sequence: i + 1))
            .ToList();
        RunPipeline(identical, true);
        var reversed = Enumerable.Range(0, 300)
            .Select(i => new CanFrame(0, i % 2 == 0 ? 0x7E0u : 0x7E8u, i % 2 == 0 ? [0x02, 0x3E, 0x00] : [0x02, 0x7E, 0x00], 1_000_000L - i * 1000L, sequence: i + 1))
            .ToList();
        RunPipeline(reversed, false);
    }
}
