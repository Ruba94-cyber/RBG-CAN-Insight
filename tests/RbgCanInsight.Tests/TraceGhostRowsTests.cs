using RbgCanInsight.Analysis;
using RbgCanInsight.Domain;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class TraceGhostRowsTests
{
    private const long Second = 1_000_000_000L;

    private static CanFrame Frame(uint id, long timeMs, params byte[] payload) =>
        new(0, id, payload, timeMs * 1_000_000L);

    private static int[] Previous(IReadOnlyList<CanFrame> frames) =>
        TraceFrameSelectionIndex.BuildPreviousIndices(frames).Global;

    [Fact]
    public void OpacityFadesLinearlyToZero()
    {
        Assert.Equal(1d, TraceGhostRows.Opacity(0, 2 * Second));
        Assert.Equal(0.75d, TraceGhostRows.Opacity(Second / 2, 2 * Second), 6);
        Assert.Equal(0.5d, TraceGhostRows.Opacity(Second, 2 * Second), 6);
        Assert.Equal(0d, TraceGhostRows.Opacity(2 * Second, 2 * Second));
        Assert.Equal(0d, TraceGhostRows.Opacity(5 * Second, 2 * Second));
    }

    [Fact]
    public void OpacityIsFullForNegativeElapsedAndZeroWhenDisabled()
    {
        Assert.Equal(1d, TraceGhostRows.Opacity(-5, 2 * Second));
        Assert.Equal(0d, TraceGhostRows.Opacity(0, 0));
        Assert.Equal(0d, TraceGhostRows.Opacity(10, -1));
    }

    [Fact]
    public void ChangedPayloadLeavesPreviousFrameAsGhost()
    {
        var frames = new[] { Frame(0x100, 0, 1), Frame(0x100, 1000, 2) };
        var ghost = TraceGhostRows.ForLatest(frames, Previous(frames), 1, 1000 * 1_000_000L + Second / 2, 2 * Second);

        Assert.NotNull(ghost);
        Assert.Equal(0, ghost.Value.FrameIndex);
        Assert.Equal(1, ghost.Value.ParentFrameIndex);
        Assert.Equal(0.75d, ghost.Value.Opacity, 6);
    }

    [Fact]
    public void UnchangedPayloadHasNoGhost()
    {
        var frames = new[] { Frame(0x100, 0, 1), Frame(0x100, 100, 1), Frame(0x100, 200, 1) };
        Assert.Null(TraceGhostRows.ForLatest(frames, Previous(frames), 2, 200 * 1_000_000L, 2 * Second));
    }

    [Fact]
    public void FirstFrameOfAnIdHasNoGhost()
    {
        var frames = new[] { Frame(0x100, 0, 1) };
        Assert.Null(TraceGhostRows.ForLatest(frames, Previous(frames), 0, 0, 2 * Second));
    }

    [Fact]
    public void ZeroDurationDisablesGhosts()
    {
        var frames = new[] { Frame(0x100, 0, 1), Frame(0x100, 10, 2) };
        Assert.Null(TraceGhostRows.ForLatest(frames, Previous(frames), 1, 10 * 1_000_000L, 0));
        Assert.Empty(TraceGhostRows.ForLatestRows(frames, Previous(frames), [1], 10 * 1_000_000L, 0));
    }

    [Fact]
    public void GhostExpiresWhenTraceTimeAdvancesPastTheDuration()
    {
        var frames = new[] { Frame(0x100, 0, 1), Frame(0x100, 100, 2) };
        var previous = Previous(frames);
        var changeTime = 100 * 1_000_000L;

        Assert.NotNull(TraceGhostRows.ForLatest(frames, previous, 1, changeTime + 1999 * 1_000_000L, 2 * Second));
        Assert.Null(TraceGhostRows.ForLatest(frames, previous, 1, changeTime + 2 * Second, 2 * Second));
        Assert.Null(TraceGhostRows.ForLatest(frames, previous, 1, changeTime + 10 * Second, 2 * Second));
    }

    [Fact]
    public void RepeatedIdenticalFramesDoNotRestartTheFade()
    {
        // Payload 2 first appears at 100 ms; identical repeats follow. The fade runs from 100 ms.
        var frames = new[]
        {
            Frame(0x100, 0, 1), Frame(0x100, 100, 2), Frame(0x100, 600, 2), Frame(0x100, 1100, 2)
        };
        var ghost = TraceGhostRows.ForLatest(frames, Previous(frames), 3, 1100 * 1_000_000L, 2 * Second);

        Assert.NotNull(ghost);
        Assert.Equal(0, ghost.Value.FrameIndex);
        Assert.Equal(3, ghost.Value.ParentFrameIndex);
        Assert.Equal(0.5d, ghost.Value.Opacity, 6); // 1000 ms of 2000 ms elapsed since the change
    }

    [Fact]
    public void GhostIsTheLastDifferingFrameOfTheSameIdOnly()
    {
        var frames = new[]
        {
            Frame(0x100, 0, 1), Frame(0x200, 10, 9), Frame(0x100, 20, 2), Frame(0x200, 30, 8), Frame(0x100, 40, 3)
        };
        var ghost = TraceGhostRows.ForLatest(frames, Previous(frames), 4, 40 * 1_000_000L, 2 * Second);

        Assert.NotNull(ghost);
        Assert.Equal(2, ghost.Value.FrameIndex);
        Assert.Equal(4, ghost.Value.ParentFrameIndex);
    }

    [Fact]
    public void ForLatestRowsReturnsOneGhostPerChangedIdInLatestOrder()
    {
        var frames = new[]
        {
            Frame(0x100, 0, 1), Frame(0x200, 10, 5), Frame(0x100, 20, 2), Frame(0x200, 30, 5), Frame(0x300, 40, 7)
        };
        var ghosts = TraceGhostRows.ForLatestRows(frames, Previous(frames), [2, 3, 4], 40 * 1_000_000L, 2 * Second);

        var ghost = Assert.Single(ghosts);
        Assert.Equal(new GhostRow(0, 2, ghost.Opacity), ghost);
        Assert.InRange(ghost.Opacity, 0.98d, 1d);
    }

    [Fact]
    public void DifferentLengthCountsAsDifferentPayload()
    {
        var frames = new[] { Frame(0x100, 0, 1, 2), Frame(0x100, 10, 1, 2, 3) };
        var ghost = TraceGhostRows.ForLatest(frames, Previous(frames), 1, 10 * 1_000_000L, 2 * Second);
        Assert.NotNull(ghost);
        Assert.Equal(0, ghost.Value.FrameIndex);
    }

    [Fact]
    public void GhostOfALargerTraceIsStillFoundAfterManyIdenticalFrames()
    {
        var frames = new List<CanFrame> { Frame(0x100, 0, 1) };
        for (var i = 1; i <= 40; i++) frames.Add(Frame(0x100, i, 2));
        var ghost = TraceGhostRows.ForLatest(frames, Previous(frames), 40, 40 * 1_000_000L, 2 * Second);
        Assert.NotNull(ghost);
        Assert.Equal(0, ghost.Value.FrameIndex);
    }
}
