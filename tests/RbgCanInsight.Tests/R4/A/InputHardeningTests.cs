using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Dbc;
using RbgCanInsight.DiagData;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.Tests.R4.A;

/// <summary>R4-01 (XML depth / entity expansion guards) and R4-03 (input size caps).</summary>
public sealed class InputHardeningTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rbg-r4a-" + Guid.NewGuid().ToString("N"));

    public InputHardeningTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static string DeepXml(int depth, string root = "AUTOSAR")
    {
        var sb = new StringBuilder("<?xml version=\"1.0\"?><").Append(root).Append('>');
        for (var i = 0; i < depth; i++) sb.Append("<a>");
        for (var i = 0; i < depth; i++) sb.Append("</a>");
        return sb.Append("</").Append(root).Append('>').ToString();
    }

    private static void AssertFastInvalidData(Action action)
    {
        var sw = Stopwatch.StartNew();
        Assert.Throws<InvalidDataException>(action);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"took {sw.Elapsed}");
    }

    // ------------------------------------------------------------------ R4-01

    [Fact]
    public void Arxml_100kDeepNesting_IsRejectedFast()
    {
        var path = Path.Combine(_dir, "deep.arxml");
        File.WriteAllText(path, DeepXml(100_000));
        AssertFastInvalidData(() => new ArxmlParser().ParseFile(path));
    }

    [Fact]
    public void Arxml_ReasonableNesting_StillParses()
    {
        var path = Path.Combine(_dir, "ok.arxml");
        File.WriteAllText(path, DeepXml(100));
        var db = new ArxmlParser().ParseFile(path);
        Assert.NotNull(db);
    }

    [Fact]
    public void Xlsx_100kDeepWorkbookXml_IsRejectedFast()
    {
        var path = Path.Combine(_dir, "deep.xlsx");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("xl/workbook.xml");
            using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            w.Write(DeepXml(100_000, "workbook"));
        }
        AssertFastInvalidData(() => ExcelDtcTableReader.LoadAll(path));
    }

    [Fact]
    public void VectorXvp_And_SysVar_100kDeep_AreRejectedFast()
    {
        foreach (var ext in new[] { ".xvp", ".vsysvar" })
        {
            var path = Path.Combine(_dir, "deep" + ext);
            File.WriteAllText(path, DeepXml(100_000, "Root"));
            AssertFastInvalidData(() => VectorConfigurationImportManager.Import(path));
        }
    }

    private const string BillionLaughs = """
        <?xml version="1.0"?>
        <!DOCTYPE CANDELA [
          <!ENTITY a "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa">
          <!ENTITY b "&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;">
          <!ENTITY c "&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;">
          <!ENTITY d "&c;&c;&c;&c;&c;&c;&c;&c;&c;&c;">
          <!ENTITY e "&d;&d;&d;&d;&d;&d;&d;&d;&d;&d;">
          <!ENTITY f "&e;&e;&e;&e;&e;&e;&e;&e;&e;&e;">
          <!ENTITY g "&f;&f;&f;&f;&f;&f;&f;&f;&f;&f;">
          <!ENTITY h "&g;&g;&g;&g;&g;&g;&g;&g;&g;&g;">
        ]>
        <CANDELA><ECU qual="X">&h;</ECU></CANDELA>
        """;

    [Fact]
    public void CatalogEditor_EntityBomb_IsRejectedFastWithoutExpanding()
    {
        var path = Path.Combine(_dir, "bomb.cdd");
        File.WriteAllText(path, BillionLaughs);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();
        Assert.False(DiagnosticCatalogEditor.CanEdit(path, out var reason));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"took {sw.Elapsed}");
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 100L * 1024 * 1024);
        Assert.False(string.IsNullOrEmpty(reason));
        Assert.ThrowsAny<Exception>(() => DiagnosticCatalogEditor.SaveCopy(path, Path.Combine(_dir, "out.cdd"),
            [new DiagnosticTextEdit(1, "a", "b", "c", "d")]));
        Assert.False(File.Exists(Path.Combine(_dir, "out.cdd")));
    }

    [Fact]
    public void CatalogEditor_100kDeepDocument_IsRejectedFast()
    {
        var path = Path.Combine(_dir, "deep.cdd");
        File.WriteAllText(path, DeepXml(100_000, "CANDELA"));
        var sw = Stopwatch.StartNew();
        var ex = Record.Exception(() => DiagnosticCatalogEditor.CanEdit(path, out _));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"took {sw.Elapsed}");
        Assert.IsType<InvalidDataException>(ex);
    }

    [Fact]
    public void CatalogEditor_PlainDoctypeRoundTrip_IsUnchanged()
    {
        const string cdd = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<!DOCTYPE CANDELA SYSTEM \"https://invalid.example/c.dtd\">\n<CANDELA><ECU qual=\"E\"><DIAGCLASS>" +
            "<SERVICE><NAME><TUV xml:lang=\"en-US\">Old</TUV></NAME><SEMANTIC>CURRENTDATA</SEMANTIC></SERVICE><STATICVALUE v=\"62469\" />" +
            "</DIAGCLASS></ECU></CANDELA>";
        var src = Path.Combine(_dir, "plain.cdd");
        File.WriteAllText(src, cdd, new UTF8Encoding(false));
        Assert.True(DiagnosticCatalogEditor.CanEdit(src, out _));
        var dst = Path.Combine(_dir, "plain-edited.cdd");
        var result = DiagnosticCatalogEditor.SaveCopy(src, dst, [new DiagnosticTextEdit(62469, "Old", "", "New", "")]);
        Assert.True(result.Saved);
        var text = File.ReadAllText(dst);
        Assert.Contains("<!DOCTYPE CANDELA SYSTEM \"https://invalid.example/c.dtd\">", text);
        Assert.Contains(">New<", text);
    }

    [Fact]
    public void DepthGuard_BoundaryDepth()
    {
        void Run(int depth)
        {
            using var r = System.Xml.XmlReader.Create(new StringReader(DeepXml(depth, "r")));
            XmlDepthGuard.Check(r);
        }
        Run(XmlDepthGuard.MaxDepth - 2);
        Assert.Throws<InvalidDataException>(() => Run(XmlDepthGuard.MaxDepth + 2));
    }

    // ------------------------------------------------------------------ R4-03

    private string Sparse(string name, long length)
    {
        var path = Path.Combine(_dir, name);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        fs.SetLength(length);
        return path;
    }

    [Fact]
    public void InputLimits_EnsureWithin_NamesFileAndLimit()
    {
        var path = Sparse("big.json", InputLimits.MaxJsonFileBytes + 1);
        var ex = Assert.Throws<InvalidDataException>(() => InputLimits.EnsureWithin(path, "Test JSON"));
        Assert.Contains("big.json", ex.Message);
        Assert.Contains("64 MiB", ex.Message);
        Assert.False(InputLimits.IsWithin(path));
        var small = Path.Combine(_dir, "small.json");
        File.WriteAllText(small, "{}");
        Assert.True(InputLimits.IsWithin(small));
        InputLimits.EnsureWithin(small, "Test JSON");
    }

    [Fact]
    public void VectorSnapshotJson_70MbSparseFile_IsRejectedWithoutReading()
    {
        var path = Sparse("snap.json", 70L * 1024 * 1024);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var ex = Assert.Throws<InvalidDataException>(() => VectorConfigurationImportManager.Import(path));
        Assert.Contains("snap.json", ex.Message);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 32L * 1024 * 1024);
    }

    [Fact]
    public void VectorSnapshotJson_1MbNormalFile_StillLoadsPastTheCap()
    {
        var path = Path.Combine(_dir, "ok.json");
        File.WriteAllText(path, "{\"pad\":\"" + new string('x', 1024 * 1024) + "\"}");
        // Not a valid snapshot, but it must fail on content, not on the size cap.
        var ex = Assert.Throws<InvalidDataException>(() => VectorConfigurationImportManager.Import(path));
        Assert.DoesNotContain("safety limit", ex.Message);
    }

    [Fact]
    public void SidecarIndex_OverCap_IsTreatedAsNoIndex_NotAnError()
    {
        var trace = Path.Combine(_dir, "t.asc");
        File.WriteAllText(trace, "date x\n");
        Sparse(Path.GetFileName(TraceSidecarIndex.PathFor(trace)), InputLimits.MaxJsonFileBytes + 1);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.False(TraceSidecarIndex.TryLoad(trace, out var index, out var reason));
        Assert.Null(index);
        Assert.Contains("too large", reason);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 32L * 1024 * 1024);
    }

    [Fact]
    public void SidecarIndex_NormalFile_RoundTrips()
    {
        var trace = Path.Combine(_dir, "n.asc");
        File.WriteAllText(trace, "date x\n");
        var frames = Enumerable.Range(0, 50).Select(i => new CanFrame(0, 0x100u + (uint)(i % 3), new byte[] { 1, 2 }, i * 1_000_000L)).ToList();
        var built = TraceSidecarIndex.Build(trace, frames);
        built.Save(trace);
        Assert.True(TraceSidecarIndex.TryLoad(trace, out var loaded, out var reason), reason);
        Assert.Equal(built.FrameCount, loaded!.FrameCount);
    }
}
