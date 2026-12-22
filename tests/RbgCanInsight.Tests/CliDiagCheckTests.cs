using RbgCanInsight.Cli;
using RbgCanInsight.DiagData;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class CliDiagCheckTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rbgcli-diag").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string P(string name) => Path.Combine(_dir, name);

    private static async Task<(int Code, string Out, string Err)> Run(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var code = await CliCommands.RunAsync(args, o, e);
        return (code, o.ToString(), e.ToString());
    }

    private string Odx(string name, params int[] dids)
    {
        var path = P(name);
        var field = new DiagnosticFieldDefinition("A", "A", "", 0, 8, "A_UINT8", "", null, null, 1, 0, false, "BIG_ENDIAN");
        var parameters = dids.Select(d => new DidParameter(d, "Did" + d.ToString("X"), "", "", "", null, null, 1, 0, "A_UINT8", 8, "ECU1", "x", [field])).ToArray();
        OdxCatalogWriter.Write(new DidCatalog("ecu", "ECU1", "x", parameters), path);
        return path;
    }

    private async Task<string> Trace(string name, params CanFrame[] frames)
    {
        var path = P(name);
        await TraceExporter.WriteAscAsync(path, frames);
        return path;
    }

    private static CanFrame F(uint id, long ms, params byte[] payload)
    {
        var data = new byte[8];
        payload.CopyTo(data, 0);
        return new CanFrame(0, id, data, ms * 1_000_000L);
    }

    private Task<string> ReadOf(int did) => Trace("t.asc",
        F(0x7E0, 0, 3, 0x22, (byte)(did >> 8), (byte)did),
        F(0x7E8, 5, 4, 0x62, (byte)(did >> 8), (byte)did, 0x41));

    [Fact]
    public async Task ADidMissingFromTheCatalogIsReportedAndFailsByDefault()
    {
        var r = await Run("diag-check", await ReadOf(0xF405), "--catalog", Odx("c.odx", 0xF190), "--csv", P("spec.csv"));
        Assert.Equal(1, r.Code);
        Assert.Contains("diag-check: FAIL t.asc", r.Out);
        Assert.Contains("1 catalog(s)", r.Out);
        Assert.Contains("SPC-002", await File.ReadAllTextAsync(P("spec.csv")));
    }

    [Fact]
    public async Task ADefinedDidPassesAndFailOnErrorIgnoresWarnings()
    {
        var trace = await ReadOf(0xF190);
        var ok = await Run("diag-check", trace, "--catalog", Odx("c.odx", 0xF190));
        Assert.True(ok.Code == 0, ok.Out + ok.Err);
        Assert.Contains("diag-check: PASS", ok.Out);

        var lenient = await Run("diag-check", await ReadOf(0xF405), "--catalog", Odx("d.odx", 0xF190), "--fail-on", "error");
        Assert.True(lenient.Code == 0, lenient.Out + lenient.Err);
        Assert.Contains("1 warning(s)", lenient.Out);
    }

    [Fact]
    public async Task SeveralCatalogsAreAccepted()
    {
        var r = await Run("diag-check", await ReadOf(0xF405), "--catalog", Odx("a.odx", 0xF190), "--catalog", Odx("b.odx", 0xF405));
        Assert.True(r.Code == 0, r.Out + r.Err);
        Assert.Contains("2 catalog(s)", r.Out);
    }

    [Fact]
    public async Task UsageErrorsAndMissingFiles()
    {
        var trace = await ReadOf(0xF190);
        var noCatalog = await Run("diag-check", trace);
        Assert.Equal(2, noCatalog.Code);
        Assert.Contains("--catalog", noCatalog.Err);
        Assert.Equal(2, (await Run("diag-check", trace, "--catalog", Odx("c.odx", 0xF190), "--fail-on", "bogus")).Code);
        Assert.NotEqual(0, (await Run("diag-check", trace, "--catalog", P("missing.odx"))).Code);
        Assert.Contains("diag-check", CliCommands.UsageText);
    }
}
