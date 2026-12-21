using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis.Insight;

/// <summary>Timestamps at which the trace shows a power or drive cycle ending/starting for every ECU: the start of each
/// drive cycle after the first and every positive ECUReset (0x11) response. Used to end ResponseOnEvent windows.</summary>
public static class RoeCycleBoundaries
{
    public static IReadOnlyList<long> From(DriveCycleModel? cycles, IReadOnlyList<DiagnosticTransaction> transactions)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        var result = new SortedSet<long>();
        if (cycles is not null)
            foreach (var cycle in cycles.Cycles.OrderBy(c => c.StartNanoseconds).Skip(1))
                result.Add(cycle.StartNanoseconds);
        foreach (var t in transactions)
        {
            if (t.Decoded.ServiceId != 0x11 || t.Outcome != DiagnosticOutcome.Positive) continue;
            result.Add(t.EndTimestampNanoseconds);
        }
        return result.ToArray();
    }
}
