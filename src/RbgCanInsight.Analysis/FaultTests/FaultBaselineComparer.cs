namespace RbgCanInsight.Analysis.FaultTests;

public enum BaselineChange { Worse, Slower, Unchanged, Faster, Fixed, NotComparable, New, LimitChanged }

/// <summary>One test of today's report against the same test of an earlier one. Milliseconds are the slowest reaction of all loops.</summary>
public sealed record BaselineTest(int Test, BaselineChange Change, string? PreviousVerdict, long? PreviousMs, long? CurrentMs)
{
    public long? DeltaMs => CurrentMs - PreviousMs;
}

/// <summary>Result of the comparison: by test number of today's report, and the earlier tests that were not run today.</summary>
public sealed record BaselineComparison(string Name, IReadOnlyDictionary<int, BaselineTest> Tests, IReadOnlyList<FaultTestRun> NotRun)
{
    public int Count(BaselineChange change) => Tests.Values.Count(t => t.Change == change);
}

/// <summary>Compares two reports of the bench, for example before and after a software update of the ECU. Tests are matched by what
/// they do (requirement, disturbed signal, fault, expected reaction), not by their number: the list may have changed in between.</summary>
public static class FaultBaselineComparer
{
    /// <summary>The bench measures in steps of 10 ms and asks about DTCs every 100 ms: smaller differences mean nothing.</summary>
    public const long SignalToleranceMs = 20;
    public const long DtcToleranceMs = 110;

    private sealed record Outcome(string Key, int Test, FaultTestRun First, string Verdict, long? WorstMs);

    public static BaselineComparison Compare(FaultTestReport current, FaultTestReport previous)
    {
        var earlier = Outcomes(previous).GroupBy(o => o.Key).ToDictionary(g => g.Key, g => g.ToList());
        var tests = new Dictionary<int, BaselineTest>();
        foreach (var now in Outcomes(current))
        {
            Outcome? before = null;
            if (earlier.TryGetValue(now.Key, out var candidates))
            {
                var stimulus = now.First.Stimulus;
                before = candidates.FirstOrDefault(c => c.First.Stimulus == stimulus)
                    ?? candidates.FirstOrDefault(c => c.First.Stimulus is null || stimulus is null);
                if (before is not null) candidates.Remove(before);
            }
            tests[now.Test] = new BaselineTest(now.Test, Judge(now, before), before?.Verdict, before?.WorstMs, now.WorstMs);
        }
        return new BaselineComparison(previous.Name, tests, earlier.Values.SelectMany(q => q).OrderBy(o => o.Test).Select(o => o.First).ToArray());
    }

    private static BaselineChange Judge(Outcome now, Outcome? before)
    {
        if (before is null) return BaselineChange.New;
        // Another limit makes another judgement: neither worse nor better.
        if (now.First.LimitMs != before.First.LimitMs ||
            now.First.Definition is { } a && before.First.Definition is { } b && a.RecoveryLimitMs != b.RecoveryLimitMs)
            return BaselineChange.LimitChanged;
        if (now.Verdict == "INCONCLUSIVE" || before.Verdict == "INCONCLUSIVE") return BaselineChange.NotComparable;
        if (now.Verdict != before.Verdict) return now.Verdict == "PASS" ? BaselineChange.Fixed : BaselineChange.Worse;
        if (now.WorstMs is not { } ms || before.WorstMs is not { } old) return BaselineChange.Unchanged;
        var tolerance = Math.Max(now.First.Definition?.Kind == FaultReactionKind.Dtc ? DtcToleranceMs : SignalToleranceMs, old / 10);
        return ms - old > tolerance ? BaselineChange.Slower : old - ms > tolerance ? BaselineChange.Faster : BaselineChange.Unchanged;
    }

    // One failed loop makes the test fail; it passes only when every loop passed: the rule of the report itself.
    private static IEnumerable<Outcome> Outcomes(FaultTestReport report) => report.Runs.GroupBy(r => r.Test).OrderBy(g => g.Key).Select(g =>
    {
        var first = g.First();
        var verdict = g.Any(r => r.BenchVerdict == "FAIL") ? "FAIL" : g.All(r => r.BenchVerdict == "PASS") ? "PASS" : "INCONCLUSIVE";
        return new Outcome(string.Join('\u001f', first.Requirement, first.Message, first.Signal, first.FaultType, first.Expected),
            g.Key, first, verdict, verdict == "PASS" ? g.Max(r => r.BenchReactionMs) : null);
    });
}
