using RbgCanInsight.Analysis;
using RbgCanInsight.Domain;
using Xunit;

namespace RbgCanInsight.Tests;

public class TracePresenceTests
{
    private static string Presence(int fromMs, int toMs, int periodMs = 100)
    {
        var frames = new List<CanFrame>();
        for (var ms = fromMs; ms <= toMs; ms += periodMs) frames.Add(new(0, 0x100, [0], ms * 1_000_000L));
        return TraceStatistics.Presence(TraceStatistics.Compute(frames)[0], 0, 10_000_000_000L);
    }

    [Fact]
    public void APeriodicIdentifierSaysWhenItWasMissing()
    {
        Assert.Equal("", Presence(0, 10_000));
        Assert.Equal("Stops at 4.000 s", Presence(0, 4000));
        Assert.Equal("Starts at 5.000 s", Presence(5000, 10_000));
        Assert.Equal("Only from 3.000 s to 4.000 s", Presence(3000, 4000));
    }

    [Fact]
    public void SlowOrRareIdentifiersAreNotFlagged()
    {
        Assert.Equal("", Presence(0, 6000, 2000));
        Assert.Equal("", Presence(3000, 3200));
    }
}
