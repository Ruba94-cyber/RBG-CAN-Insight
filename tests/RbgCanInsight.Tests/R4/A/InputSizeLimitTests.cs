using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Cli;
using RbgCanInsight.DiagData;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.Tests.R4.A;

/// <summary>Project, batch script and mapping files are refused on their length, with a message naming file and limit.</summary>
public sealed class InputSizeLimitTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rbg-limits").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private string Sparse(string name, long length)
    {
        var path = Path.Combine(_dir, name);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        fs.SetLength(length);
        return path;
    }

    [Fact]
    public void Project_OverTheLimit_IsRefusedWithAClearMessage()
    {
        var path = Sparse("big.rbgproj", InputLimits.MaxJsonFileBytes + 1);
        var ex = Assert.Throws<ProjectFormatException>(() => ProjectStore.Load(path));
        Assert.Contains("big.rbgproj", ex.Message);
        Assert.Contains("64 MiB safety limit", ex.Message);
    }

    [Fact]
    public void Mapping_KeepsItsLargerLimitAndNamesTheFile()
    {
        var path = Sparse("big.map.json", 128L * 1024 * 1024 + 1);
        var ex = Assert.Throws<InvalidDataException>(() => MappingDocument.Load(path));
        Assert.Contains("big.map.json", ex.Message);
        Assert.Contains("128 MiB safety limit", ex.Message);
    }

    [Fact]
    public async Task BatchScript_OverTheLimit_IsRefusedBeforeItIsRead()
    {
        var path = Sparse("big.rbgbatch.json", InputLimits.MaxJsonFileBytes + 1);
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await CliCommands.RunAsync(["batch", path], output, error);
        Assert.NotEqual(0, code);
        Assert.Contains("64 MiB safety limit", error.ToString());
    }
}
