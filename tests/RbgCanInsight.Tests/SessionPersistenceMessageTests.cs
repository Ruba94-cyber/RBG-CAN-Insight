using RbgCanInsight.Analysis;
using RbgCanInsight.TraceIO.Sessions;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>Guards for the places that cannot store a log session, configuration problem texts and export-name helpers.</summary>
public sealed class SessionPersistenceMessageTests
{
    private static string Key(string id) => SessionReferenceKey.Format("/data/card", id);

    [Fact]
    public void ContainsSessionDetectsAKeyAmongPaths()
    {
        Assert.True(SessionPersistenceMessages.ContainsSession(["a.asc", Key("A/B")]));
        Assert.False(SessionPersistenceMessages.ContainsSession(["a.asc", "b.blf", null]));
        Assert.False(SessionPersistenceMessages.ContainsSession([]));
    }

    [Fact]
    public void MessagesAreEnglishAndPointToProjects()
    {
        Assert.Contains(".rbgproj", SessionPersistenceMessages.SavedSessionFile, StringComparison.Ordinal);
        Assert.Contains(".rbgproj", SessionPersistenceMessages.SavedStudioAnalysis, StringComparison.Ordinal);
        Assert.DoesNotContain("rbgsession:", SessionPersistenceMessages.SavedSessionFile, StringComparison.Ordinal);
    }

    private static NativeFileReference SessionRef() =>
        new(NativeSourceReferenceChecker.KindTrace, "card", null, 10, null, "A/B", [new NativeSessionFile("A/B/1.MF4", 10)]);

    [Theory]
    [InlineData(NativeFileState.Ok, 0)]
    [InlineData(NativeFileState.Missing, 1)]
    [InlineData(NativeFileState.SessionIncomplete, 1)]
    [InlineData(NativeFileState.LengthMismatch, 1)]
    public void ConfigurationProblemsListEverythingButOk(NativeFileState state, int expected) =>
        Assert.Equal(expected, SessionPersistenceMessages.ConfigurationProblems([new NativeFileCheck(SessionRef(), state, "/x")]).Count);

    [Fact]
    public void IncompleteSessionTextSaysAFileIsMissingAndNeverShowsAKey()
    {
        var text = new NativeFileCheck(SessionRef(), NativeFileState.SessionIncomplete, "/x").Describe();
        Assert.Contains("recorded file is missing", text, StringComparison.Ordinal);
        Assert.DoesNotContain("rbgsession", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/x/trace.asc", "trace")]
    [InlineData("rbgsession:/r|A%7CB", "A")]
    public void SafeFileStemStripsExtensionsAndKeys(string path, string expectedStart) =>
        Assert.StartsWith(expectedStart, SourceDisplayName.SafeFileStem(path), StringComparison.Ordinal);

    [Fact]
    public void SafeFileStemNeverContainsPathSeparators()
    {
        var stem = SourceDisplayName.SafeFileStem(SessionReferenceKey.Format("/data/card", "2F6913DB/00000001"));
        Assert.DoesNotContain('/', stem);
        Assert.DoesNotContain('\\', stem);
        Assert.Equal("2F6913DB _ 00000001", stem);
    }

    [Fact]
    public void SafeFileStemOfNothingIsEmpty() => Assert.Equal(string.Empty, SourceDisplayName.SafeFileStem(null));

    [Fact]
    public void WarningColumnTextCoversNoneOneAndMany()
    {
        LogSessionCatalogRow Row(params string[] warnings) =>
            new(new LogSessionKey("/r", "i"), "n", "d", "s", "e", "u", 1, "1 B", warnings);
        Assert.Equal(string.Empty, SessionPickerModel.WarningText(Row()));
        Assert.Equal("one", SessionPickerModel.WarningText(Row("one")));
        Assert.Equal("one (+1 more)", SessionPickerModel.WarningText(Row("one", "two")));
        Assert.Equal("one\ntwo", SessionPickerModel.WarningTooltip(Row("one", "two")));
    }

    [Fact]
    public void SessionReferenceKeyRoundTripsEscapedCharacters()
    {
        var key = SessionReferenceKey.Format("/data/a|b%c", "x|y");
        Assert.True(SessionReferenceKey.TryParse(key, out var root, out var id));
        Assert.Equal("/data/a|b%c", root);
        Assert.Equal("x|y", id);
        Assert.Equal("x|y", SourceDisplayName.Label(key));
    }
}
