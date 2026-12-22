using RbgCanInsight.Analysis;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class TraceSourceRemovalTests
{
    private static readonly string[] Workspace = ["/data/a.asc", "/data/b.asc", "/data/c.asc"];

    [Fact]
    public void DescribeOmitsZeroItemsAndUsesCorrectPlurals()
    {
        var one = new SourceRemovalImpact(Sources: 1, Plots: 1, Watches: 0, DerivedSignals: 1, Markers: 0);
        Assert.Equal("Removed 1 file (a.asc). Also dropped 1 plotted signal, 1 derived signal.",
            one.Describe(["a.asc"]));

        var many = new SourceRemovalImpact(Sources: 2, Plots: 2, Watches: 3, Markers: 5, AnalysisTabs: 1);
        Assert.Equal("Removed 2 files (a.asc, b.asc). Also dropped 2 plotted signals, 3 watched signals, 5 markers, 1 analysis tab.",
            many.Describe(["a.asc", "b.asc"]));
    }

    [Fact]
    public void DescribeWithoutDependentsMentionsOnlyTheFiles()
    {
        Assert.Equal("Removed 1 file.", new SourceRemovalImpact(Sources: 1).Describe());
        Assert.Equal(string.Empty, new SourceRemovalImpact().Describe());
        Assert.False(new SourceRemovalImpact(Sources: 3).HasDependents);
    }

    [Fact]
    public void RemainingKeepsOrderAndIgnoresCaseAndUnknownPaths()
    {
        var remaining = TraceSourceRemoval.Remaining(Workspace, ["/DATA/B.asc", "/data/zzz.asc"]);
        Assert.Equal(["/data/a.asc", "/data/c.asc"], remaining);
        Assert.Equal(["/data/b.asc"], TraceSourceRemoval.Removable(Workspace, ["/DATA/B.asc", "/data/zzz.asc"]));
        Assert.Empty(TraceSourceRemoval.Remaining(Workspace, Workspace));
    }

    [Fact]
    public void ResolveMatchesByKeyAndPathNotByLoggerIndex()
    {
        // After removing file a, b and c shift down one logger index; the same signal on b and c must not swap.
        var wanted = new[]
        {
            new SignalSourceRef("db|ch0|speed", "/data/b.asc"),
            new SignalSourceRef("db|ch0|speed", "/data/c.asc"),
            new SignalSourceRef("db|ch0|rpm", "/data/a.asc")
        };
        var available = new[]
        {
            new SignalSourceRef("db|ch0|speed", "/data/c.asc"),
            new SignalSourceRef("db|ch0|speed", "/data/b.asc")
        };
        Assert.Equal([1, 0, -1], TraceSourceRemoval.Resolve(wanted, available));
    }

    [Fact]
    public void ResolveWithoutAPathNeedsAUniqueKeyAndLostIsSnapshotMinusApplied()
    {
        var unique = TraceSourceRemoval.Resolve(
            [new SignalSourceRef("k", null)], [new SignalSourceRef("k", "/data/a.asc")]);
        Assert.Equal([0], unique);
        var ambiguous = TraceSourceRemoval.Resolve(
            [new SignalSourceRef("k", null)],
            [new SignalSourceRef("k", "/data/a.asc"), new SignalSourceRef("k", "/data/b.asc")]);
        Assert.Equal([-1], ambiguous);
        Assert.Equal(2, TraceSourceRemoval.Lost(5, 3));
        Assert.Equal(0, TraceSourceRemoval.Lost(1, 4));
    }

    [Fact]
    public void SurvivorsDropOnlySignalsOfRemovedFiles()
    {
        var refs = new[]
        {
            new SignalSourceRef("x", "/data/a.asc"), new SignalSourceRef("y", "/data/b.asc"),
            new SignalSourceRef("z", null)
        };
        var kept = TraceSourceRemoval.Survivors(refs, ["/data/a.asc"]);
        Assert.Equal(["y", "z"], kept.Select(item => item.CrossRecordingKey));
    }
}
