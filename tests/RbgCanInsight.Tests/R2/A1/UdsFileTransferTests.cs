using System.Text;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Events.B3;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B3.B3TestSupport;

namespace RbgCanInsight.Tests.R2.A1;

public sealed class UdsFileTransferTests
{
    private static byte[] H(string hex) => UdsServiceParametersTests.H(hex);

    private static byte[] Req(byte mode, string path, byte? dfi = null, byte sizeLen = 0, ulong size = 0, ulong compressed = 0,
        ushort? declaredLength = null)
    {
        var p = Encoding.UTF8.GetBytes(path);
        var list = new List<byte> { 0x38, mode, (byte)((declaredLength ?? p.Length) >> 8), (byte)(declaredLength ?? p.Length) };
        list.AddRange(p);
        if (dfi is { } d) list.Add(d);
        if (sizeLen > 0)
        {
            list.Add(sizeLen);
            for (var i = sizeLen - 1; i >= 0; i--) list.Add((byte)(size >> (8 * i)));
            for (var i = sizeLen - 1; i >= 0; i--) list.Add((byte)(compressed >> (8 * i)));
        }
        return list.ToArray();
    }

    private static UdsTransferReport Analyze(TraceBuilder t) => UdsTransferAnalyzer.Analyze(Transactions(t));

    private static TraceBuilder Start() => FlashScenario.Prologue(new TraceBuilder().At(0));

    private static TraceBuilder AddFile(TraceBuilder t, string path, ulong size, int maxBlock = 64, byte dfi = 0)
    {
        t.UdsExchange(Req0, Resp0, Req(1, path, dfi, 2, size, size), [0x78, 0x01, 0x20, (byte)(maxBlock >> 8), (byte)maxBlock, dfi]);
        return t.Advance(10);
    }

    private const uint Req0 = B3TestSupport.Req, Resp0 = B3TestSupport.Resp;

    [Fact]
    public void RequestParsesAddFileFields()
    {
        var r = UdsFileTransfer.ParseRequest(Req(1, "/data/log.bin", 0x00, 2, 1234, 1234));
        Assert.Equal(UdsFileMode.AddFile, r.Mode);
        Assert.Equal("/data/log.bin", r.Path);
        Assert.Equal((byte)0, r.DataFormatIdentifier);
        Assert.Equal(1234UL, r.FileSizeUncompressed);
        Assert.Equal(1234UL, r.FileSizeCompressed);
        Assert.Equal(string.Empty, r.Problem);
    }

    [Fact]
    public void DeleteAndReadDirHaveNoDataFormatOrSize()
    {
        var del = UdsFileTransfer.ParseRequest(Req(2, "a.txt"));
        Assert.Equal(UdsFileMode.DeleteFile, del.Mode);
        Assert.Null(del.DataFormatIdentifier);
        Assert.Equal(string.Empty, del.Problem);
        Assert.Equal(UdsFileMode.ReadDir, UdsFileTransfer.ParseRequest(Req(5, "/")).Mode);
        var read = UdsFileTransfer.ParseRequest(Req(4, "a.txt", 0x00));
        Assert.Equal((byte)0, read.DataFormatIdentifier);
        Assert.Null(read.FileSizeUncompressed);
    }

    [Fact]
    public void TruncatedPathIsFlaggedNotThrown()
    {
        var r = UdsFileTransfer.ParseRequest(Req(1, "abc", declaredLength: 10));
        Assert.True(r.PathTruncated);
        Assert.Equal("abc", r.Path);
        Assert.Contains("truncated", r.Problem);
        Assert.Contains("truncated", UdsFileTransfer.DescribeRequest(Req(1, "abc", declaredLength: 10), out _));
    }

    [Fact]
    public void NoPayloadEverThrows()
    {
        for (byte mode = 0; mode < 9; mode++)
            for (var len = 0; len <= 14; len++)
                foreach (var fill in new byte[] { 0, 1, 0x41, 0xFF })
                {
                    var req = new byte[len + 1];
                    req[0] = 0x38;
                    Array.Fill(req, fill, 1, len);
                    if (len > 0) req[1] = mode;
                    var resp = (byte[])req.Clone();
                    resp[0] = 0x78;
                    Assert.Null(Record.Exception(() =>
                    {
                        UdsFileTransfer.ParseRequest(req);
                        UdsFileTransfer.ParseResponse(resp);
                        UdsFileTransfer.DescribeRequest(req, out _);
                        UdsFileTransfer.DescribeResponse(resp);
                        UdsServiceDecoder.Decode(
                            new IsoTpMessage(0, 0x7E0, false, 0, 0, [0], req, true, ""),
                            [new IsoTpMessage(0, 0x7E8, false, 1, 1, [1], resp, true, "")], []);
                    }));
                }
    }

    [Fact]
    public void ControlCharactersInPathAreNeutralised()
    {
        var r = UdsFileTransfer.ParseRequest(Req(2, "a\u0001b\nc"));
        Assert.Equal("a?b?c", r.Path);
    }

    [Fact]
    public void ResponseParsesBlockLengthAndReadSizes()
    {
        var add = UdsFileTransfer.ParseResponse(H("78 01 20 04 00 00"));
        Assert.Equal(1024UL, add.MaxNumberOfBlockLength);
        Assert.Equal(string.Empty, add.Problem);
        var read = UdsFileTransfer.ParseResponse(H("78 04 20 00 40 00 00 02 01 00 01 00"));
        Assert.Equal(64UL, read.MaxNumberOfBlockLength);
        Assert.Equal(256UL, read.FileSizeOrDirInfoUncompressed);
        Assert.Equal(256UL, read.FileSizeCompressed);
        var dir = UdsFileTransfer.ParseResponse(H("78 05 20 00 40 00 00 01 20"));
        Assert.Equal(32UL, dir.FileSizeOrDirInfoUncompressed);
        Assert.Contains("dirInfoLength 32", UdsFileTransfer.DescribeResponse(H("78 05 20 00 40 00 00 01 20")));
        var resume = UdsFileTransfer.ParseResponse(H("78 06 20 00 40 00 00 00 00 00 00 00 00 80"));
        Assert.Equal(128UL, resume.FilePosition);
        Assert.Equal(UdsFileMode.DeleteFile, UdsFileTransfer.ParseResponse(H("78 02")).Mode);
        Assert.NotEqual(string.Empty, UdsFileTransfer.ParseResponse(H("78 01")).Problem);
    }

    [Fact]
    public void RedactPathKeepsOnlyTheLastComponent()
    {
        Assert.Equal("[path]/log.bin", UdsFileTransfer.RedactPath("/data/sub/log.bin"));
        Assert.Equal("[path]/x.bin", UdsFileTransfer.RedactPath("C:\\a\\x.bin"));
        Assert.Equal("[path]", UdsFileTransfer.RedactPath("noseparator"));
        Assert.Equal(string.Empty, UdsFileTransfer.RedactPath(null));
    }

    [Fact]
    public void ConversationTextShowsPathAndBlockLength()
    {
        var op = UdsServiceDecoder.Decode(
            new IsoTpMessage(0, 0x7E0, false, 0, 0, [0], Req(1, "/data/log.bin", 0, 2, 30, 30), true, ""),
            [new IsoTpMessage(0, 0x7E8, false, 1, 1, [1], H("78 01 20 00 40 00"), true, "")], []);
        Assert.Contains("AddFile", op.RequestSummary);
        Assert.Contains("/data/log.bin", op.RequestSummary);
        Assert.Contains("maxNumberOfBlockLength 64", op.ResponseSummary);
    }

    [Fact]
    public void AddFileWithThreeBlocksAndExitIsACompletedFileSession()
    {
        var t = Start();
        AddFile(t, "/data/new.bin", 30);
        FlashScenario.Block(t, 1); FlashScenario.Block(t, 2); FlashScenario.Block(t, 3);
        FlashScenario.Exit(t);
        var report = Analyze(t);
        var s = Assert.Single(report.Sessions);
        Assert.Equal(UdsTransferOutcome.Completed, s.Outcome);
        Assert.Equal(UdsTransferDirection.Download, s.Direction);
        Assert.Equal(3, s.AcceptedBlocks);
        Assert.Equal(30, s.BytesTransferred);
        Assert.Equal(64, s.MaxNumberOfBlockLength);
        Assert.Equal(UdsFileMode.AddFile, s.File!.Mode);
        Assert.Equal("/data/new.bin", s.File.Path);
        Assert.Empty(report.Findings);
        Assert.Contains(s.Steps, x => x.Description.Contains("/data/new.bin"));
    }

    [Fact]
    public void OversizeBlockAndSizeMismatchAreReported()
    {
        var t = Start();
        AddFile(t, "f.bin", 100, maxBlock: 8);
        FlashScenario.Block(t, 1, dataBytes: 10);
        FlashScenario.Exit(t);
        var report = Analyze(t);
        Assert.Contains(report.Findings, f => f.RuleId == "TRF-003");
        Assert.Contains(report.Findings, f => f.RuleId == "TRF-007");
    }

    [Fact]
    public void CounterGapAndWrapWorkInFileMode()
    {
        var t = Start();
        AddFile(t, "f.bin", 260 * 2, maxBlock: 64);
        for (var i = 1; i <= 260; i++) FlashScenario.Block(t, (byte)(i & 0xFF), 2);
        FlashScenario.Exit(t);
        var report = Analyze(t);
        Assert.Equal(1, Assert.Single(report.Sessions).CounterWraps);
        Assert.Empty(report.Findings);

        var gap = Start();
        AddFile(gap, "f.bin", 6);
        FlashScenario.Block(gap, 1, 2); FlashScenario.Block(gap, 3, 2); FlashScenario.Block(gap, 4, 2);
        FlashScenario.Exit(gap);
        Assert.Contains(Analyze(gap).Findings, f => f.RuleId == "TRF-001");
    }

    [Fact]
    public void ReadDirResponseGivesAnUploadSessionWithDirInfoLength()
    {
        var t = Start();
        t.UdsExchange(Req0, Resp0, Req(5, "/"), H("78 05 20 00 40 00 00 01 06")).Advance(10);
        t.UdsExchange(Req0, Resp0, H("36 01"), H("76 01 41 42 43 44 45 46")).Advance(5);
        FlashScenario.Exit(t);
        var report = Analyze(t);
        var s = Assert.Single(report.Sessions);
        Assert.Equal(UdsTransferDirection.Upload, s.Direction);
        Assert.True(s.File!.IsDirectoryListing);
        Assert.Equal(6UL, s.MemorySize);
        Assert.Equal(UdsTransferOutcome.Completed, s.Outcome);
        Assert.DoesNotContain(report.Findings, f => f.RuleId == "TRF-007");
    }

    [Fact]
    public void ReadFileUsesTheSizeFromTheResponse()
    {
        var t = Start();
        t.UdsExchange(Req0, Resp0, Req(4, "log.bin", 0), H("78 04 20 00 40 00 00 01 06 06")).Advance(10);
        t.UdsExchange(Req0, Resp0, H("36 01"), H("76 01 01 02 03 04 05 06")).Advance(5);
        FlashScenario.Exit(t);
        var s = Assert.Single(Analyze(t).Sessions);
        Assert.Equal(6UL, s.File!.DeclaredSize);
        Assert.Equal(6, s.BytesTransferred);
    }

    [Fact]
    public void ResumeUsesTheReportedPositionToExpectTheRemainingBytes()
    {
        var t = Start();
        t.UdsExchange(Req0, Resp0, Req(6, "f.bin", 0, 2, 30, 30),
            H("78 06 20 00 40 00 00 00 00 00 00 00 00 14")).Advance(10);
        FlashScenario.Block(t, 1, 10);
        FlashScenario.Exit(t);
        var report = Analyze(t);
        var s = Assert.Single(report.Sessions);
        Assert.Equal(20UL, s.File!.ResumePosition);
        Assert.Equal(UdsFileMode.ResumeFile, s.File.Mode);
        Assert.DoesNotContain(report.Findings, f => f.RuleId == "TRF-007");
    }

    [Theory]
    [InlineData(0x70)]
    [InlineData(0x71)]
    [InlineData(0x72)]
    public void NegativeResponseToTheRequestAbortsTheSession(int nrc)
    {
        var t = Start();
        t.UdsNegative(Req0, Resp0, Req(1, "f.bin", 0, 2, 30, 30), (byte)nrc).Advance(10);
        var report = Analyze(t);
        var s = Assert.Single(report.Sessions);
        Assert.Equal(UdsTransferOutcome.Aborted, s.Outcome);
        Assert.Contains($"0x{nrc:X2}", s.OutcomeReason);
    }

    [Fact]
    public void NegativeBlockResponseAbortsAnActiveFileTransfer()
    {
        var t = Start();
        AddFile(t, "f.bin", 30);
        FlashScenario.Block(t, 1);
        FlashScenario.BlockRefused(t, 2, 0x72);
        var s = Assert.Single(Analyze(t).Sessions);
        Assert.Equal(UdsTransferOutcome.Aborted, s.Outcome);
        Assert.Contains("0x72", s.OutcomeReason);
    }

    [Fact]
    public void DeleteFileIsAFileOperationNotATransfer()
    {
        var t = Start();
        t.UdsExchange(Req0, Resp0, Req(2, "old.bin"), H("78 02")).Advance(10);
        t.UdsNegative(Req0, Resp0, Req(2, "gone.bin"), 0x31).Advance(10);
        var report = Analyze(t);
        Assert.Empty(report.Sessions);
        Assert.Equal(2, report.FileOperations.Count);
        Assert.True(report.FileOperations[0].Positive);
        Assert.Equal("old.bin", report.FileOperations[0].Path);
        Assert.False(report.FileOperations[1].Positive);
        Assert.Equal((byte)0x31, report.FileOperations[1].Nrc);
    }

    [Fact]
    public void TruncatedRequestDoesNotOpenASession()
    {
        var t = Start();
        t.UdsExchange(Req0, Resp0, H("38 07 00"), null).Advance(10);
        t.UdsExchange(Req0, Resp0, H("38 01 00"), H("78 01 20 00 40 00")).Advance(10);
        Assert.DoesNotContain(Analyze(t).Sessions, s => s.Outcome == UdsTransferOutcome.Completed);
    }

    [Fact]
    public void DetectorEmitsTransferEventsForFileSessions()
    {
        var t = Start();
        AddFile(t, "/data/new.bin", 30);
        FlashScenario.Block(t, 1); FlashScenario.Block(t, 2); FlashScenario.Block(t, 3);
        FlashScenario.Exit(t);
        t.UdsExchange(Req0, Resp0, Req(2, "old.bin"), H("78 02"));
        var events = Run(new UdsTransferDetector(), t);
        Assert.Contains(events, e => e.KindId == UdsTransferDetector.StartKind && e.Description.Contains("File add") && e.Description.Contains("/data/new.bin"));
        Assert.Contains(events, e => e.KindId == UdsTransferDetector.CompletedKind && e.Description.Contains("file transfer"));
        Assert.Contains(events, e => e.KindId == UdsTransferDetector.FileDeleteKind && e.Description.Contains("old.bin"));
    }
}
