using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.DiagData;
using Xunit;

namespace RbgCanInsight.Tests.Insight;

public sealed class ConformanceRowsTests
{
    private static ConformanceRow Row(ConformanceSource source, string rule, VehicleEventSeverity severity, long ms,
        string ecu = "ECU 0x7E8", string message = "message", int[]? frames = null, int count = 1, string title = "Title") =>
        new(source, rule, title, severity, ecu, "subject", message, "a caveat", ms * 1_000_000, count, frames ?? [0]);

    private static readonly ConformanceRow[] Sample =
    [
        Row(ConformanceSource.Spec, "SPC-002", VehicleEventSeverity.Info, 30),
        Row(ConformanceSource.Uds, "CNF-001", VehicleEventSeverity.Warning, 20, frames: [4, 5]),
        Row(ConformanceSource.IsoTp, "ITP-005", VehicleEventSeverity.Error, 10, ecu: ""),
        Row(ConformanceSource.Uds, "CNF-001", VehicleEventSeverity.Warning, 5)
    ];

    [Fact]
    public void RowsAreOrderedByRuleThenTime()
    {
        var rows = ConformanceRows.Apply(Sample, 0);
        Assert.Equal(["CNF-001", "CNF-001", "ITP-005", "SPC-002"], rows.Select(r => r.RuleId));
        Assert.True(rows[0].TimestampNanoseconds < rows[1].TimestampNanoseconds);
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(1, 1)]   // errors
    [InlineData(2, 3)]   // warnings and errors
    [InlineData(3, 1)]   // info only
    public void SeverityChoiceFiltersTheRows(int choice, int expected) =>
        Assert.Equal(expected, ConformanceRows.Apply(Sample, choice).Count);

    [Fact]
    public void SourceAndSearchNarrowFurther()
    {
        Assert.Equal(2, ConformanceRows.Apply(Sample, 0, ConformanceSource.Uds).Count);
        Assert.Single(ConformanceRows.Apply(Sample, 0, search: "itp-005"));
        Assert.Empty(ConformanceRows.Apply(Sample, 0, search: "nothing like this"));
    }

    [Fact]
    public void DetailNamesCaveatAndTheFirstFramesOneBased()
    {
        var detail = Row(ConformanceSource.Uds, "CNF-001", VehicleEventSeverity.Warning, 20, frames: [4, 5], count: 3).DetailText;
        Assert.Contains("Caveat: a caveat", detail);
        Assert.Contains("First frames: 5, 6", detail);
        Assert.Contains("Seen 3x", detail);
    }

    [Fact]
    public void ManyFramesAreTruncatedWithAnEllipsis()
    {
        var row = Row(ConformanceSource.Uds, "CNF-001", VehicleEventSeverity.Warning, 1, frames: [.. Enumerable.Range(0, 20)]);
        Assert.EndsWith("\u2026", row.FirstFramesText);
        Assert.Equal(ConformanceRow.MaxFirstFrames, row.FirstFramesText.Split(',').Length - 1);
    }

    [Fact]
    public void CsvHasAHeaderEvenWithoutFindingsAndEscapesFormulaText()
    {
        Assert.Equal("rule,source,severity,ecu,subject,count,time_s,message,frames,caveat\n", ConformanceRows.ToCsv([]));
        var csv = ConformanceRows.ToCsv([Row(ConformanceSource.Spec, "SPC-001", VehicleEventSeverity.Warning, 1, message: "=1+1, \"x\"")]);
        var lines = csv.TrimEnd('\n').Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.Contains("\"'=1+1, \"\"x\"\"\"", lines[1]);
        Assert.Contains(",1,", lines[1]); // 1-based frame number
    }

    [Fact]
    public void SummaryCountsRulesAndSeverities()
    {
        var text = ConformanceRows.SummaryText(Sample, 2);
        Assert.Contains("2 of 4", text);
        Assert.Contains("3 rule(s)", text);
        Assert.Contains("1 error(s)", text);
        Assert.Equal("No conformance findings.", ConformanceRows.SummaryText([], 0));
    }

    [Fact]
    public void CatalogSelectorListsAllThenEachLoadedCatalogWithUniqueLabels()
    {
        Assert.Equal(["No catalog loaded"], ConformanceRows.CatalogChoices([]));
        DidCatalog Catalog(string name) => new(name, "ECU", "x/" + (name.Length == 0 ? "plain" : name) + ".cdd", []);
        var catalogs = new[] { Catalog("Engine"), Catalog("Engine"), Catalog("") };
        var choices = ConformanceRows.CatalogChoices(catalogs);
        Assert.Equal(["All loaded catalogs", "Engine", "Engine (2)", "plain.cdd"], choices);
        Assert.Equal(3, ConformanceRows.CatalogsFor(catalogs, 0).Count);
        Assert.Same(catalogs[1], Assert.Single(ConformanceRows.CatalogsFor(catalogs, 2)));
        Assert.Equal(3, ConformanceRows.CatalogsFor(catalogs, 99).Count);
    }

    [Fact]
    public void EveryIsoTpRuleHasATitle()
    {
        foreach (var field in typeof(RbgCanInsight.Diagnostics.IsoTpRules).GetFields().Where(f => f.IsLiteral))
            Assert.NotEqual("", ConformanceRows.IsoTpRuleTitle((string)field.GetRawConstantValue()!));
    }
}
