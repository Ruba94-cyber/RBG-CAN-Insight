using RbgCanInsight.Analysis.Reports;
using RbgCanInsight.TraceIO.Demo;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>R2-23: the HTML/PDF report model carries catalog readings with source tags, redacted on request.</summary>
public sealed class ReportCatalogReadingTests
{
    private static DiagnosticReportModel Build(bool catalog, bool redact = false)
    {
        var frames = DemoTraceFactory.CreateFrames();
        var data = DiagnosticReportData.Compute(frames, catalog ? [DemoTraceTests.DemoCatalog()] : []);
        return DiagnosticReportBuilder.Build(new DiagnosticReportInput("demo.asc", frames, data),
            new DiagnosticReportOptions { Redact = redact });
    }

    private static string Text(DiagnosticReportModel model) =>
        string.Join("\n", model.Sections.SelectMany(s => s.Tables).SelectMany(t => t.Headers.Append(t.Caption).Concat(t.Rows.SelectMany(r => r))));

    [Fact]
    public void WithCatalog_SectionsShowTaggedNames()
    {
        var text = Text(Build(true));
        Assert.Contains("Catalog-sourced interpretation", text);
        Assert.Contains("routine 0xFF00 CheckProgrammingPreconditions [source: CDD]", text);
        Assert.Contains("Throttle position sensor circuit high [source: CDD]", text);
        Assert.Contains("VehicleIdentificationNumber [source: CDD]", text);
    }

    [Fact]
    public void WithoutCatalog_ReportIsUnchanged()
    {
        var text = Text(Build(false));
        Assert.DoesNotContain("Catalog-sourced", text);
        Assert.DoesNotContain("Catalog description", text);
        Assert.DoesNotContain("[source:", text);
    }

    [Fact]
    public void Redaction_HidesTheVinInTheCatalogReading()
    {
        Assert.DoesNotContain("DEMOVIN0000000001", Text(Build(true, redact: true)));
        Assert.Contains("DEMOVIN0000000001", Text(Build(true, redact: false)));
    }
}
