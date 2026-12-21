using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.TraceIO.Demo;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>R2-23: the AI export carries catalog-sourced names with source tags and keeps identifier redaction.</summary>
public sealed class AiExportCatalogTests
{
    private static readonly DateTime Fixed = new(2035, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static string Export(bool withCatalog, bool redact = true)
    {
        var frames = DemoTraceFactory.CreateFrames();
        IReadOnlyList<RbgCanInsight.DiagData.DidCatalog> catalogs = withCatalog ? [DemoTraceTests.DemoCatalog()] : [];
        var services = VehicleEventServicesComposer.Compose(null, null, catalogs, null);
        return AiTraceContextExport.Build(new AiTraceContextInput(frames,
            [new AiTraceSourceInfo("demo.asc", "ASC", frames.Count)], [], "RBG CAN Insight", "1.0.0", Fixed,
            DiagnosticsSeed: new AiDiagnosticsSeed(catalogs, services)),
            new AiTraceContextOptions(RedactIdentifiers: redact));
    }

    [Fact]
    public void ConversationsAndDtcStories_CarryCatalogNamesWithSourceTags()
    {
        var text = Export(true);
        Assert.Contains("Catalog-sourced interpretation", text);
        Assert.Contains("routine 0xFF00 CheckProgrammingPreconditions [source: CDD]", text);
        Assert.Contains("session ExtendedDiagnosticSession [source: CDD]", text);
        Assert.Contains("Catalog description: Throttle position sensor circuit high [source: CDD]", text);
        Assert.Contains("VehicleIdentificationNumber [source: CDD]", text);
    }

    [Fact]
    public void WithoutCatalog_NoCatalogSectionsAppear()
    {
        var text = Export(false);
        Assert.DoesNotContain("Catalog-sourced interpretation", text);
        Assert.DoesNotContain("[source: CDD]", text);
    }

    [Fact]
    public void Redaction_HidesTheDecodedIdentificationValueInTheCatalogReading()
    {
        var redacted = Export(true, redact: true);
        Assert.DoesNotContain("DEMOVIN0000000001", redacted);
        var open = Export(true, redact: false);
        Assert.Contains("DEMOVIN0000000001", open);
    }
}
