using RbgCanInsight.Correlation;
using RbgCanInsight.Diagnostics;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class TraceRecognitionCellTests
{
    private static readonly byte[] ReadVin = [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0];

    private static DiagnosticRecognition Rec(RecognitionConfidence c, string reason = "Because") =>
        new(c, RecognitionProtocol.Uds, RecognitionAddressing.Normal, reason);

    [Fact]
    public void StandardIdFrameIsConfirmedWithReason()
    {
        var rec = UdsFrameInterpreter.Recognize(ReadVin, 0x7E0, false, false);
        var text = UdsFrameInterpreter.Describe(ReadVin, 0x7E0, false);
        var cell = TraceRecognitionCell.Build(text, rec, false);
        Assert.Equal("\u2713 Confirmed", cell.Badge);
        Assert.False(string.IsNullOrWhiteSpace(cell.Reason));
        Assert.StartsWith("\u2713 ", cell.CellText);
        Assert.Contains(cell.Reason, cell.Tooltip);
    }

    [Fact]
    public void LearnedIdFrameIsProbable()
    {
        var rec = UdsFrameInterpreter.Recognize(ReadVin, 0x123, false, true);
        var text = UdsFrameInterpreter.Describe(ReadVin, 0x123, false, assumeDiagnostic: true);
        Assert.Equal("\u25D0 Probable", TraceRecognitionCell.Build(text, rec, false).Badge);
    }

    [Fact]
    public void PayloadShapeOnlyIsHypothetical()
    {
        var rec = UdsFrameInterpreter.Recognize(ReadVin, 0x123, false, false);
        var text = UdsFrameInterpreter.Describe(ReadVin, 0x123, false);
        Assert.Equal("? Hypothetical", TraceRecognitionCell.Build(text, rec, false).Badge);
    }

    [Fact]
    public void NonDiagnosticFrameHasNoBadge()
    {
        byte[] plain = [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];
        var rec = UdsFrameInterpreter.Recognize(plain, 0x0CF00400, true, false);
        var cell = TraceRecognitionCell.Build(null, rec, false);
        Assert.Equal(string.Empty, cell.Badge);
        Assert.Equal(string.Empty, cell.Reason);
        Assert.Equal(string.Empty, cell.CellText);
        Assert.Equal(string.Empty, cell.Tooltip);
    }

    [Theory]
    [InlineData(RecognitionConfidence.Confirmed)]
    [InlineData(RecognitionConfidence.Probable)]
    [InlineData(RecognitionConfidence.Hypothetical)]
    public void GhostRowNeverShowsBadge(RecognitionConfidence confidence)
    {
        var cell = TraceRecognitionCell.Build("UDS Req X", Rec(confidence), true);
        Assert.Equal(string.Empty, cell.Badge);
        Assert.Equal(string.Empty, cell.Reason);
        Assert.Equal(string.Empty, cell.CellText);
        Assert.Equal(string.Empty, cell.Tooltip);
    }

    [Fact]
    public void RecognitionWithoutDescriptionShowsNothing()
    {
        var cell = TraceRecognitionCell.Build(null, Rec(RecognitionConfidence.Confirmed), false);
        Assert.Equal(string.Empty, cell.Badge);
    }

    [Fact]
    public void DescriptionWithoutRecognitionKeepsPlainText()
    {
        var cell = TraceRecognitionCell.Build("UDS Req X", null, false);
        Assert.Equal("UDS Req X", cell.CellText);
        Assert.Equal(string.Empty, cell.Badge);
    }

    [Theory]
    [InlineData(RecognitionConfidence.Confirmed, "\u2713")]
    [InlineData(RecognitionConfidence.Probable, "\u25D0")]
    [InlineData(RecognitionConfidence.Hypothetical, "?")]
    public void GlyphMatchesConfidence(RecognitionConfidence c, string glyph) =>
        Assert.Equal(glyph, TraceRecognitionCell.Glyph(c));

    [Fact]
    public void BadgeTextIsEnglishAscii_ExceptGlyph()
    {
        foreach (var c in Enum.GetValues<RecognitionConfidence>())
            Assert.Contains(c.ToString(), TraceRecognitionCell.BadgeText(c));
    }
}
