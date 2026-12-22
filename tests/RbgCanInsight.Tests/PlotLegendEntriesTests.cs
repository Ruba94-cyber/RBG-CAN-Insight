using RbgCanInsight.Correlation;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class PlotLegendEntriesTests
{
    [Fact]
    public void All_IsNotEmpty() => Assert.NotEmpty(PlotLegendEntries.All);

    [Fact]
    public void Titles_AreUnique() =>
        Assert.Equal(PlotLegendEntries.All.Count, PlotLegendEntries.All.Select(e => e.Title).Distinct().Count());

    [Fact]
    public void Symbols_AreUnique() =>
        Assert.Equal(PlotLegendEntries.All.Count, PlotLegendEntries.All.Select(e => e.Symbol).Distinct().Count());

    [Fact]
    public void Descriptions_AreShortAndNonEmpty()
    {
        foreach (var entry in PlotLegendEntries.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Description), entry.Title);
            Assert.True(entry.Description.Length <= PlotLegendEntries.MaxDescriptionLength,
                $"{entry.Title}: {entry.Description.Length} chars");
        }
    }

    [Fact]
    public void EveryEntry_HasSymbolAndTitle()
    {
        foreach (var entry in PlotLegendEntries.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Symbol));
            Assert.False(string.IsNullOrWhiteSpace(entry.Title));
        }
    }

    [Fact]
    public void ContainsFullScaleRawValue() =>
        Assert.Contains(PlotLegendEntries.All, e => e.Title == "Full-scale raw value");

    [Theory]
    [InlineData("Sample point")]
    [InlineData("Recorded change dot")]
    [InlineData("Bookmark")]
    [InlineData("UDS request")]
    [InlineData("UDS response")]
    [InlineData("Negative response (NRC)")]
    [InlineData("DTC")]
    [InlineData("Bus error frame")]
    public void ContainsRequiredSymbol(string title) =>
        Assert.Contains(PlotLegendEntries.All, e => e.Title == title);

    [Fact]
    public void Text_IsEnglishAscii_ExceptGlyphs()
    {
        foreach (var entry in PlotLegendEntries.All)
        {
            Assert.All(entry.Title, c => Assert.True(c < 128, entry.Title));
            Assert.All(entry.Description, c => Assert.True(c < 128, entry.Description));
        }
    }
}
