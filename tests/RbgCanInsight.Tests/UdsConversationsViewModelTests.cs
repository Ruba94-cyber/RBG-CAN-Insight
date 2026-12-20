using RbgCanInsight.Analysis;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class UdsConversationsViewModelTests
{
    private static DiagnosticRecognition Rec(RecognitionConfidence c, RecognitionProtocol p = RecognitionProtocol.Uds) =>
        new(c, p, RecognitionAddressing.Normal, "reason " + c);

    private static DiagnosticConversation Conv(
        int seq, long ms, string service = "ReadDataByIdentifier", string ecu = "ECU 1", string subject = "DID 0xF190",
        ConversationOutcomeKind kind = ConversationOutcomeKind.Ok, string outcome = "OK",
        RecognitionConfidence conf = RecognitionConfidence.Confirmed,
        RecognitionProtocol proto = RecognitionProtocol.Uds, byte? nrc = null, string? nrcName = null,
        int frame = 0, DiagnosticTransaction? t = null) =>
        new(seq, ms * 1_000_000, proto, ecu, service, subject, outcome, Rec(conf, proto), [frame], t, kind, nrc, nrcName);

    private static IReadOnlyList<DiagnosticConversation> Sample() =>
    [
        Conv(1, 10, frame: 0),
        Conv(2, 20, service: "ReadDTCInformation", subject: "2 DTC(s)", frame: 1),
        Conv(3, 30, kind: ConversationOutcomeKind.Negative, outcome: "Negative: requestOutOfRange", nrc: 0x31,
            nrcName: "requestOutOfRange", conf: RecognitionConfidence.Probable, frame: 2),
        Conv(4, 40, service: "Mode 01", ecu: "ECU 0", subject: "Engine speed", proto: RecognitionProtocol.Obd, frame: 3),
        Conv(5, 50, service: "DM1", ecu: "SA 0x00", subject: "DM1: 1 active DTC(s)", proto: RecognitionProtocol.J1939Dm, frame: 4),
        Conv(6, 60, kind: ConversationOutcomeKind.NoResponse, outcome: "No response",
            conf: RecognitionConfidence.Hypothetical, frame: 5),
        Conv(7, 70, kind: ConversationOutcomeKind.Malformed, outcome: "Malformed", frame: 6),
        Conv(8, 80, kind: ConversationOutcomeKind.SuppressedResponse, outcome: "No response expected", frame: 7),
    ];

    private static IReadOnlyList<DiagnosticConversationRow> Rows(Func<int, string?>? src = null) =>
        DiagnosticConversationRows.Build(Sample(), src);

    private static int[] Seqs(IEnumerable<DiagnosticConversationRow> rows) => rows.Select(r => r.Sequence).ToArray();

    [Fact]
    public void PresetChoicesMatchSpec() =>
        Assert.Equal(["All", "Problems", "DTC", "DID reads"], DiagnosticConversationRows.PresetChoices);

    [Theory]
    [InlineData(0, ConversationPreset.All)]
    [InlineData(1, ConversationPreset.Problems)]
    [InlineData(2, ConversationPreset.Dtc)]
    [InlineData(3, ConversationPreset.DidReads)]
    [InlineData(-1, ConversationPreset.All)]
    [InlineData(99, ConversationPreset.All)]
    public void PresetAtMapsIndex(int index, ConversationPreset expected) =>
        Assert.Equal(expected, DiagnosticConversationRows.PresetAt(index));

    [Fact]
    public void AllKeepsEverythingInOrder() =>
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], Seqs(DiagnosticConversationRows.Apply(Rows(), new ConversationQuery())));

    [Fact]
    public void ProblemsKeepsOnlyNegativeNoResponseMalformed() =>
        Assert.Equal([3, 6, 7], Seqs(DiagnosticConversationRows.Apply(Rows(), new(Preset: ConversationPreset.Problems))));

    [Fact]
    public void DtcKeepsReadDtcAndJ1939Dm() =>
        Assert.Equal([2, 5], Seqs(DiagnosticConversationRows.Apply(Rows(), new(Preset: ConversationPreset.Dtc))));

    [Fact]
    public void DidReadsKeepsReadDataByIdentifier() =>
        Assert.Equal([1, 3, 6, 7, 8], Seqs(DiagnosticConversationRows.Apply(Rows(), new(Preset: ConversationPreset.DidReads))));

    [Theory]
    [InlineData(RecognitionProtocol.Uds, new[] { 1, 2, 3, 6, 7, 8 })]
    [InlineData(RecognitionProtocol.Obd, new[] { 4 })]
    [InlineData(RecognitionProtocol.J1939Dm, new[] { 5 })]
    [InlineData(RecognitionProtocol.Kwp, new int[0])]
    public void ProtocolFilter(RecognitionProtocol protocol, int[] expected) =>
        Assert.Equal(expected, Seqs(DiagnosticConversationRows.Apply(Rows(), new(Protocol: protocol))));

    [Theory]
    [InlineData(ConversationOutcomeKind.Ok, new[] { 1, 2, 4, 5 })]
    [InlineData(ConversationOutcomeKind.Negative, new[] { 3 })]
    [InlineData(ConversationOutcomeKind.NoResponse, new[] { 6 })]
    [InlineData(ConversationOutcomeKind.SuppressedResponse, new[] { 8 })]
    [InlineData(ConversationOutcomeKind.Orphan, new int[0])]
    public void OutcomeFilter(ConversationOutcomeKind kind, int[] expected) =>
        Assert.Equal(expected, Seqs(DiagnosticConversationRows.Apply(Rows(), new(Outcome: kind))));

    [Theory]
    [InlineData(RecognitionConfidence.Hypothetical, 8)]
    [InlineData(RecognitionConfidence.Probable, 7)]
    [InlineData(RecognitionConfidence.Confirmed, 6)]
    public void CertaintyMinimumKeepsThatLevelAndBetter(RecognitionConfidence min, int count) =>
        Assert.Equal(count, DiagnosticConversationRows.Apply(Rows(), new(MinimumConfidence: min)).Count);

    [Fact]
    public void FiltersCombine() =>
        Assert.Equal([3, 7], Seqs(DiagnosticConversationRows.Apply(Rows(), new(
            Preset: ConversationPreset.Problems, Protocol: RecognitionProtocol.Uds,
            MinimumConfidence: RecognitionConfidence.Probable))));

    [Theory]
    [InlineData("engine", new[] { 4 })]
    [InlineData("OUTOFRANGE", new[] { 3 })]
    [InlineData("  sa 0x00 ", new[] { 5 })]
    [InlineData("nothing-matches", new int[0])]
    public void SearchTextIsCaseInsensitiveAndTrimmed(string text, int[] expected) =>
        Assert.Equal(expected, Seqs(DiagnosticConversationRows.Apply(Rows(), new(SearchText: text))));

    [Fact]
    public void BlankSearchDoesNotNarrow() =>
        Assert.Equal(8, DiagnosticConversationRows.Apply(Rows(), new(SearchText: "   ")).Count);

    [Fact]
    public void SortByTimeDescending() =>
        Assert.Equal([8, 7, 6, 5, 4, 3, 2, 1], Seqs(DiagnosticConversationRows.Apply(Rows(), new(SortDescending: true))));

    [Fact]
    public void SortByProtocolIsStableWithinGroup() =>
        Assert.Equal([1, 2, 3, 6, 7, 8, 4, 5],
            Seqs(DiagnosticConversationRows.Apply(Rows(), new(SortColumn: ConversationSortColumn.Protocol))));

    [Fact]
    public void SortByCertaintyAscendingPutsHypotheticalFirst()
    {
        var rows = DiagnosticConversationRows.Apply(Rows(), new(SortColumn: ConversationSortColumn.Certainty));
        Assert.Equal(6, rows[0].Sequence);
        Assert.Equal(3, rows[1].Sequence);
    }

    [Fact]
    public void SortByEcuIsCaseInsensitiveText()
    {
        var rows = DiagnosticConversationRows.Apply(Rows(), new(SortColumn: ConversationSortColumn.Ecu));
        Assert.Equal("ECU 0", rows[0].Ecu);
        Assert.Equal("SA 0x00", rows[^1].Ecu);
    }

    [Theory]
    [MemberData(nameof(AllSortColumns))]
    public void EverySortColumnKeepsAllRows(ConversationSortColumn column)
    {
        Assert.Equal(8, DiagnosticConversationRows.Apply(Rows(), new(SortColumn: column)).Count);
        Assert.Equal(8, DiagnosticConversationRows.Apply(Rows(), new(SortColumn: column, SortDescending: true)).Count);
    }

    public static IEnumerable<object[]> AllSortColumns() =>
        Enum.GetValues<ConversationSortColumn>().Select(c => new object[] { c });

    [Fact]
    public void EmptyInputGivesEmptyResult() =>
        Assert.Empty(DiagnosticConversationRows.Apply(DiagnosticConversationRows.Build([]), new()));

    [Fact]
    public void ProtocolColumnText()
    {
        var rows = Rows();
        Assert.Equal("UDS", rows[0].ProtocolText);
        Assert.Equal("OBD-II", rows[3].ProtocolText);
        Assert.Equal("J1939 DM", rows[4].ProtocolText);
    }

    [Fact]
    public void NrcTextShowsCodeAndName()
    {
        var row = Rows()[2];
        Assert.Equal("0x31 requestOutOfRange", row.NrcText);
        Assert.Equal(string.Empty, Rows()[0].NrcText);
    }

    [Fact]
    public void NrcWithoutNameStillShowsCode()
    {
        var c = Conv(1, 1, kind: ConversationOutcomeKind.Negative, nrc: 0x7A);
        Assert.Equal("0x7A unknown", DiagnosticConversationRows.BuildRow(c, null).NrcText);
    }

    [Theory]
    [InlineData(RecognitionConfidence.Confirmed, "\u2713 Confirmed")]
    [InlineData(RecognitionConfidence.Probable, "\u25D0 Probable")]
    [InlineData(RecognitionConfidence.Hypothetical, "? Hypothetical")]
    public void BadgeAndReasonAreForwarded(RecognitionConfidence conf, string badge)
    {
        var row = DiagnosticConversationRows.BuildRow(Conv(1, 1, conf: conf), null);
        Assert.Equal(badge, row.BadgeText);
        Assert.Equal("reason " + conf, row.ReasonText);
    }

    [Fact]
    public void TimeTextIsSecondsWithMicroseconds() =>
        Assert.Equal("0.010000", Rows()[0].TimeText);

    [Fact]
    public void TimingIsDashWithoutTransaction() =>
        Assert.Equal("\u2014", Rows()[0].TimingText);

    [Fact]
    public void SourceUsesResolvedNameAndFallsBack()
    {
        Assert.Equal("Current recording", Rows()[0].SourceText);
        Assert.Equal("logger-a.asc", Rows(i => "logger-a.asc")[0].SourceText);
    }

    [Fact]
    public void SourceNeverShowsRawSessionKey()
    {
        var key = SessionReferenceKey.Format(Path.Combine(Path.GetTempPath(), "rbg-demo-root"), "session-1");
        var text = Rows(_ => key)[0].SourceText;
        Assert.DoesNotContain("rbgsession", text, StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(text));
    }

    [Fact]
    public void RegisteredSessionNameIsUsed()
    {
        SourceDisplayName.ClearRegistered();
        try
        {
            var key = SessionReferenceKey.Format(Path.Combine(Path.GetTempPath(), "rbg-demo-root"), "session-2");
            SourceDisplayName.Register(key, "Demo device / session 2");
            Assert.Equal("Demo device / session 2", Rows(_ => key)[0].SourceText);
        }
        finally { SourceDisplayName.ClearRegistered(); }
    }

    [Fact]
    public void ConversationWithoutFramesHasUnknownSource()
    {
        var c = Conv(1, 1) with { FrameIndices = [] };
        var row = DiagnosticConversationRows.BuildRow(c, _ => "x");
        Assert.Equal("Source unknown", row.SourceText);
        Assert.Equal(-1, row.FirstFrameIndex);
    }

    [Fact]
    public void FirstFrameIndexIsFirstEvidenceFrame() =>
        Assert.Equal(2, Rows()[2].FirstFrameIndex);

    [Fact]
    public void NoResponseHasEmptyResponseText() =>
        Assert.Equal(string.Empty, Rows()[5].ResponseText);

    [Fact]
    public void SummaryTextCounts()
    {
        var rows = Rows();
        Assert.Equal("8 conversations \u00B7 3 with problems", DiagnosticConversationRows.SummaryText(rows, 8));
        Assert.StartsWith("3 of 8 shown", DiagnosticConversationRows.SummaryText(rows, 3));
        Assert.Contains("No diagnostic conversations", DiagnosticConversationRows.SummaryText([], 0));
    }

    // ---- end to end with the real builder on synthetic frames

    private static CanFrame Std(uint id, byte[] data, long ms) => new(0, id, data, ms * 1_000_000, CanFrameFlags.None);

    [Fact]
    public void RealUdsExchangeBecomesRowWithRequestResponseAndTiming()
    {
        CanFrame[] frames =
        [
            Std(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 100),
            Std(0x7E8, [0x03, 0x7F, 0x22, 0x31, 0, 0, 0, 0], 112),
        ];
        var conversations = DiagnosticConversationBuilder.Build(frames, UdsTransactionAnalyzer.Analyze(frames));
        var row = Assert.Single(DiagnosticConversationRows.Build(conversations, _ => "demo.asc"));
        Assert.Equal("UDS", row.ProtocolText);
        Assert.Equal("0x31 requestOutOfRange", row.NrcText);
        Assert.Contains("Negative", row.OutcomeText);
        Assert.NotEqual("\u2014", row.TimingText);
        Assert.EndsWith(" ms", row.TimingText);
        Assert.False(string.IsNullOrWhiteSpace(row.RequestText));
        Assert.Equal("\u2713 Confirmed", row.BadgeText);
        Assert.Equal("demo.asc", row.SourceText);
        Assert.Equal(
            [row.Sequence],
            Seqs(DiagnosticConversationRows.Apply([row], new(Preset: ConversationPreset.Problems))));
    }
}
