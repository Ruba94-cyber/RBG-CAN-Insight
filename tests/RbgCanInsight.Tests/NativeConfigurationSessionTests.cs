using System.Text.Json;
using RbgCanInsight.Analysis;
using RbgCanInsight.Dbc;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>Configuration v2 source references for log sessions (root folder name, session id, relative file list).</summary>
public sealed class NativeConfigurationSessionTests : IDisposable
{
    private static readonly NativePlotSettings Plot = new(30, 0, true, false);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rbgconfig-sess-" + Guid.NewGuid().ToString("N"));

    public NativeConfigurationSessionTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch { } }

    private string Session(string rel, params (string File, string Content)[] files)
    {
        var dir = Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(dir);
        foreach (var (file, content) in files)
        {
            var path = Path.Combine(dir, file.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }
        return dir;
    }

    private static NativeAnalysisConfiguration Config(params NativeFileReference[] sources) =>
        new(2, "Sess", Plot, [], new NativeAnalysisExtras(Sources: sources));

    private NativeAnalysisConfiguration RoundTrip(NativeAnalysisConfiguration c, string name = "c.rbgconfig")
    {
        var path = Path.Combine(_root, name);
        new NativeAnalysisConfigurationStore(path).Write(c);
        return new NativeAnalysisConfigurationStore(path).Read();
    }

    private string Written(NativeAnalysisConfiguration c)
    {
        var path = Path.Combine(_root, "w.rbgconfig");
        new NativeAnalysisConfigurationStore(path).Write(c);
        return File.ReadAllText(path);
    }

    // ---- describe ----

    [Fact]
    public void DescribeSessionRecordsFolderNameIdSizesAndTotalLength()
    {
        var dir = Session("cfg/logs/DEV1/0001", ("a.MF4", "1234"), ("b.MF4", "123456"));
        var r = NativeSourceReferenceChecker.DescribeSession(dir, "DEV1/0001", ["a.MF4", "b.MF4"], Path.Combine(_root, "cfg"));
        Assert.Equal("trace", r.Kind);
        Assert.Equal("0001", r.FileName);
        Assert.Equal("logs/DEV1/0001", r.RelativePath);
        Assert.Equal(10, r.Length);
        Assert.Null(r.Sha256);
        Assert.Equal("DEV1/0001", r.SessionId);
        Assert.Equal(new[] { 4L, 6L }, r.SessionFiles!.Select(f => f.Length));
        Assert.True(r.IsSession);
    }

    [Fact]
    public void DescribeSessionOutsideTheConfigurationFolderHasNoRelativePathAndNoAbsolutePathIsStored()
    {
        var dir = Session("data/0001", ("a.MF4", "1"));
        var r = NativeSourceReferenceChecker.DescribeSession(dir, "0001", ["a.MF4"], Path.Combine(_root, "cfg"));
        Assert.Null(r.RelativePath);
        var json = JsonSerializer.Serialize(r);
        Assert.DoesNotContain(_root, json, StringComparison.Ordinal);
    }

    [Fact]
    public void DescribeSessionNormalisesBackslashSeparatorsInFiles()
    {
        var dir = Session("s", ("sub/a.MF4", "1"));
        var r = NativeSourceReferenceChecker.DescribeSession(dir, "s", ["sub\\a.MF4"]);
        Assert.Equal("sub/a.MF4", Assert.Single(r.SessionFiles!).RelativePath);
    }

    [Fact]
    public void DescribeSessionWithTrailingSeparatorGivesTheSameFolderName()
    {
        var dir = Session("cfg/0001", ("a.MF4", "1"));
        var r = NativeSourceReferenceChecker.DescribeSession(dir + Path.DirectorySeparatorChar, "i", ["a.MF4"]);
        Assert.Equal("0001", r.FileName);
    }

    [Fact]
    public void DescribeSessionFailsClearlyForBadInput()
    {
        var dir = Session("s", ("a.MF4", "1"));
        Assert.Throws<DirectoryNotFoundException>(() => NativeSourceReferenceChecker.DescribeSession(dir + "x", "i", ["a.MF4"]));
        Assert.Throws<FileNotFoundException>(() => NativeSourceReferenceChecker.DescribeSession(dir, "i", ["gone.MF4"]));
        Assert.Throws<ArgumentException>(() => NativeSourceReferenceChecker.DescribeSession(dir, "i", ["../a.MF4"]));
        Assert.Throws<ArgumentException>(() => NativeSourceReferenceChecker.DescribeSession(dir, "i", []));
        Assert.Throws<ArgumentException>(() => NativeSourceReferenceChecker.DescribeSession(dir, "", ["a.MF4"]));
    }

    // ---- persistence ----

    [Fact]
    public void SessionSourceRoundTripsThroughTheStore()
    {
        var dir = Session("cfg/0001", ("a.MF4", "1234"), ("b.MF4", "12"));
        var reference = NativeSourceReferenceChecker.DescribeSession(dir, "DEV/0001", ["a.MF4", "b.MF4"], Path.Combine(_root, "cfg"));
        var loaded = RoundTrip(Config(reference));
        var back = Assert.Single(loaded.ExtrasOrEmpty.SourceList);
        Assert.Equal(reference.SessionId, back.SessionId);
        Assert.Equal(reference.RelativePath, back.RelativePath);
        Assert.Equal(reference.Length, back.Length);
        Assert.Equal(reference.SessionFiles, back.SessionFiles);
    }

    [Fact]
    public void FileAndSessionSourcesCanShareOneConfigurationAndKeepTheirOrder()
    {
        var dir = Session("0001", ("a.MF4", "1"));
        var loaded = RoundTrip(Config(
            new NativeFileReference("trace", "plain.asc", null, 5, new string('a', 64)),
            NativeSourceReferenceChecker.DescribeSession(dir, "0001", ["a.MF4"]),
            new NativeFileReference("dbc", "x.dbc", null, 9, null)));
        var sources = loaded.ExtrasOrEmpty.SourceList;
        Assert.Equal(new[] { "plain.asc", "0001", "x.dbc" }, sources.Select(s => s.FileName));
        Assert.Equal(new bool[] { false, true, false }, sources.Select(s => s.IsSession));
    }

    [Fact]
    public void WrittenJsonOmitsSessionFieldsForOrdinarySources()
    {
        var json = Written(Config(new NativeFileReference("trace", "plain.asc", "logs/plain.asc", 5, new string('a', 64))));
        Assert.DoesNotContain("sessionId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sessionFiles", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SessionJsonUsesTheDeclaredPropertyNames()
    {
        var dir = Session("0001", ("a.MF4", "1"));
        var json = Written(Config(NativeSourceReferenceChecker.DescribeSession(dir, "0001", ["a.MF4"])));
        using var doc = JsonDocument.Parse(json);
        var source = doc.RootElement.GetProperty("Extras").GetProperty("Sources")[0];
        Assert.Equal("0001", source.GetProperty("SessionId").GetString());
        Assert.Equal("a.MF4", source.GetProperty("SessionFiles")[0].GetProperty("RelativePath").GetString());
    }

    [Fact]
    public void OldVersion2FileWithoutSessionFieldsStillReads()
    {
        var path = Path.Combine(_root, "old.rbgconfig");
        new NativeAnalysisConfigurationStore(path).Write(Config(new NativeFileReference("trace", "drive.asc", "logs\\drive.asc", 1234, new string('a', 64))));
        var loaded = new NativeAnalysisConfigurationStore(path).Read();
        var source = Assert.Single(loaded.ExtrasOrEmpty.SourceList);
        Assert.False(source.IsSession);
        Assert.Null(source.SessionId);
        Assert.Null(source.SessionFiles);
        Assert.Equal("logs\\drive.asc", source.RelativePath);
    }

    [Fact]
    public void Version1FileWithoutExtrasStillReadsWithNoSources()
    {
        var path = Path.Combine(_root, "v1.rbgconfig");
        new NativeAnalysisConfigurationStore(path).Write(new NativeAnalysisConfiguration(1, "Legacy", Plot, []));
        Assert.Empty(new NativeAnalysisConfigurationStore(path).Read().ExtrasOrEmpty.SourceList);
    }

    [Fact]
    public void HandWrittenSessionSourceInTheStoredShapeReads()
    {
        var path = Path.Combine(_root, "hand.rbgconfig");
        new NativeAnalysisConfigurationStore(path).Write(Config(new NativeFileReference("trace", "plain.asc", null, 5, null)));
        var text = File.ReadAllText(path);
        var patched = text.Replace("\"Length\": 5", "\"Length\": 7, \"SessionId\": \"x\", \"SessionFiles\": [ { \"RelativePath\": \"a.MF4\", \"Length\": 7 } ]");
        Assert.NotEqual(text, patched);
        File.WriteAllText(path, patched);
        var source = Assert.Single(new NativeAnalysisConfigurationStore(path).Read().ExtrasOrEmpty.SourceList);
        Assert.Equal("x", source.SessionId);
    }

    // ---- validation ----

    private static NativeFileReference Ref(
        string kind = "trace", string? sha = null, string id = "x", long length = 5,
        params NativeSessionFile[] files) =>
        new(kind, "0001", null, length, sha, id, files.Length == 0 ? [new NativeSessionFile("a.MF4", 5)] : files);

    [Theory]
    [InlineData("dbcKind")]
    [InlineData("withSha")]
    [InlineData("emptyFiles")]
    [InlineData("traversal")]
    [InlineData("rooted")]
    [InlineData("drive")]
    [InlineData("duplicate")]
    [InlineData("negativeFile")]
    [InlineData("negativeTotal")]
    [InlineData("tooMany")]
    [InlineData("blankId")]
    [InlineData("filesWithoutId")]
    [InlineData("controlChar")]
    public void InvalidSessionSourcesAreRejectedOnWriteAndOnRead(string which)
    {
        NativeFileReference source = which switch
        {
            "dbcKind" => Ref(kind: "dbc"),
            "withSha" => Ref(sha: new string('a', 64)),
            "emptyFiles" => new NativeFileReference("trace", "0001", null, 0, null, "x", []),
            "traversal" => Ref(files: [new NativeSessionFile("../a.MF4", 1)]),
            "rooted" => Ref(files: [new NativeSessionFile("/a.MF4", 1)]),
            "drive" => Ref(files: [new NativeSessionFile("C:\\a.MF4", 1)]),
            "duplicate" => Ref(files: [new NativeSessionFile("a.MF4", 1), new NativeSessionFile("./a.MF4", 1)]),
            "negativeFile" => Ref(files: [new NativeSessionFile("a.MF4", -1)]),
            "negativeTotal" => Ref(length: -1),
            "tooMany" => new NativeFileReference("trace", "0001", null, 1, null, "x",
                Enumerable.Range(0, 4097).Select(i => new NativeSessionFile($"f{i}.MF4", 1)).ToArray()),
            "blankId" => Ref(id: " "),
            "controlChar" => Ref(files: [new NativeSessionFile("a\nb.MF4", 1)]),
            _ => new NativeFileReference("trace", "0001", null, 1, null, null, [new NativeSessionFile("a.MF4", 1)]),
        };
        var store = new NativeAnalysisConfigurationStore(Path.Combine(_root, "bad.rbgconfig"));
        Assert.Throws<InvalidDataException>(() => store.Write(Config(source)));
    }

    [Fact]
    public void TooManySessionSourcesAreRejected()
    {
        var sources = Enumerable.Range(0, NativeAnalysisExtrasValidator_MaxSources + 1).Select(i => Ref(id: "s" + i)).ToArray();
        Assert.Throws<InvalidDataException>(() => new NativeAnalysisConfigurationStore(Path.Combine(_root, "x.rbgconfig")).Write(Config(sources)));
    }

    private const int NativeAnalysisExtrasValidator_MaxSources = 64;

    [Fact]
    public void ValidSessionWithBackslashFilePathsIsAcceptedAndStoredAsGiven()
    {
        var loaded = RoundTrip(Config(Ref(files: [new NativeSessionFile("sub\\a.MF4", 5)])));
        Assert.Equal("sub\\a.MF4", Assert.Single(Assert.Single(loaded.ExtrasOrEmpty.SourceList).SessionFiles!).RelativePath);
    }

    [Fact]
    public void NewerShapeWithAnUnknownSessionPropertyIsRefusedLikeEveryOtherUnknownProperty()
    {
        var path = Path.Combine(_root, "unk.rbgconfig");
        var dir = Session("0001", ("a.MF4", "1"));
        new NativeAnalysisConfigurationStore(path).Write(Config(NativeSourceReferenceChecker.DescribeSession(dir, "0001", ["a.MF4"])));
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"SessionId\"", "\"Future\": 1, \"SessionId\""));
        Assert.ThrowsAny<Exception>(() => new NativeAnalysisConfigurationStore(path).Read());
    }

    // ---- checking ----

    private NativeFileCheck CheckOne(NativeFileReference r, string searchDir, IEnumerable<string>? known = null) =>
        Assert.Single(NativeSourceReferenceChecker.Check([r], [searchDir], known));

    [Fact]
    public void UnchangedSessionIsFoundByRelativePathAndOpensAsOneKey()
    {
        var dir = Session("cfg/logs/0001", ("a.MF4", "1234"), ("b.MF4", "12"));
        var r = NativeSourceReferenceChecker.DescribeSession(dir, "DEV/0001", ["a.MF4", "b.MF4"], Path.Combine(_root, "cfg"));
        var check = CheckOne(r, Path.Combine(_root, "cfg"));
        Assert.Equal(NativeFileState.Ok, check.State);
        Assert.Equal(dir, check.ResolvedPath);
        Assert.Equal(SessionReferenceKey.Format(dir, "DEV/0001"), check.SessionKey);
        Assert.Contains("same files", check.Describe(), StringComparison.Ordinal);
    }

    [Fact]
    public void MovedConfigurationFindsTheSessionFolderByNameInTheSearchDirectory()
    {
        var dir = Session("cfg/logs/0001", ("a.MF4", "1234"));
        var r = NativeSourceReferenceChecker.DescribeSession(dir, "0001", ["a.MF4"], Path.Combine(_root, "cfg"));
        Session("elsewhere/0001", ("a.MF4", "1234"));
        var check = CheckOne(r, Path.Combine(_root, "elsewhere"));
        Assert.Equal(NativeFileState.Ok, check.State);
        Assert.Equal(Path.Combine(_root, "elsewhere", "0001"), check.ResolvedPath);
    }

    [Fact]
    public void WindowsStyleRelativeRootIsResolvedOnAnyPlatform()
    {
        Session("cfg/logs/DEV/0001", ("a.MF4", "1"));
        var r = new NativeFileReference("trace", "0001", "logs\\DEV\\0001", 1, null, "i", [new NativeSessionFile("a.MF4", 1)]);
        Assert.Equal(NativeFileState.Ok, CheckOne(r, Path.Combine(_root, "cfg")).State);
    }

    [Fact]
    public void MissingSessionFolderIsMissingAndHasNoKey()
    {
        var r = new NativeFileReference("trace", "nope", null, 1, null, "i", [new NativeSessionFile("a.MF4", 1)]);
        var check = CheckOne(r, _root);
        Assert.Equal(NativeFileState.Missing, check.State);
        Assert.Null(check.ResolvedPath);
        Assert.Null(check.SessionKey);
        Assert.Contains("folder not found", check.Describe(), StringComparison.Ordinal);
    }

    [Fact]
    public void MissingSplitMakesTheSessionIncompleteAndNotOpenable()
    {
        var dir = Session("cfg/0001", ("a.MF4", "1234"), ("b.MF4", "12"));
        var r = NativeSourceReferenceChecker.DescribeSession(dir, "i", ["a.MF4", "b.MF4"], Path.Combine(_root, "cfg"));
        File.Delete(Path.Combine(dir, "b.MF4"));
        var check = CheckOne(r, Path.Combine(_root, "cfg"));
        Assert.Equal(NativeFileState.SessionIncomplete, check.State);
        Assert.Null(check.SessionKey);
        Assert.Contains("missing", check.Describe(), StringComparison.Ordinal);
    }

    [Fact]
    public void ChangedSplitSizeIsALengthMismatch()
    {
        var dir = Session("cfg/0001", ("a.MF4", "1234"));
        var r = NativeSourceReferenceChecker.DescribeSession(dir, "i", ["a.MF4"], Path.Combine(_root, "cfg"));
        File.WriteAllText(Path.Combine(dir, "a.MF4"), "12345678");
        var check = CheckOne(r, Path.Combine(_root, "cfg"));
        Assert.Equal(NativeFileState.LengthMismatch, check.State);
        Assert.Null(check.SessionKey);
        Assert.Contains("modified", check.Describe(), StringComparison.Ordinal);
    }

    [Fact]
    public void ExtraFilesInTheFolderDoNotChangeTheResult()
    {
        var dir = Session("cfg/0001", ("a.MF4", "1234"));
        var r = NativeSourceReferenceChecker.DescribeSession(dir, "i", ["a.MF4"], Path.Combine(_root, "cfg"));
        File.WriteAllText(Path.Combine(dir, "extra.MF4"), "zz");
        Assert.Equal(NativeFileState.Ok, CheckOne(r, Path.Combine(_root, "cfg")).State);
    }

    [Fact]
    public void AnOpenSessionOfTheSameIdIsFoundByKeyEvenOutsideTheSearchDirectories()
    {
        var dir = Session("data/0001", ("a.MF4", "1234"));
        var r = NativeSourceReferenceChecker.DescribeSession(dir, "DEV/0001", ["a.MF4"], Path.Combine(_root, "cfg"));
        var check = CheckOne(r, Path.Combine(_root, "cfg"), [SessionReferenceKey.Format(dir, "DEV/0001")]);
        Assert.Equal(NativeFileState.Ok, check.State);
        Assert.Equal(dir, check.ResolvedPath);
    }

    [Fact]
    public void AnOpenSessionWithAnotherIdIsNotUsed()
    {
        var dir = Session("data/0001", ("a.MF4", "1234"));
        var r = NativeSourceReferenceChecker.DescribeSession(dir, "DEV/0001", ["a.MF4"], Path.Combine(_root, "cfg"));
        Assert.Equal(NativeFileState.Missing, CheckOne(r, Path.Combine(_root, "cfg"), [SessionReferenceKey.Format(dir, "OTHER")]).State);
    }

    [Fact]
    public void FileNamedLikeASessionFolderIsNotMistakenForOne()
    {
        File.WriteAllText(Path.Combine(_root, "0001"), "i am a file");
        var r = new NativeFileReference("trace", "0001", null, 1, null, "i", [new NativeSessionFile("a.MF4", 1)]);
        Assert.Equal(NativeFileState.Missing, CheckOne(r, _root).State);
    }

    [Fact]
    public void TamperedFileListWithTraversalIsReportedIncompleteNotFollowed()
    {
        Session("0001", ("a.MF4", "1"));
        File.WriteAllText(Path.Combine(_root, "secret.txt"), "s");
        var r = new NativeFileReference("trace", "0001", null, 1, null, "i", [new NativeSessionFile("../secret.txt", 1)]);
        Assert.Equal(NativeFileState.SessionIncomplete, CheckOne(r, _root).State);
    }

    [Fact]
    public void OrdinaryFileChecksAreUnaffectedBySessionSupport()
    {
        var path = Path.Combine(_root, "t.asc");
        File.WriteAllText(path, "hello");
        var r = NativeSourceReferenceChecker.Describe("trace", path, _root);
        Assert.False(r.IsSession);
        var check = CheckOne(r, _root);
        Assert.Equal(NativeFileState.Ok, check.State);
        Assert.Null(check.SessionKey);
        Assert.Contains("same file", check.Describe(), StringComparison.Ordinal);
    }

    [Fact]
    public void MixedReferencesAreCheckedIndividually()
    {
        var dir = Session("cfg/0001", ("a.MF4", "1234"));
        var plain = Path.Combine(_root, "cfg", "t.asc");
        File.WriteAllText(plain, "hello");
        var refs = new[]
        {
            NativeSourceReferenceChecker.Describe("trace", plain, Path.Combine(_root, "cfg")),
            NativeSourceReferenceChecker.DescribeSession(dir, "i", ["a.MF4"], Path.Combine(_root, "cfg")),
            new NativeFileReference("dbc", "gone.dbc", null, 1, null),
        };
        var checks = NativeSourceReferenceChecker.Check(refs, [Path.Combine(_root, "cfg")]);
        Assert.Equal(new[] { NativeFileState.Ok, NativeFileState.Ok, NativeFileState.Missing }, checks.Select(c => c.State));
    }

    [Fact]
    public void SessionReferencesRoundTripBitIdenticallyWhenWrittenTwice()
    {
        var dir = Session("cfg/0001", ("a.MF4", "1234"), ("b.MF4", "12"));
        var reference = NativeSourceReferenceChecker.DescribeSession(dir, "i", ["a.MF4", "b.MF4"], Path.Combine(_root, "cfg"));
        var first = Written(Config(reference));
        var again = Written(RoundTrip(Config(reference)));
        Assert.Equal(first, again);
    }

    [Fact]
    public void RecordEqualityHoldsForIdenticalSessionReferencesBecauseFileListsAreCompared()
    {
        var a = Ref();
        var back = RoundTrip(Config(a)).ExtrasOrEmpty.SourceList[0];
        Assert.Equal(a.SessionFiles, back.SessionFiles);
        Assert.Equal(a.SessionId, back.SessionId);
    }

    // ---- untrusted folder name / relative path ----

    private static NativeFileReference Named(string name, string? relative = null) =>
        new("trace", name, relative, 5, null, "x", [new NativeSessionFile("a.MF4", 5)]);

    [Theory]
    [InlineData("C:\\Users\\x\\Documents")]
    [InlineData("/etc")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("..\\..\\Other")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("\\\\server\\share\\logs")]
    [InlineData("C:")]
    public void SessionFolderNamesThatAreNotSimpleNamesAreRejected(string name)
    {
        var store = new NativeAnalysisConfigurationStore(Path.Combine(_root, "bad.rbgconfig"));
        Assert.Throws<InvalidDataException>(() => store.Write(Config(Named(name))));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../..")]
    [InlineData("a/../../b")]
    [InlineData("..\\..")]
    [InlineData("/abs")]
    [InlineData("C:\\x")]
    [InlineData("\\\\server\\share")]
    public void SessionRelativePathsThatEscapeAreRejected(string relative)
    {
        var store = new NativeAnalysisConfigurationStore(Path.Combine(_root, "bad.rbgconfig"));
        Assert.Throws<InvalidDataException>(() => store.Write(Config(Named("0001", relative))));
    }

    [Fact]
    public void SafeRelativeSessionPathsWithMixedSeparatorsAreAccepted()
    {
        var loaded = RoundTrip(Config(Named("0001", "logs\\DEV1/0001")));
        Assert.Equal("logs\\DEV1/0001", Assert.Single(loaded.ExtrasOrEmpty.SourceList).RelativePath);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../outside")]
    [InlineData("..\\outside")]
    [InlineData("sub/../../outside")]
    public void CheckNeverLocatesASessionOutsideTheSearchDirectory(string name)
    {
        var outside = Session("outside", ("a.MF4", "12345"));
        var cfg = Path.Combine(_root, "cfg");
        Directory.CreateDirectory(cfg);
        foreach (var reference in new[] { Named(name), Named("0001", name) })
        {
            var check = Assert.Single(NativeSourceReferenceChecker.Check([reference], [cfg]));
            Assert.Equal(NativeFileState.Missing, check.State);
            Assert.Null(check.ResolvedPath);
        }
    }

    [Fact]
    public void CheckNeverLocatesASessionThroughARootedName()
    {
        var outside = Session("outside2", ("a.MF4", "12345"));
        var cfg = Path.Combine(_root, "cfg");
        Directory.CreateDirectory(cfg);
        var check = Assert.Single(NativeSourceReferenceChecker.Check([Named(outside)], [cfg]));
        Assert.Equal(NativeFileState.Missing, check.State);
        check = Assert.Single(NativeSourceReferenceChecker.Check([Named("0001", outside)], [cfg]));
        Assert.Equal(NativeFileState.Missing, check.State);
    }

    [Fact]
    public void CheckStillFindsASessionByNameAndByRelativePathInsideTheSearchDirectory()
    {
        var cfg = Path.Combine(_root, "cfg");
        Session("cfg/logs/0001", ("a.MF4", "12345"));
        Assert.Equal(NativeFileState.Ok, Assert.Single(NativeSourceReferenceChecker.Check([Named("0001", "logs/0001")], [cfg])).State);
        Session("cfg/0002", ("a.MF4", "12345"));
        Assert.Equal(NativeFileState.Ok, Assert.Single(NativeSourceReferenceChecker.Check([Named("0002")], [cfg])).State);
    }
}
