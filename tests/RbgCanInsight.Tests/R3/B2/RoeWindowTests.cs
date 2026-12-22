using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B3.B3TestSupport;

namespace RbgCanInsight.Tests.R3.B2;

public sealed class RoeWindowTests
{
    private static byte[] H(string hex) => Convert.FromHexString(hex.Replace(" ", ""));

    private static TraceBuilder Setup(byte window, out long setupNs)
    {
        var t = new TraceBuilder().At(0);
        t.UdsExchange(Req, Resp, H($"86 01 {window:X2} 08 19 02 08"), H($"C6 01 01 {window:X2} 08 19 02 08")).Advance(20);
        t.UdsExchange(Req, Resp, H($"86 05 {window:X2}"), H($"C6 05 00 {window:X2}")).Advance(20);
        setupNs = Transactions(t)[0].EndTimestampNanoseconds;
        return t;
    }

    private static TraceBuilder Event(TraceBuilder t) => t.IsoTp(Resp, Req, H("59 02 FF 12 34 56 29")).Advance(50);

    [Fact]
    public void InfiniteWindowNeverExpires()
    {
        var t = Setup(0x02, out var s0);
        Event(t);
        var report = ResponseOnEventTracker.Analyze(Transactions(t), [s0 + 10_000_000_000]);
        var setup = Assert.Single(report.Setups);
        Assert.Equal(RoeWindowKind.Infinite, setup.WindowKind);
        Assert.False(setup.WindowExpired);
        Assert.Null(setup.WindowDeadlineNanoseconds);
        Assert.Empty(report.WindowFindings);
        Assert.False(report.Events[0].AfterWindow);
    }

    [Fact]
    public void CurrentCycleWithoutBoundaryIsNotEvaluated()
    {
        var t = Setup(0x03, out _);
        Event(t);
        var report = ResponseOnEventTracker.Analyze(Transactions(t));
        var setup = Assert.Single(report.Setups);
        Assert.Equal(RoeWindowKind.CurrentCycle, setup.WindowKind);
        Assert.False(setup.WindowExpired);
        Assert.Contains("not evaluated", setup.WindowNote);
        Assert.Empty(report.WindowFindings);
        Assert.Equal(RoeLinkStatus.Linked, report.Events[0].Status);
    }

    [Fact]
    public void CurrentCycleExpiresAtFirstBoundaryAndLaterResponseIsAFinding()
    {
        var t = Setup(0x03, out var s0);
        Event(t);
        var boundary = Transactions(t).Max(x => x.EndTimestampNanoseconds) + 1_000_000;
        t.Advance(100);
        Event(t);
        var report = ResponseOnEventTracker.Analyze(Transactions(t), [boundary]);
        var setup = Assert.Single(report.Setups);
        Assert.True(setup.WindowExpired);
        Assert.Equal(boundary, setup.WindowDeadlineNanoseconds);
        Assert.Equal(2, report.Events.Count);
        Assert.False(report.Events[0].AfterWindow);
        Assert.True(report.Events[1].AfterWindow);
        var finding = Assert.Single(report.WindowFindings);
        Assert.Equal("ROE-WINDOW-001", finding.RuleId);
        Assert.Contains("after window", finding.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(s0 < boundary);
    }

    [Fact]
    public void CurrentAndNextCycleNeedsTwoBoundaries()
    {
        var t = Setup(0x04, out var s0);
        Event(t);
        var one = ResponseOnEventTracker.Analyze(Transactions(t), [s0 + 1_000]);
        Assert.False(one.Setups[0].WindowExpired);
        var two = ResponseOnEventTracker.Analyze(Transactions(t), [s0 + 1_000, s0 + 2_000]);
        Assert.True(two.Setups[0].WindowExpired);
        Assert.Equal(s0 + 2_000, two.Setups[0].WindowDeadlineNanoseconds);
    }

    [Fact]
    public void BoundaryBeforeSetupIsIgnored()
    {
        var t = Setup(0x03, out var s0);
        var report = ResponseOnEventTracker.Analyze(Transactions(t), [s0 - 5]);
        Assert.False(report.Setups[0].WindowExpired);
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0x01)]
    [InlineData(0x05)]
    [InlineData(0x08)]
    [InlineData(0xFF)]
    public void UnknownValueStaysUnevaluatedEvenWithBoundaries(byte window)
    {
        var t = Setup(window, out var s0);
        Event(t);
        var report = ResponseOnEventTracker.Analyze(Transactions(t), [s0 + 1, s0 + 2, s0 + 3]);
        var setup = Assert.Single(report.Setups);
        Assert.Equal(RoeWindowKind.Unknown, setup.WindowKind);
        Assert.False(setup.WindowExpired);
        Assert.Contains("unknown unit", setup.WindowNote);
        Assert.Empty(report.WindowFindings);
    }

    [Fact]
    public void StoppedBeforeTheBoundaryNeverExpires()
    {
        var t = Setup(0x03, out _);
        t.UdsExchange(Req, Resp, H("86 00 02"), H("C6 00 00 02")).Advance(20);
        var boundary = Transactions(t).Max(x => x.EndTimestampNanoseconds) + 1_000_000;
        var report = ResponseOnEventTracker.Analyze(Transactions(t), [boundary]);
        Assert.False(report.Setups[0].WindowExpired);
    }

    [Fact]
    public void TableNeverMapsAValueToSeconds()
    {
        // Self-test of the (unverified) table: every byte maps to a kind, only 02..04 are decodable, none yields a duration.
        for (var b = 0; b <= 255; b++)
        {
            var kind = RoeWindow.Classify((byte)b);
            Assert.Equal(b is >= 2 and <= 4, kind is RoeWindowKind.Infinite or RoeWindowKind.CurrentCycle or RoeWindowKind.CurrentAndNextCycle);
        }
        Assert.Null(RoeWindow.BoundariesUntilExpiry(RoeWindowKind.Infinite));
        Assert.Null(RoeWindow.BoundariesUntilExpiry(RoeWindowKind.Unknown));
        Assert.Equal(1, RoeWindow.BoundariesUntilExpiry(RoeWindowKind.CurrentCycle));
        Assert.Equal(2, RoeWindow.BoundariesUntilExpiry(RoeWindowKind.CurrentAndNextCycle));
    }

    [Fact]
    public void StateLaneShowsExpiryOnlyWhenProven()
    {
        var t = Setup(0x03, out var s0);
        var tx = Transactions(t);
        var changes = new List<DiagnosticStateChange>
        {
            new(tx[0].Endpoint.Ecu, DiagnosticStateChangeKind.ResponseOnEventChanged, s0, 0x05, [], "start")
        };
        var none = EcuStateLanes.Build(changes, ResponseOnEventTracker.Analyze(tx));
        Assert.DoesNotContain(none, s => s.State.Contains("expired"));
        var proven = EcuStateLanes.Build(changes, ResponseOnEventTracker.Analyze(tx, [s0 + 1_000]));
        Assert.Contains(proven, s => s.Lane == EcuStateLaneKind.ResponseOnEvent && s.State == "Response on event window expired" && s.StartNanoseconds == s0 + 1_000);
        Assert.Equal(EcuStateLanes.Build(changes).Count, none.Count);
    }

    [Fact]
    public void AnOlderInfiniteSetupStillCoversAResponseAfterANewerWindowExpired()
    {
        var t = Setup(0x02, out _);
        t.UdsExchange(Req, Resp, H("86 01 03 08 19 02 08"), H("C6 01 01 03 08 19 02 08")).Advance(20);
        var boundary = Transactions(t).Max(x => x.EndTimestampNanoseconds) + 1_000_000;
        t.Advance(100);
        Event(t);
        var report = ResponseOnEventTracker.Analyze(Transactions(t), [boundary]);
        Assert.Empty(report.WindowFindings);
        Assert.Equal(0, Assert.Single(report.Events).SetupId);
        Assert.False(report.Events[0].AfterWindow);
    }

    [Fact]
    public void ResettingAnotherEcuDoesNotExpireTheWindow()
    {
        var t = Setup(0x03, out _);
        t.UdsExchange(Req2, Resp2, H("11 01"), H("51 01")).Advance(100);
        Event(t);
        var report = Report(t);
        Assert.False(Assert.Single(report.ResponseOnEvent!.Setups).WindowExpired);
    }

    [Fact]
    public void TheReportStateLanesShowTheExpiredWindow()
    {
        var t = Setup(0x03, out _);
        t.UdsExchange(Req, Resp, H("11 01"), H("51 01")).Advance(100);
        Event(t);
        var report = Report(t);
        Assert.True(Assert.Single(report.ResponseOnEvent!.Setups).WindowExpired);
        Assert.Contains(report.StateSegments, s => s.State == "Response on event window expired");
    }

    private static DiagnosticInsightReport Report(TraceBuilder t)
    {
        var frames = t.ToFrames();
        var transactions = UdsTransactionAnalyzer.Analyze(frames);
        return DiagnosticInsightBuilder.Build(frames, DiagnosticConversationBuilder.Build(frames, transactions), transactions, null);
    }

    [Fact]
    public void CancellationIsHonoured()
    {
        var t = Setup(0x03, out _);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => ResponseOnEventTracker.Analyze(Transactions(t), [1L], cts.Token));
    }
}
