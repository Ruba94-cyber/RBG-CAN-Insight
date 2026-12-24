using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Analysis.Reports;
using RbgCanInsight.Dbc;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class DtcHistoryAndExchangeTests
{
    private static DiagnosticReportData Compute(IReadOnlyList<CanFrame> frames) => DiagnosticReportData.Compute(frames);

    [Fact]
    public void J1939FaultsAppearInTheDtcHistoryWithTheirFailureMode()
    {
        var frames = new TraceBuilder().At(1000).Dm1(0x00, 110, 4).Advance(1000).Dm1NoFaults(0x00).ToFrames();

        var row = Assert.Single(DtcStoryRow.Build(Compute(frames).Insight.DtcStories));

        Assert.Equal("J1939", row.Protocol);
        Assert.Equal("SA 0x00", row.Ecu);
        Assert.Equal("SPN 110 FMI 4", row.Code);
        Assert.Contains(row.Story.Steps, s => s.Kind == DtcStoryStepKind.Deactivated);
        Assert.Equal("FMI 4: Voltage below normal or shorted to low source (SAE J1939-73)", row.DescriptionText);
        Assert.Equal(frames.Count, new DiagnosticPrescan(frames, []).DtcStories()[0].FrameIndices.Count);
    }

    [Fact]
    public void TheSameSourceAddressOnTwoBusesIsTwoEcus()
    {
        var frames = new TraceBuilder().At(1000).Dm1(0x00, 110, 4).Advance(10).OnChannel(1).Dm1(0x00, 110, 4).ToFrames();

        var stories = Compute(frames).Insight.DtcStories;

        Assert.Equal(["SA 0x00 (CAN 1)", "SA 0x00 (CAN 2)"], stories.Select(s => s.Ecu).Order().ToArray());
    }

    [Fact]
    public void AConversationExplainsTheNegativeResponseAndThePendingWait()
    {
        var frames = new TraceBuilder().At(1000)
            .Frame(0x7E0, [0x03, 0x22, 0xF1, 0x90])
            .FrameThen(20, 0x7E8, [0x03, 0x7F, 0x22, 0x78])
            .FrameThen(500, 0x7E8, [0x03, 0x7F, 0x22, 0x33])
            .ToFrames();

        var conversation = Assert.Single(Compute(frames).Conversations);

        Assert.Equal("security access is needed first and was not unlocked",
            DiagnosticConversationRows.NrcMeaning(conversation));
        Assert.StartsWith("ECU asked to wait 1 time(s) (response pending); final answer after ",
            DiagnosticConversationRows.PendingText(conversation));
    }

    [Fact]
    public void TheDtcReportListsTheSignalsThatChangedAroundTheFirstReport()
    {
        var database = new DbcParser().Parse("engine", new StringReader(
            "BO_ 256 EngineData: 8 ECM\n SG_ Voltage : 0|8@1+ (1,0) [0|255] \"V\" ECM\n"));
        var frames = new TraceBuilder().At(1000).Frame(0x100, [24])
            .FrameThen(500, 0x100, [17]).At(1600).Dm1(0x00, 110, 4).ToFrames();
        var input = new DiagnosticReportInput("t.asc", frames, Compute(frames))
        {
            Signals = SignalTimelineBuilder.Build(frames, [database])
        };

        var model = DiagnosticReportBuilder.Build(input, new DiagnosticReportOptions { DtcOnly = true });

        Assert.Equal(["summary", "identity", "dtc", "dtc-signals", "dtc-exchanges", "appendix"],
            model.Sections.Select(s => s.Id).ToArray());
        var change = Assert.Single(model.Sections.Single(s => s.Id == "dtc-signals").Tables[0].Rows);
        Assert.Contains("EngineData.Voltage", change[3]);
        Assert.Equal("24 -> 17 V", change[4]);
        Assert.StartsWith("-", change[5]);
    }

    [Fact]
    public void TheDtcReportSaysWhenNoSignalCanBeCompared()
    {
        var frames = new TraceBuilder().At(1000).Dm1(0x00, 110, 4).ToFrames();

        var model = DiagnosticReportBuilder.Build(new DiagnosticReportInput("t.asc", frames, Compute(frames)),
            new DiagnosticReportOptions { DtcOnly = true });

        var section = model.Sections.Single(s => s.Id == "dtc-signals");
        Assert.Empty(section.Tables);
        Assert.Contains("no DBC loaded", section.Paragraphs[0]);
    }
}
