using RbgCanInsight.Tests.R2.C2;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.R3.B6;

public sealed class CliJ1939UdsTests : IDisposable
{
    private const uint SyntheticPgn = 0xEF00;
    private readonly string _dir = Directory.CreateTempSubdirectory("rbgcli-j1939").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static byte[] Pad(int length, params byte[] head) =>
        head.Concat(Enumerable.Repeat((byte)0xAA, Math.Max(0, length - head.Length))).ToArray();

    private async Task<string> TraceAsync()
    {
        var b = new J1939Builder().At(1);
        for (var i = 0; i < 2; i++)
        {
            b.RtsCts(SyntheticPgn, 0xF9, 0x01, Pad(10, 0x22, 0xF1, 0x90)).Advance(20);
            b.RtsCts(SyntheticPgn, 0x01, 0xF9, Pad(12, 0x62, 0xF1, 0x90)).Advance(200);
        }
        return await C2Fixtures.WriteAscAsync(Path.Combine(_dir, "j.asc"), b.Frames);
    }

    private static async Task<(int Code, string Out, string Err)> Run(params string[] args) =>
        await CliReportDocumentTests.Run(args);

    [Fact]
    public async Task ExplicitPgnsProduceJ1939UdsConversations_NoneProducesNone()
    {
        var trace = await TraceAsync();
        var withPgn = Path.Combine(_dir, "a.csv");
        var r = await Run("conversations", trace, withPgn, "--j1939-uds-pgns", "0xEF00");
        Assert.Equal(0, r.Code);
        Assert.Contains("J1939 / UDS", await File.ReadAllTextAsync(withPgn));

        var without = Path.Combine(_dir, "b.csv");
        Assert.Equal(0, (await Run("conversations", trace, without, "--j1939-uds-pgns", "none")).Code);
        Assert.DoesNotContain("J1939 / UDS", await File.ReadAllTextAsync(without));
    }

    [Fact]
    public async Task AutoDetectionIsTheDefault()
    {
        var trace = await TraceAsync();
        var auto = Path.Combine(_dir, "auto.csv");
        var explicitCsv = Path.Combine(_dir, "exp.csv");
        Assert.Equal(0, (await Run("conversations", trace, auto)).Code);
        Assert.Equal(0, (await Run("conversations", trace, explicitCsv, "--j1939-uds-pgns", "auto")).Code);
        Assert.Contains("J1939 / UDS", await File.ReadAllTextAsync(auto));
        Assert.Equal(await File.ReadAllTextAsync(auto), await File.ReadAllTextAsync(explicitCsv));
    }

    [Fact]
    public async Task InvalidPgnIsAUsageError()
    {
        var trace = await TraceAsync();
        var r = await Run("conversations", trace, Path.Combine(_dir, "c.csv"), "--j1939-uds-pgns", "zz");
        Assert.Equal(2, r.Code);
        Assert.Contains("--j1939-uds-pgns", r.Err);
    }
}
