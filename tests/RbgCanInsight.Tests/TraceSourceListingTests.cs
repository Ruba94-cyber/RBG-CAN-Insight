using RbgCanInsight.Analysis;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class TraceSourceListingTests
{
    private static readonly string[] Two = ["/data/a.asc", "/data/b.asc"];

    [Fact]
    public void FormatShowsKnownValuesAndDashesForUnknownOnes()
    {
        var known = TraceSourceListing.Format("/data/a.asc", "a.asc", "ASC", 12345, 12.5, 2);
        Assert.Equal("12,345", known.Frames);
        Assert.Equal("12.500 s", known.Duration);
        Assert.Equal("2 channels", known.Channels);
        Assert.Equal("a.asc · ASC · 12,345 frames · 12.500 s · 2 channels", known.Description);

        var unknown = TraceSourceListing.Format("/data/a.asc", "a.asc", null, null, null, 1);
        Assert.Equal("—", unknown.Format);
        Assert.Equal("—", unknown.Frames);
        Assert.Equal("—", unknown.Duration);
        Assert.Equal("1 channel", unknown.Channels);
    }

    [Fact]
    public void ResolveSourceMatchesWorkspacePathsCaseInsensitively()
    {
        Assert.Equal("/data/b.asc", TraceSourceListing.ResolveSource(Two, "/DATA/B.asc"));
        Assert.Null(TraceSourceListing.ResolveSource(Two, "/data/other.asc"));
        Assert.Null(TraceSourceListing.ResolveSource(Two, null));
        Assert.Null(TraceSourceListing.ResolveSource([], "/data/a.asc"));
    }

    [Fact]
    public void SingleFileWorkspaceResolvesAnUnknownSourceToThatFile()
    {
        Assert.Equal("/data/a.asc", TraceSourceListing.ResolveSource(["/data/a.asc"], null));
    }

    [Fact]
    public void ShowOnlyNeedsSeveralFilesAndAKnownSource()
    {
        Assert.True(TraceSourceListing.CanShowOnly(Two, "/data/a.asc"));
        Assert.False(TraceSourceListing.CanShowOnly(["/data/a.asc"], "/data/a.asc"));
        Assert.False(TraceSourceListing.CanShowOnly(Two, null));
        Assert.True(TraceSourceListing.CanRemove(Two, "/data/a.asc"));
        Assert.False(TraceSourceListing.CanRemove(Two, "/data/x.asc"));
    }
}
