using System.Text.Json;
using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.TraceIO.Sessions;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>Projects that reference a log session (root folder + id + relative file list) instead of one file.</summary>
public sealed class ProjectSessionPersistenceTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "rbgsessproj-" + Guid.NewGuid().ToString("N"));

    public ProjectSessionPersistenceTests() => Directory.CreateDirectory(_base);
    public void Dispose() { try { Directory.Delete(_base, true); } catch { } }

    private string Dir(string rel)
    {
        var p = Path.Combine(_base, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(p);
        return p;
    }

    private string File_(string rel, string content)
    {
        var p = Path.Combine(_base, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        return p;
    }

    private string ProjectPath(string rel = "proj/a.rbgproj") => Path.Combine(_base, rel.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>A session folder below the project directory with two splits.</summary>
    private (string Root, string[] Files) InsideSession(string root = "proj/logs/DEV1/0001")
    {
        File_(root + "/00000001.MF4", "aaaa");
        File_(root + "/00000002.MF4", "bbbbbb");
        return (Path.Combine(_base, root.Replace('/', Path.DirectorySeparatorChar)), ["00000001.MF4", "00000002.MF4"]);
    }

    private ProjectLoadResult SaveAndLoad(AnalysisProject p, string? projectPath = null)
    {
        projectPath ??= ProjectPath();
        ProjectStore.Save(projectPath, p);
        return ProjectStore.Load(projectPath);
    }

    private AnalysisProject WithSessions(params TraceFileRef[] refs)
    {
        var p = new AnalysisProject { Name = "S" };
        p.TraceFiles.AddRange(refs);
        return p;
    }

    // ---- creating references ----

    [Fact]
    public void SessionRefInsideTheProjectDirectoryIsRelativeAndRecordsSizes()
    {
        var (root, files) = InsideSession();
        var r = ProjectStore.CreateSessionRef(ProjectPath(), root, "DEV1/0001", files);
        Assert.Equal("logs/DEV1/0001", r.Path);
        Assert.False(r.External);
        Assert.True(r.IsSession);
        Assert.Equal("DEV1/0001", r.SessionId);
        Assert.Equal(new[] { 4L, 6L }, r.SessionFiles!.Select(f => f.Length));
        Assert.Equal(files, r.SessionFiles!.Select(f => f.Path));
        Assert.Null(r.Sha256);
    }

    [Fact]
    public void SessionRefOutsideTheProjectDirectoryIsExternalWithAbsoluteRoot()
    {
        var (root, files) = InsideSession("elsewhere/0001");
        var r = ProjectStore.CreateSessionRef(ProjectPath(), root, "0001", files);
        Assert.True(r.External);
        Assert.Equal(root, r.Path);
    }

    [Fact]
    public void SessionRootEqualToTheProjectDirectoryIsDotAndResolves()
    {
        var root = Dir("proj");
        File_("proj/x_1.asc", "1");
        var r = ProjectStore.CreateSessionRef(ProjectPath(), root, "x_1.asc", ["x_1.asc"]);
        Assert.Equal(".", r.Path);
        Assert.False(r.External);
        Assert.Equal(root, ProjectStore.ResolvePath(ProjectPath(), r));
    }

    [Fact]
    public void PlainFileRefsStillRejectDotAsPath()
    {
        Dir("proj");
        var r = new TraceFileRef { Path = "." };
        Assert.Null(ProjectStore.ResolvePath(ProjectPath(), r));
    }

    [Fact]
    public void SessionRefWithTrailingSeparatorOnTheRootIsTheSameRef()
    {
        var (root, files) = InsideSession();
        var a = ProjectStore.CreateSessionRef(ProjectPath(), root, "i", files);
        var b = ProjectStore.CreateSessionRef(ProjectPath(), root + Path.DirectorySeparatorChar, "i", files);
        Assert.Equal(a.Path, b.Path);
    }

    [Fact]
    public void CreateSessionRefNormalisesBackslashesInTheFileList()
    {
        var (root, _) = InsideSession();
        File_("proj/logs/DEV1/0001/sub/c.MF4", "c");
        var r = ProjectStore.CreateSessionRef(ProjectPath(), root, "i", ["00000001.MF4", "sub\\c.MF4", "./00000002.MF4"]);
        Assert.Equal(new[] { "00000001.MF4", "sub/c.MF4", "00000002.MF4" }, r.SessionFiles!.Select(f => f.Path));
    }

    [Theory]
    [InlineData("../x.MF4")]
    [InlineData("a/../../x.MF4")]
    [InlineData("/etc/x.MF4")]
    [InlineData("C:\\x.MF4")]
    [InlineData("")]
    public void CreateSessionRefRejectsUnsafeFilePaths(string file)
    {
        var (root, _) = InsideSession();
        Assert.Throws<ArgumentException>(() => ProjectStore.CreateSessionRef(ProjectPath(), root, "i", [file]));
    }

    [Fact]
    public void CreateSessionRefFailsForMissingFolderMissingFileOrEmptyList()
    {
        var (root, _) = InsideSession();
        Assert.Throws<DirectoryNotFoundException>(() => ProjectStore.CreateSessionRef(ProjectPath(), root + "_nope", "i", ["a"]));
        Assert.Throws<FileNotFoundException>(() => ProjectStore.CreateSessionRef(ProjectPath(), root, "i", ["nope.MF4"]));
        Assert.Throws<ArgumentException>(() => ProjectStore.CreateSessionRef(ProjectPath(), root, "i", []));
        Assert.Throws<ArgumentException>(() => ProjectStore.CreateSessionRef(ProjectPath(), root, " ", ["00000001.MF4"]));
    }

    // ---- save / load round trip ----

    [Fact]
    public void SessionRefRoundTripsThroughSaveAndLoadAndIsClean()
    {
        var (root, files) = InsideSession();
        var loaded = SaveAndLoad(WithSessions(ProjectStore.CreateSessionRef(ProjectPath(), root, "DEV1/0001", files)));
        Assert.True(loaded.IsClean);
        var r = Assert.Single(loaded.Project.TraceFiles);
        Assert.Equal("DEV1/0001", r.SessionId);
        Assert.Equal("logs/DEV1/0001", r.Path);
        Assert.Equal(2, r.SessionFiles!.Count);
        Assert.Equal(6, r.SessionFiles[1].Length);
    }

    [Fact]
    public void SavedJsonCarriesSessionFieldsOnlyForSessions()
    {
        var (root, files) = InsideSession();
        var plain = File_("proj/t.asc", "x");
        var p = WithSessions(
            ProjectStore.CreateFileRef<TraceFileRef>(ProjectPath(), plain),
            ProjectStore.CreateSessionRef(ProjectPath(), root, "i", files));
        ProjectStore.Save(ProjectPath(), p);
        using var doc = JsonDocument.Parse(File.ReadAllText(ProjectPath()));
        var traces = doc.RootElement.GetProperty("traceFiles").EnumerateArray().ToArray();
        Assert.False(traces[0].TryGetProperty("sessionId", out _));
        Assert.False(traces[0].TryGetProperty("sessionFiles", out _));
        Assert.Equal("i", traces[1].GetProperty("sessionId").GetString());
        Assert.Equal("00000001.MF4", traces[1].GetProperty("sessionFiles")[0].GetProperty("path").GetString());
    }

    [Fact]
    public void SchemaVersionStaysOneBecauseTheChangeIsAdditive()
    {
        var (root, files) = InsideSession();
        ProjectStore.Save(ProjectPath(), WithSessions(ProjectStore.CreateSessionRef(ProjectPath(), root, "i", files)));
        using var doc = JsonDocument.Parse(File.ReadAllText(ProjectPath()));
        Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
    }

    [Fact]
    public void SaveIsDeterministicForSessionRefs()
    {
        var (root, files) = InsideSession();
        var p = WithSessions(ProjectStore.CreateSessionRef(ProjectPath(), root, "i", files));
        p.CreatedUtc = p.ModifiedUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        ProjectStore.Save(ProjectPath(), p);
        var first = File.ReadAllText(ProjectPath());
        ProjectStore.Save(ProjectPath(), ProjectStore.Load(ProjectPath()).Project);
        Assert.Equal(first, File.ReadAllText(ProjectPath()));
    }

    [Fact]
    public void UnknownPropertiesOnSessionRefsAndFilesArePreserved()
    {
        var (root, files) = InsideSession();
        ProjectStore.Save(ProjectPath(), WithSessions(ProjectStore.CreateSessionRef(ProjectPath(), root, "i", files)));
        var json = File.ReadAllText(ProjectPath())
            .Replace("\"sessionId\": \"i\"", "\"sessionId\": \"i\", \"futureRef\": 7")
            .Replace("\"path\": \"00000001.MF4\"", "\"path\": \"00000001.MF4\", \"futureFile\": true");
        File.WriteAllText(ProjectPath(), json);
        var reloaded = ProjectStore.Load(ProjectPath());
        ProjectStore.Save(ProjectPath(), reloaded.Project);
        var text = File.ReadAllText(ProjectPath());
        Assert.Contains("futureRef", text, StringComparison.Ordinal);
        Assert.Contains("futureFile", text, StringComparison.Ordinal);
    }

    // ---- old projects ----

    [Fact]
    public void OldProjectWithoutSessionFieldsLoadsExactlyAsBefore()
    {
        File_("proj/data/t.blf", "trace-bytes");
        File_("proj/old.rbgproj", """
            {
              "schemaVersion": 1,
              "name": "Old",
              "traceFiles": [ { "path": "data/t.blf", "external": false, "length": 11 } ],
              "traceMergeMode": "Sequential"
            }
            """);
        var loaded = ProjectStore.Load(ProjectPath("proj/old.rbgproj"));
        var r = Assert.Single(loaded.Project.TraceFiles);
        Assert.False(r.IsSession);
        Assert.Null(r.SessionId);
        Assert.Null(r.SessionFiles);
        Assert.True(loaded.IsClean);
        var plan = ProjectAssembler.Plan(ProjectPath("proj/old.rbgproj"), loaded, openChangedFiles: false);
        Assert.Equal(Path.Combine(_base, "proj", "data", "t.blf"), Assert.Single(plan.TracePaths));
    }

    [Fact]
    public void OldProjectResavedByThisVersionStaysFreeOfSessionFields()
    {
        File_("proj/data/t.blf", "trace-bytes");
        File_("proj/old.rbgproj", """{ "schemaVersion": 1, "name": "Old", "traceFiles": [ { "path": "data/t.blf", "external": false } ] }""");
        var loaded = ProjectStore.Load(ProjectPath("proj/old.rbgproj"));
        ProjectStore.Save(ProjectPath("proj/old.rbgproj"), loaded.Project);
        var text = File.ReadAllText(ProjectPath("proj/old.rbgproj"));
        Assert.DoesNotContain("session", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SessionFilesWithoutASessionIdAreDroppedAsStraySessionData()
    {
        File_("proj/data/t.blf", "x");
        File_("proj/odd.rbgproj", """
            { "schemaVersion": 1, "traceFiles": [ { "path": "data/t.blf", "sessionFiles": [ { "path": "a", "length": 1 } ] } ] }
            """);
        var r = Assert.Single(ProjectStore.Load(ProjectPath("proj/odd.rbgproj")).Project.TraceFiles);
        Assert.Null(r.SessionFiles);
        Assert.False(r.IsSession);
    }

    // ---- missing / changed / external ----

    [Fact]
    public void MissingSessionFolderIsReportedAndNotPlanned()
    {
        var (root, files) = InsideSession();
        var p = WithSessions(ProjectStore.CreateSessionRef(ProjectPath(), root, "i", files));
        ProjectStore.Save(ProjectPath(), p);
        Directory.Delete(root, true);
        var loaded = ProjectStore.Load(ProjectPath());
        var issue = Assert.Single(loaded.Issues);
        Assert.Equal(ProjectIssueKind.MissingFile, issue.Kind);
        Assert.Equal("i", issue.SessionId);
        var plan = ProjectAssembler.Plan(ProjectPath(), loaded, openChangedFiles: true);
        Assert.Empty(plan.TracePaths);
        Assert.Contains("session i", ProjectAssembler.Describe(Assert.Single(plan.Skipped)), StringComparison.Ordinal);
    }

    [Fact]
    public void MissingSplitFileIsReportedAsMissingEvenWhenOpeningChangedFiles()
    {
        var (root, files) = InsideSession();
        ProjectStore.Save(ProjectPath(), WithSessions(ProjectStore.CreateSessionRef(ProjectPath(), root, "i", files)));
        File.Delete(Path.Combine(root, "00000002.MF4"));
        var loaded = ProjectStore.Load(ProjectPath());
        var issue = Assert.Single(loaded.Issues);
        Assert.Equal(ProjectIssueKind.MissingFile, issue.Kind);
        Assert.Contains("00000002.MF4", issue.Message, StringComparison.Ordinal);
        Assert.Empty(ProjectAssembler.Plan(ProjectPath(), loaded, openChangedFiles: true).TracePaths);
    }

    [Fact]
    public void ChangedSplitSizeBlocksAutoOpenUnlessTheUserAllowsChangedFiles()
    {
        var (root, files) = InsideSession();
        ProjectStore.Save(ProjectPath(), WithSessions(ProjectStore.CreateSessionRef(ProjectPath(), root, "i", files)));
        File.WriteAllText(Path.Combine(root, "00000001.MF4"), "much longer content now");
        var loaded = ProjectStore.Load(ProjectPath());
        Assert.Equal(ProjectIssueKind.LengthMismatch, Assert.Single(loaded.Issues).Kind);
        Assert.True(ProjectAssembler.HasChangedFiles(loaded));
        Assert.Empty(ProjectAssembler.Plan(ProjectPath(), loaded, openChangedFiles: false).TracePaths);
        Assert.Single(ProjectAssembler.Plan(ProjectPath(), loaded, openChangedFiles: true).TracePaths);
    }

    [Fact]
    public void ExternalSessionRootWarnsAndIsNeverAutoOpened()
    {
        var (root, files) = InsideSession("elsewhere/0001");
        var loaded = SaveAndLoad(WithSessions(ProjectStore.CreateSessionRef(ProjectPath(), root, "0001", files)));
        var issue = Assert.Single(loaded.Issues);
        Assert.Equal(ProjectIssueKind.ExternalPathNotRead, issue.Kind);
        Assert.Equal("0001", issue.SessionId);
        var plan = ProjectAssembler.Plan(ProjectPath(), loaded, openChangedFiles: true);
        Assert.Empty(plan.TracePaths);
        Assert.Contains("not opened automatically", ProjectAssembler.Describe(Assert.Single(plan.Skipped)), StringComparison.Ordinal);
    }

    [Fact]
    public void SessionWithNoRecordedFilesCannotBeVerified()
    {
        Dir("proj/logs");
        File_("proj/p.rbgproj", """{ "schemaVersion": 1, "traceFiles": [ { "path": "logs", "sessionId": "x" } ] }""");
        var loaded = ProjectStore.Load(ProjectPath("proj/p.rbgproj"));
        Assert.Equal(ProjectIssueKind.NoIntegrityRecord, Assert.Single(loaded.Issues).Kind);
        Assert.Empty(ProjectAssembler.Plan(ProjectPath("proj/p.rbgproj"), loaded, true).TracePaths);
    }

    [Theory]
    [InlineData("../outside/x.MF4")]
    [InlineData("a/../../x.MF4")]
    [InlineData("/abs/x.MF4")]
    [InlineData("C:/abs/x.MF4")]
    public void HostileSessionFilePathsInAProjectAreRefused(string hostile)
    {
        Dir("proj/logs");
        File_("proj/outside/x.MF4", "1");
        var json = $$"""{ "schemaVersion": 1, "traceFiles": [ { "path": "logs", "sessionId": "x", "sessionFiles": [ { "path": {{JsonSerializer.Serialize(hostile)}}, "length": 1 } ] } ] }""";
        File_("proj/p.rbgproj", json);
        var loaded = ProjectStore.Load(ProjectPath("proj/p.rbgproj"));
        Assert.Equal(ProjectIssueKind.PathEscapesProject, Assert.Single(loaded.Issues).Kind);
        Assert.Empty(ProjectAssembler.Plan(ProjectPath("proj/p.rbgproj"), loaded, true).TracePaths);
    }

    [Fact]
    public void SessionRootThatEscapesTheProjectDirectoryIsRefused()
    {
        File_("proj/p.rbgproj", """{ "schemaVersion": 1, "traceFiles": [ { "path": "../other", "sessionId": "x", "sessionFiles": [ { "path": "a", "length": 1 } ] } ] }""");
        Dir("other");
        var loaded = ProjectStore.Load(ProjectPath("proj/p.rbgproj"));
        Assert.Equal(ProjectIssueKind.PathEscapesProject, Assert.Single(loaded.Issues).Kind);
    }

    // ---- Windows vs POSIX separators ----

    [Fact]
    public void WindowsSeparatorsInRootAndFilesAreNormalisedOnLoad()
    {
        InsideSession();
        File_("proj/logs/DEV1/0001/sub/c.MF4", "ccc");
        File_("proj/w.rbgproj", """
            { "schemaVersion": 1, "traceFiles": [ { "path": "logs\\DEV1\\0001", "sessionId": "DEV1\\0001",
              "sessionFiles": [ { "path": "00000001.MF4", "length": 4 }, { "path": "sub\\c.MF4", "length": 3 } ] } ] }
            """);
        var loaded = ProjectStore.Load(ProjectPath("proj/w.rbgproj"));
        Assert.True(loaded.IsClean, string.Join("; ", loaded.Issues.Select(i => i.Message)));
        Assert.Equal("sub/c.MF4", loaded.Project.TraceFiles[0].SessionFiles![1].Path);
        var plan = ProjectAssembler.Plan(ProjectPath("proj/w.rbgproj"), loaded, false);
        Assert.Equal(Path.Combine(_base, "proj", "logs", "DEV1", "0001"), Assert.Single(plan.TracePaths).Split('|')[0][SessionReferenceKey.Prefix.Length..]);
    }

    [Theory]
    [InlineData("a/b.MF4", "a/b.MF4")]
    [InlineData("a\\b.MF4", "a/b.MF4")]
    [InlineData("./a//b.MF4", "a/b.MF4")]
    [InlineData(".\\a\\.\\b.MF4", "a/b.MF4")]
    [InlineData("a/b/", "a/b")]
    public void RelativePathNormalisationUsesForwardSlashes(string input, string expected)
    {
        Assert.True(SessionRelativePath.TryNormalize(input, out var n));
        Assert.Equal(expected, n);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".")]
    [InlineData("./")]
    [InlineData("..")]
    [InlineData("a/../b")]
    [InlineData("a\\..\\b")]
    [InlineData("/a")]
    [InlineData("\\a")]
    [InlineData("\\\\server\\share\\a")]
    [InlineData("C:\\a")]
    [InlineData("c:a")]
    [InlineData("a\0b")]
    [InlineData("a\nb")]
    public void RelativePathNormalisationRefusesUnsafeInput(string? input) =>
        Assert.False(SessionRelativePath.TryNormalize(input, out _));

    // ---- plan / key ----

    [Fact]
    public void PlanProducesTheSameKeyTheTraceLayerUses()
    {
        var (root, files) = InsideSession();
        var loaded = SaveAndLoad(WithSessions(ProjectStore.CreateSessionRef(ProjectPath(), root, "DEV1/0001", files)));
        var plan = ProjectAssembler.Plan(ProjectPath(), loaded, false);
        Assert.Equal(new LogSessionKey(LocalLogFileProvider.Instance.NormalizeRoot(root), "DEV1/0001").ToString(), Assert.Single(plan.TracePaths));
    }

    [Theory]
    [InlineData("/data/logs", "DEV/0001")]
    [InlineData("/data/logs", "a|b")]
    [InlineData("/data/100%/logs", "a%7Cb")]
    [InlineData("C:\\logs\\x", "0001")]
    [InlineData("/data/logs", "sp ace/ü.MF4")]
    public void SessionReferenceKeyMatchesTheTraceLayerKeyAndRoundTrips(string root, string id)
    {
        var text = SessionReferenceKey.Format(root, id);
        Assert.Equal(new LogSessionKey(root, id).ToString(), text);
        Assert.True(SessionReferenceKey.TryParse(text, out var r, out var i));
        Assert.Equal((root, id), (r, i));
        Assert.True(LogSessionKey.TryParse(text, out var parsed));
        Assert.Equal((root, id), (parsed.Root, parsed.Id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("C:\\logs\\a.asc")]
    [InlineData("rbgsession:")]
    [InlineData("rbgsession:root")]
    [InlineData("rbgsession:|id")]
    [InlineData("rbgsession:root|")]
    [InlineData("rbgsession:a|b|c")]
    [InlineData("rbgsession:a%ZZ|b")]
    [InlineData("rbgsession:a%|b")]
    public void SessionReferenceKeyRejectsMalformedText(string? text)
    {
        Assert.False(SessionReferenceKey.TryParse(text, out _, out _));
        Assert.Equal(LogSessionKey.TryParse(text, out _), SessionReferenceKey.TryParse(text, out _, out _));
    }

    [Fact]
    public void TwoSessionsOfTheSameRootAreBlockedIndependently()
    {
        var (root, files) = InsideSession();
        File_("proj/logs/DEV1/0001/other_1.asc", "zz");
        var good = ProjectStore.CreateSessionRef(ProjectPath(), root, "A", [files[0]]);
        var changed = ProjectStore.CreateSessionRef(ProjectPath(), root, "B", ["other_1.asc"]);
        ProjectStore.Save(ProjectPath(), WithSessions(good, changed));
        File.WriteAllText(Path.Combine(root, "other_1.asc"), "different length now");
        var loaded = ProjectStore.Load(ProjectPath());
        var plan = ProjectAssembler.Plan(ProjectPath(), loaded, openChangedFiles: false);
        var only = Assert.Single(plan.TracePaths);
        Assert.True(SessionReferenceKey.TryParse(only, out _, out var id));
        Assert.Equal("A", id);
        Assert.Equal("B", Assert.Single(plan.Skipped).SessionId);
    }

    [Fact]
    public void PlanKeepsTheOrderOfMixedFileAndSessionSources()
    {
        var (root, files) = InsideSession();
        var plain1 = File_("proj/one.asc", "1");
        var plain2 = File_("proj/two.asc", "22");
        var p = WithSessions(
            ProjectStore.CreateFileRef<TraceFileRef>(ProjectPath(), plain1),
            ProjectStore.CreateSessionRef(ProjectPath(), root, "S", files),
            ProjectStore.CreateFileRef<TraceFileRef>(ProjectPath(), plain2));
        var plan = ProjectAssembler.Plan(ProjectPath(), SaveAndLoad(p), false);
        Assert.Equal(3, plan.TracePaths.Count);
        Assert.Equal(plain1, plan.TracePaths[0]);
        Assert.True(SessionReferenceKey.IsSessionKey(plan.TracePaths[1]));
        Assert.Equal(plain2, plan.TracePaths[2]);
    }

    // ---- capture ----

    private ProjectSessionSource? Resolver(string key, string root, string[] files) =>
        SessionReferenceKey.TryParse(key, out _, out var id) ? new ProjectSessionSource(root, id, files) : null;

    [Fact]
    public void CaptureStoresSessionSourcesInOrderNextToOrdinaryFiles()
    {
        var (root, files) = InsideSession();
        var plain = File_("proj/one.asc", "1");
        var key = SessionReferenceKey.Format(root, "DEV1/0001");
        var capture = ProjectAssembler.Capture(ProjectPath(), null, [plain, key], [], [], [], "Sequential",
            k => Resolver(k, root, files));
        Assert.Empty(capture.SkippedFiles);
        Assert.Equal(2, capture.Project.TraceFiles.Count);
        Assert.False(capture.Project.TraceFiles[0].IsSession);
        Assert.Equal("DEV1/0001", capture.Project.TraceFiles[1].SessionId);
        Assert.Equal("Sequential", capture.Project.TraceMergeMode);
    }

    [Fact]
    public void CaptureWithoutAResolverSkipsSessionsInsteadOfWritingAnUnverifiableRef()
    {
        var (root, _) = InsideSession();
        var key = SessionReferenceKey.Format(root, "x");
        var capture = ProjectAssembler.Capture(ProjectPath(), null, [key], [], [], []);
        Assert.Empty(capture.Project.TraceFiles);
        Assert.Equal(key, Assert.Single(capture.SkippedFiles));
    }

    [Fact]
    public void CaptureSkipsASessionWhoseFilesVanished()
    {
        var (root, _) = InsideSession();
        var key = SessionReferenceKey.Format(root, "x");
        var capture = ProjectAssembler.Capture(ProjectPath(), null, [key], [], [], [], "ByTime",
            _ => new ProjectSessionSource(root, "x", ["gone.MF4"]));
        Assert.Empty(capture.Project.TraceFiles);
        Assert.Single(capture.SkippedFiles);
    }

    [Fact]
    public void CaptureSkipsASessionWithUnsafeFilePaths()
    {
        var (root, _) = InsideSession();
        var capture = ProjectAssembler.Capture(ProjectPath(), null, [SessionReferenceKey.Format(root, "x")], [], [], [], "ByTime",
            _ => new ProjectSessionSource(root, "x", ["../x"]));
        Assert.Empty(capture.Project.TraceFiles);
    }

    [Fact]
    public void CaptureRemovesDuplicateSessionKeys()
    {
        var (root, files) = InsideSession();
        var key = SessionReferenceKey.Format(root, "x");
        var capture = ProjectAssembler.Capture(ProjectPath(), null, [key, key], [], [], [], "ByTime", k => Resolver(k, root, files));
        Assert.Single(capture.Project.TraceFiles);
    }

    [Fact]
    public void CaptureKeepsAnnotationsOfAnExistingProjectWhenSessionsReplaceFiles()
    {
        var (root, files) = InsideSession();
        var existing = new AnalysisProject { Name = "Keep" };
        existing.Annotations.Add(new ProjectAnnotation { Id = "A1", Title = "note" });
        var capture = ProjectAssembler.Capture(ProjectPath(), existing, [SessionReferenceKey.Format(root, "x")], [], [], [], "ByTime",
            k => Resolver(k, root, files));
        Assert.Equal("A1", Assert.Single(capture.Project.Annotations).Id);
        Assert.True(Assert.Single(capture.Project.TraceFiles).IsSession);
    }

    [Fact]
    public void CaptureOverloadWithASingleTracePathStillWorksForOrdinaryFiles()
    {
        var plain = File_("proj/one.asc", "1");
        var capture = ProjectAssembler.Capture(ProjectPath(), null, plain, [], [], []);
        Assert.False(Assert.Single(capture.Project.TraceFiles).IsSession);
    }

    [Fact]
    public void CapturedProjectReopensToTheSameSessionKey()
    {
        var (root, files) = InsideSession();
        var key = SessionReferenceKey.Format(LocalLogFileProvider.Instance.NormalizeRoot(root), "DEV1/0001");
        var capture = ProjectAssembler.Capture(ProjectPath(), null, [key], [], [], [], "ByTime", k => Resolver(k, root, files));
        var plan = ProjectAssembler.Plan(ProjectPath(), SaveAndLoad(capture.Project), false);
        Assert.Equal(key, Assert.Single(plan.TracePaths));
    }
}
