using RbgCanInsight.Domain;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class DialogAnswerTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("CANCEL")]
    [InlineData(" cancel \n")]
    public void EmptyOrCancelAnswersCancel(string? raw) => Assert.Null(DialogAnswer.Parse(raw));

    [Fact]
    public void SinglePathKeepsSpacesAndIsTrimmed()
    {
        var result = DialogAnswer.Parse("  C:\\a b\\file one.asc \r\n");
        Assert.Equal(["C:\\a b\\file one.asc"], result);
    }

    [Fact]
    public void QuotedListGivesSeveralPaths()
    {
        var result = DialogAnswer.Parse("\"C:\\x y\\a.asc\" \"C:\\x y\\b.asc\"");
        Assert.Equal(["C:\\x y\\a.asc", "C:\\x y\\b.asc"], result);
    }

    [Fact]
    public void UnterminatedQuoteGivesNothing() => Assert.Null(DialogAnswer.Parse("\"C:\\a.asc"));

    [Theory]
    [InlineData("/tmp/out", "csv", "/tmp/out.csv")]
    [InlineData("/tmp/out", ".csv", "/tmp/out.csv")]
    [InlineData("/tmp/out.trc", "csv", "/tmp/out.trc")]
    [InlineData("/tmp/out", "", "/tmp/out")]
    [InlineData("/tmp/out", null, "/tmp/out")]
    [InlineData("/tmp.d/out", "csv", "/tmp.d/out.csv")]
    public void DefaultExtensionIsAppliedOnlyWhenMissing(string path, string? ext, string expected) =>
        Assert.Equal(expected, DialogAnswer.WithDefaultExtension(path, ext));

    [Fact]
    public void ParseAppliesExtensionOnlyWhenAsked()
    {
        Assert.Equal(["a.json"], DialogAnswer.Parse("a", "json", applyExtension: true));
        Assert.Equal(["a"], DialogAnswer.Parse("a", "json", applyExtension: false));
    }
}
