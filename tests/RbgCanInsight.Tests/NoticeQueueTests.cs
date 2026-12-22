using RbgCanInsight.Analysis;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class NoticeQueueTests
{
    [Fact]
    public void FirstNoticeBecomesCurrent()
    {
        var q = new NoticeQueue<string>();
        Assert.True(q.Offer("a", false, out var replaced));
        Assert.Null(replaced);
        Assert.Equal("a", q.Current);
    }

    [Fact]
    public void InformationalNoticeReplacesInformationalNotice()
    {
        var q = new NoticeQueue<string>();
        q.Offer("a", false, out _);
        Assert.True(q.Offer("b", false, out var replaced));
        Assert.Equal("a", replaced);
        Assert.Equal("b", q.Current);
        Assert.Equal(0, q.PendingCount);
    }

    [Fact]
    public void ImportantNoticeReplacesInformationalNotice()
    {
        var q = new NoticeQueue<string>();
        q.Offer("info", false, out _);
        Assert.True(q.Offer("warn", true, out var replaced));
        Assert.Equal("info", replaced);
        Assert.True(q.CurrentIsImportant);
    }

    [Fact]
    public void ImportantNoticeIsNotReplacedAndTheNewcomerWaits()
    {
        var q = new NoticeQueue<string>();
        q.Offer("warn", true, out _);
        Assert.False(q.Offer("dbc applied", false, out var replaced));
        Assert.Null(replaced);
        Assert.Equal("warn", q.Current);
        Assert.Equal(1, q.PendingCount);
        Assert.Equal("dbc applied", q.CloseCurrent());
        Assert.False(q.CurrentIsImportant);
        Assert.Null(q.CloseCurrent());
        Assert.Null(q.Current);
    }

    [Fact]
    public void TwoImportantNoticesAreBothShownInOrder()
    {
        var q = new NoticeQueue<string>();
        q.Offer("w1", true, out _);
        q.Offer("w2", true, out _);
        Assert.Equal("w2", q.CloseCurrent());
        Assert.True(q.CurrentIsImportant);
        Assert.Null(q.CloseCurrent());
    }

    [Fact]
    public void WaitingNoticesKeepTheirOrder()
    {
        var q = new NoticeQueue<string>();
        q.Offer("warn", true, out _);
        q.Offer("i1", false, out _);
        q.Offer("i2", false, out _);
        Assert.Equal("i1", q.CloseCurrent());
        Assert.Equal("i2", q.CloseCurrent());
    }

    [Fact]
    public void WaitingListIsBoundedAndKeepsImportantNoticesFirst()
    {
        var q = new NoticeQueue<string>();
        q.Offer("warn", true, out _);
        q.Offer("keep", true, out _);
        for (var i = 0; i < 20; i++) q.Offer("info" + i, false, out _);
        Assert.Equal(NoticeQueue<string>.MaxPending, q.PendingCount);
        Assert.Equal("keep", q.CloseCurrent());
    }

    [Fact]
    public void ClosingWithNothingWaitingClearsTheBanner()
    {
        var q = new NoticeQueue<string>();
        q.Offer("a", true, out _);
        Assert.Null(q.CloseCurrent());
        Assert.False(q.CurrentIsImportant);
        Assert.True(q.Offer("b", false, out var replaced));
        Assert.Null(replaced);
    }
}
