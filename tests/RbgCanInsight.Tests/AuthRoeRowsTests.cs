using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Diagnostics;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class AuthRoeRowsTests
{
    [Fact]
    public void Lane_LabelsCoverEveryKind()
    {
        foreach (var kind in Enum.GetValues<EcuStateLaneKind>())
        {
            var row = new StateLaneRow(new EcuStateSegment("E", kind, "x", 0, 1, false, []), 1);
            Assert.NotEqual("", row.Lane);
            if (kind == EcuStateLaneKind.Authentication) Assert.Equal("Authentication", row.Lane);
            if (kind == EcuStateLaneKind.ResponseOnEvent) Assert.Equal("ResponseOnEvent", row.Lane);
            if (kind == EcuStateLaneKind.DtcSetting) Assert.Equal("DTC setting", row.Lane);
        }
    }

    [Fact]
    public void FileText_RedactsThePath()
    {
        var info = new UdsFileTransferInfo(UdsFileMode.ReadFile, "/home/someone/secret/log.bin", 1024, null, false);
        var text = TransferFileText.Describe(info);
        Assert.Contains("[path]/log.bin", text);
        Assert.DoesNotContain("someone", text);
        Assert.Contains("1,024", text);
        Assert.Equal("", TransferFileText.Describe((UdsFileTransferInfo?)null));
    }

    [Fact]
    public void FileOperation_LineIsRedactedAndShowsRefusal()
    {
        var op = new UdsFileOperation("E", 2_000_000_000, UdsFileMode.DeleteFile, "/a/b/c.txt", false, 0x31, [3]);
        var line = TransferFileText.Describe(op);
        Assert.Contains("[path]/c.txt", line);
        Assert.Contains("refused", line);
        Assert.Contains("0x31", line);
        Assert.DoesNotContain("/a/b", line);
    }

    [Fact]
    public void EmptyReports_GiveEmptyRowsAndHints()
    {
        Assert.Empty(AuthenticationRowView.Build(null));
        Assert.Empty(RoeSetupRow.Build(null));
        Assert.Contains("No Authentication", AuthenticationRowView.SummaryText(null));
        Assert.Contains("No ResponseOnEvent", RoeSetupRow.SummaryText(new RoeReport([], [])));
    }

    [Fact]
    public void EmptyTrace_BuilderDoesNotFail()
    {
        var report = DiagnosticInsightBuilder.Build([new RbgCanInsight.Domain.CanFrame(), new RbgCanInsight.Domain.CanFrame()], [], [], null);
        Assert.NotNull(report);
    }
}
