using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>Rules of the secondary windows that can be read in their sources, without opening them.</summary>
public sealed class SecondaryWindowRulesTests
{
    private static string Source(string relative)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "RbgCanInsight.sln"))) folder = folder.Parent;
        return File.ReadAllText(Path.Combine(folder!.FullName, "src", "RbgCanInsight.App", relative));
    }

    [Fact]
    public void EnterNeverAddsASecondCopyOfANote() =>
        Assert.DoesNotContain("IsDefault", Source("AnnotationsWindow.xaml"));

    [Fact]
    public void TheQuestionBeforeLosingInputIsTranslated()
    {
        var question = Regex.Match(Source("Common/EscapeClosesWindows.cs"), "\"(Close this window[^\"]*)\"").Groups[1].Value;
        var italian = JsonSerializer.Deserialize<Dictionary<string, string>>(Source("Localization/it.json"))!;
        Assert.True(italian.ContainsKey("msg:" + question), question);
    }

    [Theory]
    [InlineData("AnnotationsWindow.xaml.cs", 3)]
    [InlineData("TraceToolsWindow.xaml.cs", 1)]
    [InlineData("ViewModels/DiagnosticEditViewModel.cs", 1)]
    [InlineData("ViewModels/DbcSignalEditorViewModel.cs", 1)]
    [InlineData("ViewModels/DbcMergeViewModel.cs", 1)]
    [InlineData("ViewModels/QueryBuilderViewModel.cs", 2)]
    public void SavingClearsTheChangedMark(string file, int places) =>
        Assert.Equal(places, Regex.Matches(Source(file), @"EscapeClosesWindows\.Saved\(").Count);
}
