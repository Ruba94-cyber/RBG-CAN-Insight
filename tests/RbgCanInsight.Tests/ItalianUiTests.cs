using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>The Italian interface: every fixed text of the windows has its translation, and nothing translates text that is not there.</summary>
public sealed class ItalianUiTests
{
    private static string AppDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "RbgCanInsight.sln")))
            directory = directory.Parent;
        return Path.Combine(directory!.FullName, "src", "RbgCanInsight.App");
    }

    private static Dictionary<string, string> Italian() =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(AppDirectory(), "Localization", "it.json")))!;

    private static IEnumerable<string> Keys() =>
        Directory.EnumerateFiles(AppDirectory(), "*.xaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(path => Regex.Matches(File.ReadAllText(path), @"\{l:T '((?:[^'\\]|\\.)*)'\}"))
            .Select(match => UiTextKey.Of(System.Net.WebUtility.HtmlDecode(match.Value))!);

    [Fact]
    public void EveryTranslatedTextInTheWindowsExistsInTheItalianFile()
    {
        var italian = Italian();
        var keys = Keys().Distinct().ToArray();
        Assert.True(keys.Length > 1500, $"only {keys.Length} texts found");
        Assert.All(keys, key => Assert.True(italian.ContainsKey(key), key));
        Assert.DoesNotContain(italian.Values, string.IsNullOrWhiteSpace);
    }

    [Fact]
    public void SearchTermsShownInTheTextsAreTheSameInBothLanguages()
    {
        // uds:neg, did:f405, id:7E0 … are typed by the user: translating one would teach a filter that does not exist.
        var term = new Regex(@"(?<![\w:])(?:uds|did|id|sa|pgn|bus|has|payload|logger):[\w*]+");
        foreach (var (english, text) in Italian())
            Assert.Equal(term.Matches(english).Select(m => m.Value).Order(), term.Matches(text).Select(m => m.Value).Order());
    }

    [Fact]
    public void EverySentenceKeepsItsPartsInItalian()
    {
        static string Parts(string text) => string.Join(",",
            Regex.Matches(text, @"\{\d\}").Select(m => m.Value).Distinct().Order());
        var wrong = Italian().Where(pair => pair.Key.StartsWith("msg:", StringComparison.Ordinal) && Parts(pair.Key) != Parts(pair.Value))
            .Select(pair => pair.Key).ToArray();
        Assert.True(wrong.Length == 0, string.Join(Environment.NewLine, wrong));
    }

    [Fact]
    public void TheItalianGuideHasEveryChapterAndEveryText()
    {
        var guide = JsonSerializer.Deserialize<List<Dictionary<string, string>>>(
            File.ReadAllText(Path.Combine(AppDirectory(), "Localization", "guide.it.json")))!;
        var chapters = Regex.Count(
            File.ReadAllText(Path.Combine(AppDirectory(), "OnboardingWindow.xaml.cs")), @"ShortTitle = """);
        Assert.Equal(chapters, guide.Count);
        string[] texts = ["Section", "ShortTitle", "Title", "Body", "ExampleTitle", "ExampleBody", "ActionLabel", "ActionHint", "Tip"];
        Assert.All(guide, chapter => Assert.All(texts, text => Assert.False(string.IsNullOrWhiteSpace(chapter[text]))));
    }
}

/// <summary>The English text inside <c>{l:T '…'}</c>, or the value itself when it is a plain text.</summary>
internal static class UiTextKey
{
    public static string? Of(string? value) =>
        value is not null && value.StartsWith("{l:T '", StringComparison.Ordinal) && value.EndsWith("'}", StringComparison.Ordinal)
            ? value[6..^2].Replace("\\'", "'").Replace("\\\\", "\\")
            : value;
}
