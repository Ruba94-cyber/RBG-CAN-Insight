using System.Text.RegularExpressions;
using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Reports;
using RbgCanInsight.TraceIO.Demo;
using Xunit;

namespace RbgCanInsight.Tests.R3.B6;

/// <summary>Regression test kept from the removal of the legacy view-model HTML report (R3-33): the facts the legacy
/// "Offline UDS Analysis" section stated (transaction count, DTC count, finding count) must still be stated by the
/// report model that every writer renders, on the same synthetic demo trace.</summary>
public sealed class ReportParityTests
{
    private static string Normalise(string html) =>
        Regex.Replace(Regex.Replace(html, "<[^>]+>", " "), @"\s+", " ").Trim();

    [Fact]
    public void ModelStatesTheFactsTheLegacyReportStated()
    {
        var frames = DemoTraceFactory.CreateFrames();
        var catalogs = new[] { DemoTraceTests.DemoCatalog() };
        var data = DiagnosticReportData.Compute(frames, catalogs);
        var prescan = new DiagnosticPrescan(frames, catalogs);

        // Legacy facts, computed the way the legacy section derived them.
        var legacyTransactions = prescan.UdsTransactions().Count;
        var legacyDtcs = data.Insight.DtcStories.Count;
        var legacyFindings = data.Insight.StructuralConformance.Count + data.SpecFindings.Count;
        Assert.True(legacyTransactions > 0);

        var model = DiagnosticReportBuilder.Build(new DiagnosticReportInput("demo.asc", frames, data));
        var html = HtmlReportWriter.Write(model);
        var text = Normalise(html);

        Assert.Contains("DTC stories", text);
        var dtcTable = model.Sections.Single(s => s.Id == "dtc").Tables.FirstOrDefault();
        Assert.Equal(legacyDtcs, dtcTable?.TotalRows ?? 0);

        var conversationRows = model.Sections.Single(s => s.Id == "conversations").Tables.First();
        var udsInTable = conversationRows.Rows.Where(r => r[1] == "UDS").Sum(r => int.Parse(r[3].Replace(",", "")));
        Assert.Equal(legacyTransactions, udsInTable);

        var conformance = model.Sections.Single(s => s.Id == "conformance");
        var findingRows = conformance.Tables.Sum(t => t.TotalRows);
        Assert.Equal(legacyFindings, findingRows);
    }
}
