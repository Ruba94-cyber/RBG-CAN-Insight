using System.IO.Compression;
using System.Xml.Linq;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Reports;
using RbgCanInsight.Tests.R2.C2;
using Xunit;
using static RbgCanInsight.Tests.Events.B6.B6TestSupport;

namespace RbgCanInsight.Tests.R3.B3;

public sealed class ConformanceWorkbookExportTests : IDisposable
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private readonly string _dir = Directory.CreateTempSubdirectory("rbg-confxlsx").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }
    private string P(string name) => Path.Combine(_dir, name);

    private static ConformanceRow Row(string rule, VehicleEventSeverity severity, string message, int frames = 3,
        ConformanceSource source = ConformanceSource.Uds, string caveat = "Judged from recorded bytes only.") =>
        new(source, rule, "Title of " + rule, severity, "ECU 0x7E8", "SID 0x22", message, caveat, 1_500_000_000, 2,
            Enumerable.Range(10, frames).ToArray());

    private static (List<string> Sheets, Dictionary<string, List<List<string>>> Cells) Read(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var book = XDocument.Load(zip.GetEntry("xl/workbook.xml")!.Open());
        var names = book.Descendants(Main + "sheet").Select(s => (string)s.Attribute("name")!).ToList();
        var cells = new Dictionary<string, List<List<string>>>();
        for (var i = 0; i < names.Count; i++)
        {
            var sheet = XDocument.Load(zip.GetEntry($"xl/worksheets/sheet{i + 1}.xml")!.Open());
            cells[names[i]] = sheet.Descendants(Main + "row")
                .Select(r => r.Elements(Main + "c").Select(c => string.Concat(c.Descendants(Main + "t").Select(t => t.Value))
                    is { Length: > 0 } text ? text : c.Element(Main + "v")?.Value ?? "").ToList()).ToList();
        }
        return (names, cells);
    }

    [Fact]
    public void WorkbookHasTheThreeSheetsAndOneRowPerFinding()
    {
        var rows = new[]
        {
            Row("CNF-001", VehicleEventSeverity.Error, "NRC not allowed"),
            Row("CNF-005", VehicleEventSeverity.Warning, "Length"),
            Row("SPC-002", VehicleEventSeverity.Info, "DID not defined", source: ConformanceSource.Spec)
        };
        var path = P("c.xlsx");
        ConformanceWorkbookExport.Write(path, rows, [Catalog([Did(0xF405)], name: "SynthCat")]);
        var (names, cells) = Read(path);
        Assert.Equal(["Summary", "Findings", "Rules"], names);
        Assert.Equal(rows.Length + 1, cells["Findings"].Count);
        Assert.Equal(ConformanceWorkbookExport.FindingHeaders, cells["Findings"][0]);
        Assert.Equal("CNF-001", cells["Findings"][1][0]);
        Assert.Equal(3, cells["Rules"].Count - 1);
        Assert.Contains(cells["Rules"], r => r[0] == "SPC-002" && r[2] == "Spec");
        Assert.Contains(cells["Summary"], r => r[0] == "By severity" && r[1] == "Error" && r[2] == "1");
        Assert.Contains(cells["Summary"], r => r[0] == "By rule" && r[1].StartsWith("CNF-005") && r[2] == "1");
        Assert.Contains(cells["Summary"], r => r[0] == "Catalog" && r[1] == "SynthCat");
        Assert.Contains(cells["Summary"], r => r[0] == "Overview" && r[1] == "Findings" && r[2] == "3");
    }

    [Fact]
    public void RowCountEqualsTheFilteredFindingsGiven()
    {
        var all = Enumerable.Range(1, 12).Select(i => Row(i % 2 == 0 ? "CNF-001" : "CNF-002",
            i % 2 == 0 ? VehicleEventSeverity.Error : VehicleEventSeverity.Warning, "m" + i)).ToArray();
        var filtered = ConformanceRows.Apply(all, 1);
        Assert.NotEmpty(filtered);
        Assert.True(filtered.Count < all.Length);
        ConformanceWorkbookExport.Write(P("f.xlsx"), filtered);
        Assert.Equal(filtered.Count + 1, Read(P("f.xlsx")).Cells["Findings"].Count);
    }

    [Fact]
    public void EvidenceFrameListIsCappedButTotalIsExact()
    {
        var row = Row("CNF-001", VehicleEventSeverity.Error, "x", frames: 100);
        var sheets = ConformanceWorkbookExport.BuildSheets([row], null, new ConformanceWorkbookOptions { MaxEvidenceFrames = 5 });
        var cells = sheets.Single(s => s.Name == "Findings").Rows[0];
        Assert.Equal("11 12 13 14 15 ...", cells[10]);
        Assert.Equal("100", cells[11]);
        Assert.Equal("11", cells[9]);
    }

    [Fact]
    public void EmptyFindingsStillGiveAValidWorkbook()
    {
        ConformanceWorkbookExport.Write(P("e.xlsx"), []);
        var (names, cells) = Read(P("e.xlsx"));
        Assert.Equal(3, names.Count);
        Assert.Single(cells["Findings"]);
    }

    [Fact]
    public void RedactionMasksVinsAndPathsInEveryTextCell()
    {
        const string vin = "1SYNV12345XYZ6789";
        var row = Row("CNF-001", VehicleEventSeverity.Error, $"VIN {vin} read from /home/someone/private/trace.asc",
            caveat: $"Caveat with {vin}") with { CatalogText = $"[source: x] {vin}" };
        var cat = Catalog([Did(0xF405)], name: "cat") with { SourcePath = "/home/someone/private/spec.odx" };
        var path = P("r.xlsx");
        ConformanceWorkbookExport.Write(path, [row], [cat], new ConformanceWorkbookOptions
        {
            Redactor = new DefaultRedactor(), TraceName = "/home/someone/private/trace.asc"
        });
        using var zip = ZipFile.OpenRead(path);
        foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/")))
        {
            using var reader = new StreamReader(entry.Open());
            var text = reader.ReadToEnd();
            Assert.DoesNotContain(vin, text);
            Assert.DoesNotContain("someone", text);
        }
        // Without redaction the content is there.
        ConformanceWorkbookExport.Write(P("n.xlsx"), [row], [cat]);
        using var plain = ZipFile.OpenRead(P("n.xlsx"));
        Assert.Contains(plain.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/")),
            e => new StreamReader(e.Open()).ReadToEnd().Contains(vin));
    }

    [Fact]
    public void FormulaLookingMessagesAreNotWrittenAsFormulas()
    {
        var path = P("x.xlsx");
        ConformanceWorkbookExport.Write(path, [Row("CNF-001", VehicleEventSeverity.Error, "=HYPERLINK(\"http://x\")")]);
        using var zip = ZipFile.OpenRead(path);
        using var reader = new StreamReader(zip.GetEntry("xl/worksheets/sheet2.xml")!.Open());
        Assert.DoesNotContain("<f>", reader.ReadToEnd());
    }

    [Fact]
    public async Task CliWritesTheWorkbookWithConformanceXlsx()
    {
        var trace = await C2Fixtures.WriteAscAsync(P("t.asc"), C2Fixtures.DiagnosticTrace());
        var r = await CliReportDocumentTests.Run("conformance", trace, P("o.csv"), "--xlsx", P("o.xlsx"), "--redact");
        Assert.True(r.Code == 0, r.Out + r.Err);
        Assert.Contains("Workbook with", r.Out);
        var csvRows = (await File.ReadAllLinesAsync(P("o.csv"))).Length - 1;
        var (names, cells) = Read(P("o.xlsx"));
        Assert.Equal(["Summary", "Findings", "Rules"], names);
        Assert.Equal(csvRows, cells["Findings"].Count - 1);
        Assert.True(csvRows >= 1);
        Assert.Equal(2, (await CliReportDocumentTests.Run("identity", trace, P("i.csv"), "--xlsx", P("i.xlsx"))).Code);
    }
}
