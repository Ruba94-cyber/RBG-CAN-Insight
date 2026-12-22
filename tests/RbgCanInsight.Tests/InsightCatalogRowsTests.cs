using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.TraceIO.Demo;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>R2-23: catalog names reach the Events &amp; Diagnostics rows (events, DTC stories, identity, state, security,
/// conformance) with source tags, and nothing changes without a catalog.</summary>
public sealed class InsightCatalogRowsTests
{
    private static (DiagnosticInsightReport Plain, DiagnosticInsightReport WithCatalog) Reports()
    {
        var frames = DemoTraceFactory.CreateFrames();
        var catalogs = new[] { DemoTraceTests.DemoCatalog() };
        var plainTx = UdsTransactionAnalyzer.Analyze(frames, []);
        var plain = DiagnosticInsightBuilder.Build(frames, DiagnosticConversationBuilder.Build(frames, plainTx), plainTx, null);
        var tx = UdsTransactionAnalyzer.Analyze(frames, catalogs);
        var conversations = DiagnosticConversationBuilder.Build(frames, tx, null, default, null, catalogs);
        return (plain, DiagnosticInsightBuilder.Build(frames, conversations, tx, null, default, null, null, catalogs));
    }

    [Fact]
    public void WithoutCatalog_RowsCarryNoCatalogText()
    {
        var (plain, _) = Reports();
        Assert.True(plain.Catalog.IsEmpty);
        var list = new VehicleEventList();
        list.SetEvents(plain.Events, plain.Catalog);
        Assert.All(list.All, r => Assert.Equal("", r.CatalogText));
        Assert.All(DtcStoryRow.Build(plain.DtcStories, null, plain.Catalog), r => Assert.Equal("", r.CatalogText));
    }

    [Fact]
    public void DtcStory_ShowsTheCatalogDescriptionAndTag()
    {
        var (_, report) = Reports();
        var row = Assert.Single(DtcStoryRow.Build(report.DtcStories, null, report.Catalog), r => r.Story.Code == 0x012300);
        Assert.Equal("Throttle position sensor circuit high [source: CDD]", row.CatalogText);
        Assert.Contains("Catalog: Throttle position sensor circuit high [source: CDD]", row.DetailText);
    }

    [Fact]
    public void Events_ForUdsFramesCarryTheConversationCatalogText()
    {
        var (_, report) = Reports();
        var list = new VehicleEventList();
        list.SetEvents(report.Events, report.Catalog);
        var withText = list.All.Where(r => r.CatalogText.Length > 0).ToArray();
        Assert.NotEmpty(withText);
        Assert.Contains(withText, r => r.CatalogText.Contains("routine 0xFF00 CheckProgrammingPreconditions [source: CDD]"));
        Assert.Contains("Catalog:", withText[0].DetailText);
        Assert.NotEmpty(VehicleEventList.Apply(list.All, 0, 0, "CheckProgrammingPreconditions"));
    }

    [Fact]
    public void Identity_UsesTheCatalogNameForTheVinDid()
    {
        var (_, report) = Reports();
        var cards = EcuIdentityCard.Build(report.Identities, false, report.Catalog);
        var vin = cards.SelectMany(c => c.Lines).First(l => l.Did.Equals("0xF190", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("VehicleIdentificationNumber [source: CDD]", vin.DisplayName);
        var plain = EcuIdentityCard.Build(report.Identities, false).SelectMany(c => c.Lines).First(l => l.Did.Equals("0xF190", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(plain.Name, plain.DisplayName);
    }

    [Fact]
    public void StateLanes_NameSessionAndSecurityFromTheCatalog()
    {
        var (_, report) = Reports();
        var rows = StateLaneRow.Build(report.StateSegments, report.TraceEndNanoseconds, report.Catalog);
        Assert.Contains(rows, r => r.Lane == "Session" && r.StateDisplay.Contains("ExtendedDiagnosticSession [source: CDD]"));
        Assert.Equal("ExtendedDiagnosticSession [source: CDD]", report.Catalog.StateText(EcuStateLaneKind.Session, "Extended session (0x03)"));
        Assert.Equal("SecurityLevel1_RequestSeed [source: CDD]", report.Catalog.StateText(EcuStateLaneKind.Security, "Unlocked level 0x01"));
        Assert.Equal("", report.Catalog.StateText(EcuStateLaneKind.Communication, "Rx and Tx enabled"));
    }

    [Fact]
    public void Security_AttemptLevelIsNamed()
    {
        var (_, report) = Reports();
        var row = Assert.Single(SecurityAttemptRow.Build(report.Security, report.Catalog));
        Assert.Equal("SecurityLevel1_RequestSeed [source: CDD]", row.LevelName);
    }

    [Fact]
    public void Conformance_WithCatalogMapsFramesToConversationText()
    {
        var (_, report) = Reports();
        var frame = report.Transactions.First(t => t.Decoded.ServiceId == 0x31).FrameIndices[0];
        var finding = new ConformanceRow(ConformanceSource.Uds, "CNF-X", "t", RbgCanInsight.Analysis.Events.VehicleEventSeverity.Info,
            "ECU", "SID 0x31", "m", "c", 0, 1, [frame]);
        var row = Assert.Single(ConformanceRows.WithCatalog([finding], report.Catalog));
        Assert.Contains("CheckProgrammingPreconditions [source: CDD]", row.CatalogText);
        Assert.Contains("Catalog:", row.DetailText);
        Assert.Same(ConformanceRows.WithCatalog([finding], InsightCatalogContext.Empty)[0], finding);
    }
}
