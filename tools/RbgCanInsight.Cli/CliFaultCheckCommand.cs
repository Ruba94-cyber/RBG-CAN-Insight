using System.Globalization;
using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.FaultTests;
using RbgCanInsight.Dbc;
using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Cli;

public static partial class CliCommands
{
    /// <summary>Fault reactions of a bench report, measured again from the recording.</summary>
    private static async Task<int> FaultCheckAsync(string[] rest, TextWriter o, CancellationToken ct)
    {
        var (pos, opts) = Parse(rest, 3, 3, ["--dbc", "--catalog", "--offset-ms"], multi: ["--dbc", "--catalog"], flags: []);
        var offset = 0.0;
        if (opts.TryGetValue("--offset-ms", out var text) &&
            (!double.TryParse(text[0], NumberStyles.Float, Inv, out offset) || !double.IsFinite(offset) || Math.Abs(offset) > 1e10))
            throw new UsageException("--offset-ms needs a number.");
        var report = FaultTestReport.Load(pos[1]);
        var trace = await LoadTraceAsync(pos[0], opts.GetValueOrDefault("--dbc"), opts.GetValueOrDefault("--catalog"), null, ct);
        // Exact identifiers first; J1939 databases usually name another source address, so the PGN decides there.
        var seen = trace.Frames.Where(f => !f.IsError).Select(f => (f.Identifier, f.IsExtended)).Distinct().ToArray();
        var decoders = trace.Databases.Select(d => new DbcDecoder(d, new DbcDecoderOptions(
            !seen.Any(id => id.IsExtended && d.TryGetMessage(id.Identifier, true, out _))))).ToArray();
        var timelines = SignalTimelineBuilder.Build(trace.Frames, decoders, ct);
        var results = new FaultReactionVerifier(trace.Frames, timelines, () => UdsTransactionAnalyzer.Analyze(trace.Frames, trace.Catalogs), ct)
            .Verify(report, offset, ct);
        var table = new ReportTable("Loop", "Test", "Requirement", "Fault", "Expected", "Limit [ms]", "Bench", "Bench [ms]",
            "Recording", "Recording [ms]", "Recovery [ms]", "Comparison", "Fault frame", "Reaction frame", "Remark");
        foreach (var r in results)
            table.Add(r.Run.Loop, r.Run.Test, r.Run.Requirement, $"{r.Run.FaultText}: {r.Run.Message} {r.Run.Signal}".Trim(), r.Run.Expected,
                r.Run.LimitMs, r.Run.BenchVerdict, r.Run.BenchReactionMs, r.Verdict, r.ReactionMs?.ToString("F3", Inv), r.RecoveryMs?.ToString("F3", Inv),
                r.Comparison, FrameNo(r.FaultFrame ?? -1), FrameNo(r.ReactionFrame ?? -1), r.Remark);
        await WriteTableAsync(pos[2], table, ct);
        int Count(VerdictComparison c) => results.Count(r => r.Comparison == c);
        await o.WriteLineAsync($"fault-check: {results.Count} runs, {Count(VerdictComparison.Same)} confirmed, {Count(VerdictComparison.Different)} different, {Count(VerdictComparison.NotComparable)} not comparable.");
        return results.Any(r => r.Comparison == VerdictComparison.Different || r.Verdict == TraceVerdict.Fail) ? 1 : 0;
    }
}
