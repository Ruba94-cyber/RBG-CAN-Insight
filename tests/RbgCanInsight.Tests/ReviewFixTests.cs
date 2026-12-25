using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.FaultTests;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Analysis.Reports;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.DiagData;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class ReviewFixTests
{
    private const uint Dm3 = 0xFECC, Dm11 = 0xFED3;

    private static TraceBuilder Request(TraceBuilder t, byte target, uint pgn) =>
        t.Advance(100).Frame(0x18EA00F9u | (uint)target << 8, [(byte)pgn, (byte)(pgn >> 8), (byte)(pgn >> 16)], extended: true);

    private static TraceBuilder Ack(TraceBuilder t, byte from, uint pgn) =>
        t.Advance(50).Frame(0x18E8FF00u | from, [0, 0xFF, 0xFF, 0xFF, 0xF9, (byte)pgn, (byte)(pgn >> 8), (byte)(pgn >> 16)], extended: true);

    private static IReadOnlyList<DtcStory> Stories(IReadOnlyList<CanFrame> frames, Func<int, int>? sourceAt = null) =>
        DtcLifecycleBuilder.Build(J1939DmLifecycle.StoryObservations(frames, sourceAt)).Stories;

    [Fact]
    public void Dm3DoesNotClearACodeThatIsStillActive()
    {
        var t = new TraceBuilder().At(1000).Dm1(0, 110, 4);
        Ack(Request(t, 0, Dm3), 0, Dm3).Advance(500).Dm1(0, 110, 4);

        var story = Assert.Single(Stories(t.ToFrames()));

        Assert.Equal(0, story.ClearCount);
        Assert.DoesNotContain(story.Steps, s => s.Kind == DtcStoryStepKind.Cleared);
    }

    [Fact]
    public void ACodeStillListedAfterDm11IsActiveAgainAndLaterDeactivates()
    {
        var t = new TraceBuilder().At(1000).Dm1(0, 110, 4);
        Ack(Request(t, 0, Dm11), 0, Dm11).Advance(500).Dm1(0, 110, 4).Advance(1000).Dm1NoFaults(0);

        var story = Assert.Single(Stories(t.ToFrames()));

        Assert.Equal((1, 1), (story.ClearCount, story.ReappearCount));
        Assert.Equal(DtcStoryStepKind.Deactivated, story.Steps[^1].Kind);
    }

    [Fact]
    public void TwoLoggersAreTwoEcusAlsoInTheReportData()
    {
        var frames = new TraceBuilder().At(1000).Dm1(0, 110, 4).Advance(10).Dm1(0, 110, 4).ToFrames();
        Func<int, int> sourceAt = i => i;
        var prescan = new DiagnosticPrescan(frames, [], sourceAt);

        var insight = DiagnosticInsightBuilder.Build(frames, prescan.Conversations(), prescan.UdsTransactions(), null, sourceAt: sourceAt);

        Assert.Equal(["SA 0x00 (Logger 1)", "SA 0x00 (Logger 2)"], insight.DtcStories.Select(s => s.Ecu).Order().ToArray());
    }

    [Fact]
    public void AnUnansweredGlobalDm11TouchesOnlyItsOwnBus()
    {
        var t = new TraceBuilder().At(1000).Dm1(0, 110, 4).OnChannel(1).Advance(10).Dm1(0, 110, 4);
        Request(t.OnChannel(0), 0xFF, Dm11);

        var stories = Stories(t.ToFrames());

        Assert.Single(stories.Single(s => s.Ecu.Contains("CAN 1")).Steps, s => s.Kind == DtcStoryStepKind.ClearUnconfirmed);
        Assert.False(stories.Single(s => s.Ecu.Contains("CAN 2")).ClearResultUnknown);
    }

    private static readonly DidCatalog Kwp = new("K", "ECU", "k.cdd", [],
        Services: [new DiagnosticServiceDefinition(0x21, null, null, "Read", "Read", "", "ECU", "k.cdd")]);

    private static IReadOnlyList<DtcStory> KwpStories(params (byte[] Request, byte[] Response)[] exchanges)
    {
        var t = new TraceBuilder().At(1000);
        foreach (var (request, response) in exchanges)
            t.Advance(100).Frame(0x7E0, [(byte)request.Length, .. request]).Advance(5).Frame(0x7E8, [(byte)response.Length, .. response]);
        return DtcLifecycleBuilder.Build(DtcObservationSources.FromUds(UdsTransactionAnalyzer.Analyze(t.ToFrames(), [Kwp]))).Stories;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void SupportedDtcListsAreNotFaults(byte mode) =>
        Assert.Empty(KwpStories(([0x18, mode, 0xFF, 0x00], [0x58, 1, 0x01, 0x23, 0x00])));

    [Fact]
    public void AStatusQueryNeitherStartsAStoryNorMakesACodeReappear()
    {
        (byte[], byte[]) query = ([0x17, 0x01, 0x23], [0x57, 1, 0x01, 0x23, 0x00]);
        Assert.Empty(KwpStories(query));

        var story = Assert.Single(KwpStories(([0x18, 0, 0xFF, 0x00], [0x58, 1, 0x01, 0x23, 0x60]),
            ([0x14, 0xFF, 0x00], [0x54, 0xFF, 0x00]), query));
        Assert.Equal((1, 0), (story.ClearCount, story.ReappearCount));
    }

    private const string Head = "loop;test;requirement;message;fault;changed_frames;reaction_ms;limit_ms;recovery_ms;verdict;remark;signal;expected;start_ms;fault_ms;removed_ms;end_ms;" +
        "test_requirement;test_message;test_signal;reaction_message;reaction_signal;forced_value;expected_value;dtc;fault_type;from_byte;every_nth;reaction_kind;" +
        "comparison;spn;fmi;reaction_limit_ms;recovery_limit_ms;before_ms;silence_ms;delay_ms;on_frames;off_frames;loops;checksum;checksum_byte\n";

    private static FaultTestReport Report(string verdict, int ms, int limit = 500, int forced = 0, int from = 1, int nth = 1) =>
        FaultTestReport.Parse("r", Head +
            $"1;1;R;EEC1;2;20;{ms};{limit};0;{verdict};;EngineSpeed;x;1000;1250;1560;1610;R;EEC1;EngineSpeed;CCVS1;ParkingBrake;{forced};1;;2;{from};{nth};0;0;;;{limit};0;;;;;;;;\n");

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(0, 2, 1)]
    [InlineData(0, 1, 2)]
    public void AnotherForcedValueFirstByteOrEveryNthIsAnotherTest(int forced, int from, int nth) =>
        Assert.Equal(BaselineChange.New, FaultBaselineComparer.Compare(Report("PASS", 100, forced: forced, from: from, nth: nth), Report("PASS", 100)).Tests[1].Change);

    [Fact]
    public void AnOlderReportWithoutThoseColumnsStillCompares()
    {
        var old = FaultTestReport.Parse("old", "loop;test;requirement;message;fault;\n1;1;R;EEC1;2;20;100;500;0;PASS;;EngineSpeed;x\n");
        Assert.Equal(BaselineChange.Unchanged, FaultBaselineComparer.Compare(Report("PASS", 100), old).Tests[1].Change);
    }

    [Theory]
    [InlineData("PASS", 100)]
    [InlineData("FAIL", 0)]
    public void AChangedLimitIsNeitherWorseNorBetter(string verdict, int ms) =>
        Assert.Equal("LimitChanged", FaultBaselineComparer.Compare(Report(verdict, ms, limit: 300), Report("PASS", 100)).Tests[1].Change.ToString());

    [Fact]
    public void SignalsAroundATimeBeforeZeroDoNotFail() =>
        Assert.Empty(NearbySignalChangeFinder.FindAround([], null, 0, -1_000_000_000L));

    [Fact]
    public void AnAllZeroDm1EndsTheActiveCode()
    {
        var frames = new TraceBuilder().At(1000).Dm1(0, 110, 4).Advance(1000).Frame(0x18FECA00, new byte[8], extended: true).ToFrames();

        Assert.Equal(DtcStoryStepKind.Deactivated, Assert.Single(Stories(frames)).Steps[^1].Kind);
    }

    [Fact]
    public void TheOlderSpnFormatIsSaid()
    {
        var frames = new TraceBuilder().At(1000).Frame(0x18FECA00, [0x40, 0xFF, 110, 0, 4, 0x81, 0xFF, 0xFF], extended: true).ToFrames();

        Assert.Contains("SPN may be in an older format", Assert.Single(Stories(frames)).Steps[0].Text);
    }
}
