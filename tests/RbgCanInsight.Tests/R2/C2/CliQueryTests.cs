using Xunit;

namespace RbgCanInsight.Tests.R2.C2;

public sealed class CliQueryTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rbgcli-q").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }
    private string P(string name) => Path.Combine(_dir, name);
    private static Task<(int Code, string Out, string Err)> Run(params string[] args) => CliReportDocumentTests.Run(args);
    private Task<string> Trace() => C2Fixtures.WriteAscAsync(P("t.asc"), C2Fixtures.DiagnosticTrace());

    [Fact]
    public async Task QueryPrintsMatchingConversations()
    {
        var r = await Run("query", await Trace(), "nrc=31|24", P("q.csv"));
        Assert.True(r.Code == 0, r.Out + r.Err);
        Assert.Contains("query: 2 of 10", r.Out);
        Assert.Equal(3, (await File.ReadAllLinesAsync(P("q.csv"))).Length);
    }

    [Fact]
    public async Task QueryDefaultsToStdoutAndJson()
    {
        var r = await Run("query", await Trace(), "svc=19", "--format", "jsonl");
        Assert.Equal(0, r.Code);
        Assert.Contains("\"Service\":\"ReadDTCInformation\"", r.Out.Split('\n')[0]);
        Assert.Contains("query: 1 of 10", r.Err);
    }

    [Fact]
    public async Task FramesOptionListsFrameNumbers()
    {
        var r = await Run("query", await Trace(), "did=F190", P("f.csv"), "--frames");
        Assert.Equal(0, r.Code);
        var lines = await File.ReadAllLinesAsync(P("f.csv"));
        Assert.Equal("Frame,Time [s],Channel,ID,Conversation", lines[0]);
        Assert.True(lines.Length > 2);
    }

    [Fact]
    public async Task InvalidQueryIsAUsageErrorWithPositionAndSuggestion()
    {
        var r = await Run("query", await Trace(), "svc=22 kind=negativ", P("q.csv"));
        Assert.Equal(2, r.Code);
        Assert.Contains("position 13", r.Err);
        Assert.Contains("kind=negative", r.Err);
    }

    [Fact]
    public async Task AssertWorksOnQueryRows()
    {
        var trace = await Trace();
        Assert.Equal(0, (await Run("query", trace, "nrc=31", "-", "--assert", "rows.count == 1")).Code);
        Assert.Equal(1, (await Run("query", trace, "nrc=31", "-", "--assert", "rows.count == 0")).Code);
    }

    [Fact]
    public async Task MalformedCatalogXmlIsAnErrorExitNotACrash()
    {
        await File.WriteAllTextAsync(P("bad.odx"), "<ODX><unclosed></ODX>");
        var r = await Run("check-cdd", P("bad.odx"));
        Assert.Equal(1, r.Code);
        Assert.StartsWith("Error:", r.Err);
    }
}
