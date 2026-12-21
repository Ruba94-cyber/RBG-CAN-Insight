using System.Text;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Cli;
using Xunit;

namespace RbgCanInsight.Tests.R2.C2;

public sealed class CliReportDocumentTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rbgcli-doc").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }
    private string P(string name) => Path.Combine(_dir, name);

    internal static async Task<(int Code, string Out, string Err)> Run(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var code = await CliCommands.RunAsync(args, o, e);
        return (code, o.ToString(), e.ToString());
    }

    private async Task<string> Trace() => await C2Fixtures.WriteAscAsync(P("t.asc"), C2Fixtures.DiagnosticTrace());

    [Fact]
    public async Task HtmlReportIsWrittenAndRepeatable()
    {
        var trace = await Trace();
        var r = await Run("report", "html", trace, P("a.html"));
        Assert.True(r.Code == 0, r.Out + r.Err);
        Assert.Contains("report html: 10 sections", r.Out);
        var html = await File.ReadAllTextAsync(P("a.html"));
        Assert.Contains("<h2>Diagnostic conversations</h2>", html);
        Assert.Contains("Format", html); // import health block

        Assert.Equal(0, (await Run("report", "html", trace, P("b.html"))).Code);
        Assert.Equal(await File.ReadAllBytesAsync(P("a.html")), await File.ReadAllBytesAsync(P("b.html")));
    }

    [Fact]
    public async Task PdfReportAndRedactionOption()
    {
        var trace = await Trace();
        var r = await Run("report", "pdf", trace, P("a.pdf"), "--redact", "--stamp", "2035-01-01");
        Assert.True(r.Code == 0, r.Out + r.Err);
        var text = Encoding.ASCII.GetString(await File.ReadAllBytesAsync(P("a.pdf")));
        Assert.StartsWith("%PDF-1.4", text);
        Assert.Contains("identifiers redacted".Replace("identifiers", "Identifiers"), text);
        Assert.DoesNotContain(C2Fixtures.Vin, text);
        Assert.Contains("Generated 2035-01-01", text);
    }

    [Fact]
    public async Task ProjectMarkersAndAnnotationsAreIncluded()
    {
        var trace = await Trace();
        var project = new AnalysisProject
        {
            Name = "demo",
            Markers = [new ProjectMarker { FrameIndex = 2, TimestampSeconds = 0.5, Text = "marker one" }],
            Annotations = [new ProjectAnnotation { Id = "a", StartSeconds = 0.1, Title = "first note", Note = "synthetic" }]
        };
        ProjectStore.Save(P("p.rbgproj"), project);
        var r = await Run("report", "html", trace, P("a.html"), "--project", P("p.rbgproj"));
        Assert.True(r.Code == 0, r.Out + r.Err);
        var html = await File.ReadAllTextAsync(P("a.html"));
        Assert.Contains("marker one", html);
        Assert.Contains("first note", html);
        Assert.Contains("demo", html);
    }

    [Fact]
    public async Task BadArgumentsAreUsageOrErrors()
    {
        var trace = await Trace();
        Assert.Equal(2, (await Run("report", "html", trace)).Code);
        Assert.Equal(2, (await Run("report", "html", trace, P("x.html"), "--max-rows", "0")).Code);
        Assert.Equal(1, (await Run("report", "html", P("missing.asc"), P("x.html"))).Code);
        File.WriteAllText(P("bad.rbgproj"), "{ not json");
        Assert.Equal(1, (await Run("report", "html", trace, P("x.html"), "--project", P("bad.rbgproj"))).Code);
    }
}
