using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.Tests.Insight;

/// <summary>Pins what the traces used by the Windows GUI tests (GuiEventsDiagnosticsTests) produce, so the UI assertions
/// there rest on verified analysis results. The ASC text is the same as in the GUI test project.</summary>
public sealed class GuiScenarioContractTests
{
    // A tester request 3E 00 answered with requestOutOfRange (0x31), which ISO 14229-1 does not list for TesterPresent.
    public const string ConformanceTrace = """
        date Tue Jul 07 10:00:00.000 2026
        base hex  timestamps absolute
        internal events logged
        0.000000 1 7E0 Rx d 8 02 3E 00 00 00 00 00 00
        0.008000 1 7E8 Rx d 8 03 7F 3E 31 00 00 00 00
        """;

    private static async Task<DiagnosticInsightReport> Analyze(string asc)
    {
        var path = Path.Combine(Path.GetTempPath(), "insight-" + Guid.NewGuid().ToString("N") + ".asc");
        await File.WriteAllTextAsync(path, asc);
        try
        {
            var imported = await TraceImporter.ReadAllAsync(path);
            var frames = imported.CanFrames;
            var transactions = UdsTransactionAnalyzer.Analyze(frames);
            var conversations = DiagnosticConversationBuilder.Build(frames, transactions);
            return DiagnosticInsightBuilder.Build(frames, conversations, transactions, null);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ConformanceTraceYieldsExactlyOneUdsFindingAndEvents()
    {
        var report = await Analyze(ConformanceTrace);
        var finding = Assert.Single(report.StructuralConformance);
        Assert.Equal("CNF-001", finding.RuleId);
        Assert.Equal(1, report.StructuralConformance.Count);
        Assert.Contains(report.Events, e => e.Category == RbgCanInsight.Analysis.Events.VehicleEventCategory.Conformance);
        Assert.Contains(report.Events, e => e.Category == RbgCanInsight.Analysis.Events.VehicleEventCategory.Nrc);
        var summary = ConformanceRows.SummaryText(report.StructuralConformance, report.StructuralConformance.Count);
        Assert.StartsWith("1 of 1 conformance finding(s) shown", summary);
    }
}
