using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using Xunit;

namespace RbgCanInsight.Tests;

public class KwpDtcHistoryTests
{
    private static readonly DidCatalog Kwp = new("K", "ECU", "k.cdd", [],
        Services: [new DiagnosticServiceDefinition(0x21, null, null, "Read", "Read", "", "ECU", "k.cdd")]);

    private static DtcStoryReport Run(params (byte[] Request, byte[] Response)[] exchanges)
    {
        var frames = new List<CanFrame>();
        long at = 0;
        foreach (var (request, response) in exchanges)
        {
            at += 100_000_000;
            frames.Add(new(0, 0x7E0, [(byte)request.Length, .. request, .. new byte[7 - request.Length]], at));
            frames.Add(new(0, 0x7E8, [(byte)response.Length, .. response, .. new byte[7 - response.Length]], at + 5_000_000));
        }
        return DtcLifecycleBuilder.Build(DtcObservationSources.FromUds(UdsTransactionAnalyzer.Analyze(frames, [Kwp])));
    }

    [Fact]
    public void ReadByStatusClearAndReadAgainMakeAStory()
    {
        byte[] read = [0x18, 0x00, 0xFF, 0x00], listed = [0x58, 1, 0x01, 0x23, 0x60];
        var story = Assert.Single(Run((read, listed), ([0x14, 0xFF, 0x00], [0x54, 0xFF, 0x00]), (read, listed)).Stories);
        Assert.Equal((DtcProtocol.Kwp, "0x0123", 1, 1), (story.Protocol, story.CodeText, story.ClearCount, story.ReappearCount));
        Assert.Equal((byte)0x60, story.LastStatus);
        Assert.StartsWith("KWP2000 0x0123 on", story.Summary);
        Assert.Contains("status 0x60 (not interpreted)", story.Steps[0].Text);
    }

    [Fact]
    public void StatusChangeKeepsTheBytesAndNamesNoUdsBit()
    {
        var story = Assert.Single(Run(([0x18, 0x00, 0xFF, 0x00], [0x58, 1, 0x01, 0x23, 0x60]),
            ([0x17, 0x01, 0x23], [0x57, 1, 0x01, 0x23, 0x20])).Stories);
        Assert.Equal("Status 0x60 -> 0x20 (KWP2000, not interpreted)", story.Steps[^1].Text);
    }

    [Fact]
    public void Service13ListsCodesOnlyAndOddLengthsAreNotRead()
    {
        var stories = Run(([0x13, 0xFF, 0x00], [0x53, 2, 0x01, 0x23, 0x42, 0x10])).Stories;
        Assert.Equal(["0x0123", "0x4210"], stories.Select(s => s.CodeText).Order().ToArray());
        Assert.All(stories, s => Assert.Null(s.LastStatus));
        Assert.Empty(Run(([0x18, 0x00, 0xFF, 0x00], [0x58, 2, 0x01, 0x23, 0x60])).Stories);
    }

    [Fact]
    public void ClearOfOneGroupNeverConfirmsAndSparesOtherSystems()
    {
        byte[] read = [0x13, 0xFF, 0x00], listed = [0x53, 2, 0x01, 0x23, 0x42, 0x10];
        var stories = Run((read, listed), ([0x14, 0x40, 0x00], [0x54, 0x40, 0x00])).Stories;
        var chassis = stories.Single(s => s.CodeText == "0x4210");
        Assert.Equal((0, true), (chassis.ClearCount, chassis.ClearResultUnknown));
        Assert.Single(stories.Single(s => s.CodeText == "0x0123").Steps);
    }
}
