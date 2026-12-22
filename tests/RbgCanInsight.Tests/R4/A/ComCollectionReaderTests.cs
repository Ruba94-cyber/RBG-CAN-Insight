using RbgCanInsight.Analysis.Projects;
using Xunit;

namespace RbgCanInsight.Tests.R4.A;

public sealed class ComCollectionReaderTests
{
    [Fact]
    public void UnreadableItemsAreCountedAndReported()
    {
        var reader = new ComCollectionReader();
        var items = reader.Items(4, i => i switch { 2 => throw new InvalidOperationException(), 3 => null, _ => "item" + i }).ToArray();
        Assert.Equal(["item1", "item4"], items.Cast<string>());
        reader.Skip();
        Assert.Equal(3, reader.Skipped);
        Assert.Contains("3 item(s) could not be read and were skipped.", reader.Describe(1, 0, 0));
    }

    [Fact]
    public void NothingSkippedAddsNothingToTheMessage()
    {
        var reader = new ComCollectionReader();
        Assert.Single(reader.Items(1, _ => "a"));
        Assert.DoesNotContain("skipped", reader.Describe(1, 0, 0));
    }
}
