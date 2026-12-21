using RbgCanInsight.Analysis;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class StatusFormatTests
{
    [Theory]
    [InlineData(0, "0 signals")]
    [InlineData(1, "1 signal")]
    [InlineData(1234, "1,234 signals")]
    public void CountPicksSingularOrPlural(long n, string expected) => Assert.Equal(expected, StatusFormat.Count(n, "signal"));

    [Fact]
    public void CountUsesExplicitPlural() => Assert.Equal("2 entries", StatusFormat.Count(2, "entry", "entries"));

    [Fact]
    public void FailureReadsActionFailedReason()
    {
        Assert.Equal("Session save failed: disk full", StatusFormat.Failure("Session save", new IOException("disk full")));
        Assert.Equal("Compare failed: x", StatusFormat.Failure("Compare.", "x"));
    }
}
