using RbgCanInsight.Analysis;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.R3.B5;

public sealed class J1939UdsDiagnosticsTests
{
    private const uint SyntheticPgn = 0xEF00;

    private static byte[] Pad(int length, params byte[] head) =>
        head.Concat(Enumerable.Repeat((byte)0xAA, Math.Max(0, length - head.Length))).ToArray();

    private static J1939Builder Trace()
    {
        var b = new J1939Builder().At(1);
        for (var i = 0; i < 2; i++)
        {
            b.RtsCts(SyntheticPgn, 0xF9, 0x01, Pad(10, 0x22, 0xF1, 0x90)).Advance(20);
            b.RtsCts(SyntheticPgn, 0x01, 0xF9, Pad(12, 0x62, 0xF1, 0x90)).Advance(200);
        }
        return b;
    }

    [Fact]
    public void PgnList_ParsesHexAndReportsErrors()
    {
        var (pgns, errors) = J1939UdsPgnList.Parse("0xEF00, ef00\nzz 1FFFFF");
        Assert.Equal([0xEF00u], pgns);
        Assert.Equal(2, errors.Count);
        Assert.Equal("0x0EF00", J1939UdsPgnList.Format(pgns));
        Assert.Empty(J1939UdsPgnList.Parse(null).Pgns);
    }

    [Fact]
    public void ConfiguredPgn_ProducesLabelledConversationsWithRealFrameIndices()
    {
        var b = Trace();
        var conversations = J1939UdsDiagnostics.Analyze(b.Frames, [SyntheticPgn]);
        Assert.NotEmpty(conversations);
        Assert.All(conversations, c =>
        {
            Assert.EndsWith(J1939UdsDiagnostics.SourceLabel, c.Ecu);
            Assert.NotEmpty(c.FrameIndices);
            Assert.All(c.FrameIndices, i => Assert.InRange(i, 0, b.Frames.Count - 1));
        });
    }

    [Fact]
    public void NoConfiguredPgn_ProducesNothing_AndMergeKeepsExistingOrder()
    {
        var b = Trace();
        Assert.Empty(J1939UdsDiagnostics.Analyze(b.Frames, []));
        var found = J1939UdsDiagnostics.Analyze(b.Frames, [SyntheticPgn]);
        var merged = J1939UdsDiagnostics.Merge(found, found);
        Assert.Equal(found.Count * 2, merged.Count);
        Assert.Equal(Enumerable.Range(1, merged.Count), merged.Select(c => c.Sequence));
    }
}
