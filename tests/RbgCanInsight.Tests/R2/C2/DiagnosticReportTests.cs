using System.Text;
using System.Text.RegularExpressions;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Analysis.Reports;
using RbgCanInsight.DiagData;
using Xunit;

namespace RbgCanInsight.Tests.R2.C2;

public sealed class DiagnosticReportTests
{
    private static DiagnosticReportModel Build(
        IReadOnlyList<RbgCanInsight.Domain.CanFrame>? frames = null, DiagnosticReportOptions? options = null,
        IReadOnlyList<ProjectMarker>? markers = null, IReadOnlyList<ProjectAnnotation>? notes = null,
        IReadOnlyList<DidCatalog>? catalogs = null)
    {
        frames ??= C2Fixtures.DiagnosticTrace();
        var data = DiagnosticReportData.Compute(frames, catalogs);
        return DiagnosticReportBuilder.Build(new DiagnosticReportInput("trace.asc", frames, data, [new("Status", "ok")], markers, notes), options);
    }

    [Fact]
    public void HtmlHasEverySectionHeadingAndRowCounts()
    {
        var model = Build();
        var html = HtmlReportWriter.Write(model);
        foreach (var id in new[] { "summary", "identity", "conversations", "dtc", "events", "conformance", "transfers", "security", "annotations", "appendix" })
            Assert.Contains($"<section id=\"{id}\">", html);
        Assert.Equal(model.Sections.Count, Regex.Matches(html, "<h2>").Count);
        Assert.StartsWith("<!doctype html>", html);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("http://", html);
        Assert.DoesNotContain("https://", html);

        // Row counts in the HTML match the model.
        var rows = model.Sections.SelectMany(s => s.Tables).Sum(t => t.Rows.Count);
        var headerRows = model.Sections.SelectMany(s => s.Tables).Count();
        Assert.Equal(rows + headerRows, Regex.Matches(html, "<tr>").Count);
    }

    [Fact]
    public void ReportCoversTheDiagnosticFindingsOfTheTrace()
    {
        var model = Build();
        string Text(string id) => string.Join("\n", model.Sections.Single(s => s.Id == id).Tables.SelectMany(t => t.Rows).Select(r => string.Join("|", r)));
        Assert.True(Text("dtc").Contains("0x042000"), Text("dtc"));
        Assert.Contains("0xF190", Text("identity"));
        Assert.Contains(C2Fixtures.Vin, Text("identity"));
        Assert.Contains("Download", Text("transfers"));
        Assert.Contains("InvalidKey", Text("security"));
        Assert.NotEmpty(model.Sections.Single(s => s.Id == "conversations").Tables);
    }

    [Fact]
    public void MarkupInUserTextIsEscaped()
    {
        var evil = "<script>alert(\"x\")</script> & <img src=x onerror=1>";
        var catalog = new DidCatalog("c", "ECU<b>1</b>&\"", "x", []);
        var model = Build(
            markers: [new ProjectMarker { FrameIndex = 1, TimestampSeconds = 0.2, Text = evil, Category = "A&B" }],
            notes: [new ProjectAnnotation { Id = "n1", StartSeconds = 0.1, Title = evil, Note = evil, Tags = ["<t>"] }],
            catalogs: [catalog]);
        var html = HtmlReportWriter.Write(model);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<b>1</b>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("&amp;", html);
        Assert.Contains("&quot;", html);
        Assert.Contains("ECU&lt;b&gt;1&lt;/b&gt;", html);
    }

    [Fact]
    public void RedactionMasksVinSerialPathsAndAuthors()
    {
        var notes = new[]
        {
            new ProjectAnnotation { Id = "n1", StartSeconds = 0.1, Title = "see " + C2Fixtures.Vin, Note = @"log at C:\Users\someone\logs\run1.blf", Author = "Jane Tester" }
        };
        var plain = HtmlReportWriter.Write(Build(notes: notes));
        Assert.Contains(C2Fixtures.Vin, plain);
        Assert.Contains("Jane Tester", plain);

        var redacted = HtmlReportWriter.Write(Build(options: new DiagnosticReportOptions { Redact = true }, notes: notes));
        Assert.DoesNotContain(C2Fixtures.Vin, redacted);
        Assert.Contains("1234", redacted); // last four characters stay
        Assert.DoesNotContain("Jane Tester", redacted);
        Assert.DoesNotContain("someone", redacted);
        Assert.Contains("run1.blf", redacted);
        Assert.Contains("identifiers redacted", redacted);
    }

    [Fact]
    public void DefaultRedactorUnits()
    {
        var r = new DefaultRedactor(4);
        Assert.Equal("[redacted serial]", r.RedactIdentifier(0xF18C, "ECU serial number", "AB12CD3456", true));
        Assert.EndsWith("1234", r.RedactIdentifier(0xF190, "VIN", C2Fixtures.Vin, true));
        Assert.Equal("SW-1.2.3", r.RedactIdentifier(0xF189, "Software version", "SW-1.2.3", false));
        Assert.Equal("a.blf", r.Redact("/home/user/x/a.blf"));
        var spaced = r.Redact(@"log at C:\Users\Jane Doe\My Documents\run 1.blf for review");
        Assert.DoesNotContain("Jane", spaced);
        Assert.DoesNotContain("Documents", spaced);
        Assert.Contains("run 1.blf", spaced);
        Assert.Contains("for review", spaced);
        Assert.Equal("", r.RedactPerson("  "));
        Assert.Equal("v", NullRedactor.Instance.Redact("v"));
    }

    [Fact]
    public void OutputIsDeterministicAndStampIsTheOnlyDifference()
    {
        var frames = C2Fixtures.DiagnosticTrace();
        var a = HtmlReportWriter.Write(Build(frames));
        var b = HtmlReportWriter.Write(Build(frames));
        Assert.Equal(a, b);
        Assert.Equal(PdfReportWriter.Write(Build(frames)), PdfReportWriter.Write(Build(frames)));

        var stamped = HtmlReportWriter.Write(Build(frames, new DiagnosticReportOptions { GeneratedText = "2035-01-01 00:00:00" }));
        Assert.NotEqual(a, stamped);
        Assert.Equal(a.Replace("Generation time not stamped", "Generated 2035-01-01 00:00:00"), stamped);
    }

    [Fact]
    public void EmptyTraceStillProducesAllSections()
    {
        var model = Build([]);
        Assert.Equal(10, model.Sections.Count);
        var html = HtmlReportWriter.Write(model);
        Assert.Contains("No diagnostic conversations", html);
        Assert.Contains("No markers or annotations", html);
        var pdf = PdfReportWriter.Write(model);
        Assert.StartsWith("%PDF-1.4", Encoding.ASCII.GetString(pdf, 0, 8));
    }

    [Fact]
    public void RowLimitTruncatesAndSaysSo()
    {
        var model = Build(options: new DiagnosticReportOptions { MaxRowsPerTable = 2 });
        var truncated = model.Sections.SelectMany(s => s.Tables).Where(t => t.IsTruncated).ToList();
        Assert.NotEmpty(truncated);
        Assert.All(model.Sections.SelectMany(s => s.Tables), t => Assert.True(t.Rows.Count <= 2));
        Assert.Contains("Showing 2 of", HtmlReportWriter.Write(model));
    }

    [Fact]
    public void PdfStructureIsSane()
    {
        var model = Build(options: new DiagnosticReportOptions { MaxRowsPerTable = 400 },
            markers: Enumerable.Range(0, 300).Select(i => new ProjectMarker { FrameIndex = i, TimestampSeconds = i * 0.01, Text = "marker (" + i + ") \\ x" }).ToList());
        var pdf = PdfReportWriter.Write(model);
        var text = Encoding.ASCII.GetString(pdf);
        Assert.StartsWith("%PDF-1.4\n", text);
        Assert.EndsWith("%%EOF\n", text);

        // startxref points at the xref table and every xref entry points at "N 0 obj".
        var startXref = long.Parse(Regex.Match(text, @"startxref\n(\d+)\n").Groups[1].Value);
        Assert.Equal("xref", text.Substring((int)startXref, 4));
        var entries = Regex.Matches(text[(int)startXref..], @"(\d{10}) 00000 n \n");
        Assert.True(entries.Count >= 7);
        for (var i = 0; i < entries.Count; i++)
        {
            var off = int.Parse(entries[i].Groups[1].Value);
            Assert.StartsWith($"{i + 1} 0 obj", text[off..]);
        }
        var pages = int.Parse(Regex.Match(text, @"/Count (\d+)").Groups[1].Value);
        Assert.True(pages > 1);
        Assert.Contains($"Page {pages} of {pages}", text);
        Assert.Contains("/Size " + (entries.Count + 1), text);
        // Stream lengths are right.
        foreach (Match m in Regex.Matches(text, @"/Length (\d+) >>\nstream\n"))
        {
            var len = int.Parse(m.Groups[1].Value);
            var start = m.Index + m.Length;
            Assert.Equal("endstream", text.Substring(start + len, 9));
        }
        // Parentheses and backslashes in content are escaped.
        Assert.Contains(@"marker \(1\) \\ x", text);
    }

    [Fact]
    public void PdfAsciiHandlesTypographicCharacters()
    {
        // Latin-1 letters print as they are (the fonts use WinAnsiEncoding); anything else cannot and becomes "?".
        Assert.Equal("a - b ... \u00E4 ?", PdfReportWriter.Ascii("a \u00B7 b \u2026 \u00E4 \u0107"));
    }
}
