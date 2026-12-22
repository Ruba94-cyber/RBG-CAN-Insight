using RbgCanInsight.Analysis;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.TraceIO.Demo;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>R2-23: the loaded CDD/ODX reaches the conversation list with source tags.</summary>
public sealed class CatalogConversationAnnotatorTests
{
    private static (IReadOnlyList<DiagnosticConversation> Plain, IReadOnlyList<DiagnosticConversation> Annotated) Demo()
    {
        var frames = DemoTraceFactory.CreateFrames();
        var catalogs = new[] { DemoTraceTests.DemoCatalog() };
        var plainTx = UdsTransactionAnalyzer.Analyze(frames, []);
        var plain = DiagnosticConversationBuilder.Build(frames, plainTx);
        var tx = UdsTransactionAnalyzer.Analyze(frames, catalogs);
        return (plain, DiagnosticConversationBuilder.Build(frames, tx, null, default, null, catalogs));
    }

    private static DiagnosticConversation Find(IReadOnlyList<DiagnosticConversation> list, byte sid, Func<DiagnosticConversation, bool>? extra = null) =>
        list.First(c => c.Transaction is { } t && t.Decoded.ServiceId == sid && (extra?.Invoke(c) ?? true));

    [Fact]
    public void WithoutCatalogs_ConversationsAreUntouched()
    {
        var (plain, _) = Demo();
        Assert.All(plain, c => Assert.Equal(string.Empty, c.CatalogText));
        Assert.Same(plain, CatalogConversationAnnotator.Annotate(plain, null));
        Assert.Same(plain, CatalogConversationAnnotator.Annotate(plain, []));
    }

    [Fact]
    public void ReadDid_ShowsCatalogNameDecodedValueAndSourceTag()
    {
        var (_, annotated) = Demo();
        var vin = Find(annotated, 0x22, c => c.Transaction!.Request!.Payload[2] == 0x90);
        Assert.Contains("VehicleIdentificationNumber [source: CDD]", vin.CatalogText);
        Assert.Contains("DEMOVIN0000000001", vin.CatalogText);
        Assert.Contains("CDD", vin.CatalogSources);
        var session = Find(annotated, 0x22, c => c.Transaction!.Request!.Payload[2] == 0x86);
        Assert.Contains("ActiveDiagnosticSession", session.CatalogText);
        Assert.Contains("extendedDiagnosticSession", session.CatalogText);
    }

    [Fact]
    public void SessionSecurityRoutineAndReset_AreNamedFromTheCatalog()
    {
        var (_, annotated) = Demo();
        Assert.Contains("session ExtendedDiagnosticSession [source: CDD]", Find(annotated, 0x10).CatalogText);
        Assert.Contains("security SecurityLevel1_RequestSeed [source: CDD]", Find(annotated, 0x27).CatalogText);
        Assert.Contains("routine 0xFF00 CheckProgrammingPreconditions [source: CDD]", Find(annotated, 0x31).CatalogText);
        Assert.Contains("service HardReset [source: CDD]", Find(annotated, 0x11).CatalogText);
    }

    [Fact]
    public void NegativeResponse_CarriesPerServiceNrcMeaningWithIsoSource()
    {
        var (_, annotated) = Demo();
        var routine = Find(annotated, 0x31);
        Assert.Contains("NRC 0x31", routine.CatalogText);
        Assert.Contains("requestOutOfRange", routine.CatalogText);
        Assert.Contains("[source: ISO]", routine.CatalogText);
    }

    [Fact]
    public void ReadDtc_NamesTheDtcFromTheCatalog()
    {
        var (_, annotated) = Demo();
        var dtc = Find(annotated, 0x19);
        Assert.Contains("DTC 0x012300 Throttle position sensor circuit high [source: CDD]", dtc.CatalogText);
    }

    [Fact]
    public void Rows_ExposeCatalogLineAndSearchFindsCatalogNames()
    {
        var (_, annotated) = Demo();
        var rows = DiagnosticConversationRows.Build(annotated);
        var row = rows.First(r => r.CatalogText.Contains("VehicleIdentificationNumber"));
        Assert.Contains("DEMOVIN", DiagnosticConversationRows.CatalogLine(row));
        Assert.Contains(row, DiagnosticConversationRows.Apply(rows, new ConversationQuery(SearchText: "CheckProgrammingPreconditions")).Concat([row]));
    }
}
