using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B3.B3TestSupport;

namespace RbgCanInsight.Tests.Events.B3;

public sealed class UdsTransferAnalyzerTests
{
    private static UdsTransferReport Analyze(TraceBuilder t) => UdsTransferAnalyzer.Analyze(Transactions(t));
    private static string[] Rules(UdsTransferReport r) => r.Findings.Select(f => f.RuleId).ToArray();

    [Fact]
    public void CleanDownloadIsCompletedWithoutFindings()
    {
        var report = Analyze(FlashScenario.Clean(3));
        var s = Assert.Single(report.Sessions);
        Assert.Equal(UdsTransferOutcome.Completed, s.Outcome);
        Assert.Equal(UdsTransferDirection.Download, s.Direction);
        Assert.Equal(3, s.AcceptedBlocks);
        Assert.Equal(30, s.BytesTransferred);
        Assert.Equal(0x00080000UL, s.MemoryAddress);
        Assert.Equal(30UL, s.MemorySize);
        Assert.Equal(64, s.MaxNumberOfBlockLength);
        Assert.Equal(0, s.Retries);
        Assert.Empty(report.Findings);
        Assert.True(s.ThroughputBytesPerSecond > 0);
        Assert.NotEmpty(s.FrameIndices);
    }

    [Fact]
    public void StepsCoverPreAndPostSequence()
    {
        var s = Assert.Single(Analyze(FlashScenario.Clean(2)).Sessions);
        var kinds = s.Steps.Select(x => x.Kind).ToList();
        Assert.Contains(UdsTransferStepKind.Session, kinds);
        Assert.Contains(UdsTransferStepKind.Security, kinds);
        Assert.Contains(UdsTransferStepKind.CommunicationControl, kinds);
        Assert.Contains(UdsTransferStepKind.DtcSetting, kinds);
        Assert.Contains(UdsTransferStepKind.EraseRoutine, kinds);
        Assert.Contains(UdsTransferStepKind.RequestDownload, kinds);
        Assert.Contains(UdsTransferStepKind.TransferData, kinds);
        Assert.Contains(UdsTransferStepKind.TransferExit, kinds);
        Assert.Contains(UdsTransferStepKind.CheckRoutine, kinds);
        Assert.Contains(UdsTransferStepKind.Reset, kinds);
        var order = kinds.IndexOf(UdsTransferStepKind.EraseRoutine) < kinds.IndexOf(UdsTransferStepKind.RequestDownload)
            && kinds.IndexOf(UdsTransferStepKind.RequestDownload) < kinds.IndexOf(UdsTransferStepKind.TransferExit)
            && kinds.IndexOf(UdsTransferStepKind.TransferExit) < kinds.IndexOf(UdsTransferStepKind.Reset);
        Assert.True(order);
    }

    [Fact]
    public void CounterWrapIsCountedAndNotAFinding()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        FlashScenario.RequestDownload(t, size: 260 * 4);
        for (var i = 1; i <= 260; i++)
            FlashScenario.Block(t, (byte)(i & 0xFF), 4);
        FlashScenario.Exit(t);
        var report = Analyze(t);
        var s = Assert.Single(report.Sessions);
        Assert.Equal(1, s.CounterWraps);
        Assert.Equal(260, s.AcceptedBlocks);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void CounterGapIsReported()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        FlashScenario.RequestDownload(t, size: 30);
        FlashScenario.Block(t, 1);
        FlashScenario.Block(t, 3);
        FlashScenario.Block(t, 4);
        FlashScenario.Exit(t);
        var report = Analyze(t);
        var f = Assert.Single(report.Findings, x => x.RuleId == "TRF-001");
        Assert.Contains("0x03", f.Message);
        Assert.Contains("0x02", f.Message);
    }

    [Fact]
    public void FirstBlockNotOneIsAGap()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        FlashScenario.RequestDownload(t, size: 10);
        FlashScenario.Block(t, 0);
        FlashScenario.Exit(t);
        Assert.Contains("TRF-001", Rules(Analyze(t)));
    }

    [Fact]
    public void DuplicateAcceptedBlockIsFlagged()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        FlashScenario.RequestDownload(t, size: 20);
        FlashScenario.Block(t, 1);
        FlashScenario.Block(t, 1);
        FlashScenario.Block(t, 2);
        FlashScenario.Exit(t);
        var report = Analyze(t);
        Assert.Contains("TRF-002", Rules(report));
        Assert.Equal(2, Assert.Single(report.Sessions).AcceptedBlocks);
    }

    [Fact]
    public void RetriedBlockAfterBusyNrcIsInformationAndSucceeds()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        FlashScenario.RequestDownload(t, size: 20);
        FlashScenario.Block(t, 1);
        FlashScenario.BlockRefused(t, 2, 0x21);
        FlashScenario.Block(t, 2);
        FlashScenario.Exit(t);
        var report = Analyze(t);
        var s = Assert.Single(report.Sessions);
        Assert.Equal(UdsTransferOutcome.Completed, s.Outcome);
        Assert.Equal(1, s.Retries);
        Assert.Equal(["TRF-010"], Rules(report));
    }

    [Fact]
    public void WrongBlockCounterNrcAbortsTheTransfer()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        FlashScenario.RequestDownload(t, size: 30);
        FlashScenario.Block(t, 1);
        FlashScenario.BlockRefused(t, 2, 0x73);
        var report = Analyze(t);
        var s = Assert.Single(report.Sessions);
        Assert.Equal(UdsTransferOutcome.Aborted, s.Outcome);
        Assert.Contains("0x73", s.OutcomeReason);
        Assert.Contains("TRF-005", Rules(report));
    }

    [Fact]
    public void RequestDownloadRefusedIsAbortedWithNoBlocks()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        t.UdsNegative(Req, Resp, [0x34, 0x00, 0x44, 0, 8, 0, 0, 0, 0, 0, 0x10], 0x70);
        var s = Assert.Single(Analyze(t).Sessions);
        Assert.Equal(UdsTransferOutcome.Aborted, s.Outcome);
        Assert.Equal(0, s.AcceptedBlocks);
        Assert.Contains("0x70", s.OutcomeReason);
    }

    [Fact]
    public void BlockLargerThanMaxNumberOfBlockLengthIsFlagged()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        FlashScenario.RequestDownload(t, size: 20, maxBlock: 8);
        FlashScenario.Block(t, 1, dataBytes: 10);
        FlashScenario.Exit(t);
        Assert.Contains("TRF-003", Rules(Analyze(t)));
    }

    [Fact]
    public void BlockEqualToMaxNumberOfBlockLengthIsAccepted()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        FlashScenario.RequestDownload(t, size: 10, maxBlock: 12);
        FlashScenario.Block(t, 1, dataBytes: 10);
        FlashScenario.Exit(t);
        Assert.DoesNotContain("TRF-003", Rules(Analyze(t)));
    }

    [Fact]
    public void TransferDataWithoutRequestIsFlagged()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Block(t, 1);
        var report = Analyze(t);
        Assert.Empty(report.Sessions);
        Assert.Equal(["TRF-004"], Rules(report));
    }

    [Fact]
    public void ExitWithoutRequestIsFlagged()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Exit(t);
        Assert.Equal(["TRF-004"], Rules(Analyze(t)));
    }

    [Fact]
    public void MissingExitAtEndOfTraceIsIncomplete()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        FlashScenario.RequestDownload(t, size: 20);
        FlashScenario.Block(t, 1);
        var report = Analyze(t);
        Assert.Equal(UdsTransferOutcome.Incomplete, Assert.Single(report.Sessions).Outcome);
        Assert.Contains("TRF-006", Rules(report));
    }

    [Fact]
    public void ResetDuringTransferAborts()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        FlashScenario.RequestDownload(t, size: 30);
        FlashScenario.Block(t, 1);
        t.UdsExchange(Req, Resp, [0x11, 0x01], [0x51, 0x01]);
        var s = Assert.Single(Analyze(t).Sessions);
        Assert.Equal(UdsTransferOutcome.Aborted, s.Outcome);
        Assert.Contains("reset", s.OutcomeReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SessionChangeDuringTransferAborts()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        FlashScenario.RequestDownload(t, size: 30);
        FlashScenario.Block(t, 1);
        t.UdsExchange(Req, Resp, [0x10, 0x01], [0x50, 0x01, 0x00, 0x32, 0x01, 0xF4]);
        Assert.Equal(UdsTransferOutcome.Aborted, Assert.Single(Analyze(t).Sessions).Outcome);
    }

    [Fact]
    public void NewRequestDownloadBeforeExitAbortsPreviousAndStartsNext()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        FlashScenario.RequestDownload(t, size: 20);
        FlashScenario.Block(t, 1);
        FlashScenario.RequestDownload(t, address: 0x90000, size: 10);
        FlashScenario.Block(t, 1);
        FlashScenario.Exit(t);
        var report = Analyze(t);
        Assert.Equal(2, report.Sessions.Count);
        Assert.Equal(UdsTransferOutcome.Aborted, report.Sessions[0].Outcome);
        Assert.Equal(UdsTransferOutcome.Completed, report.Sessions[1].Outcome);
        Assert.Equal(0x90000UL, report.Sessions[1].MemoryAddress);
    }

    [Fact]
    public void TwoSequentialDownloadsAreTwoSessions()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        for (var k = 0; k < 2; k++)
        {
            FlashScenario.RequestDownload(t, address: (uint)(0x10000 * (k + 1)), size: 20);
            FlashScenario.Block(t, 1);
            FlashScenario.Block(t, 2);
            FlashScenario.Exit(t);
        }
        var report = Analyze(t);
        Assert.Equal(2, report.Sessions.Count);
        Assert.All(report.Sessions, s => Assert.Equal(UdsTransferOutcome.Completed, s.Outcome));
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void SizeMismatchOnUncompressedTransferIsFlagged()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        FlashScenario.RequestDownload(t, size: 100);
        FlashScenario.Block(t, 1);
        FlashScenario.Exit(t);
        Assert.Contains("TRF-007", Rules(Analyze(t)));
    }

    [Fact]
    public void SizeMismatchIsIgnoredForCompressedTransfers()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        FlashScenario.RequestDownload(t, size: 100, dfi: 0x10);
        FlashScenario.Block(t, 1);
        FlashScenario.Exit(t);
        Assert.DoesNotContain("TRF-007", Rules(Analyze(t)));
    }

    [Fact]
    public void CounterEchoMismatchIsError()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        FlashScenario.RequestDownload(t, size: 10);
        FlashScenario.Block(t, 1, echo: 0x05);
        FlashScenario.Exit(t);
        var f = Assert.Single(Analyze(t).Findings, x => x.RuleId == "TRF-008");
        Assert.Equal(DiagnosticTimingSeverity.Error, f.Severity);
    }

    [Fact]
    public void MissingPreconditionsAreOnlyInformation()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.RequestDownload(t, size: 10);
        FlashScenario.Block(t, 1);
        FlashScenario.Exit(t);
        var f = Assert.Single(Analyze(t).Findings);
        Assert.Equal("TRF-009", f.RuleId);
        Assert.Equal(DiagnosticTimingSeverity.Information, f.Severity);
    }

    [Fact]
    public void PreconditionsPresentProducesNoTrf009() =>
        Assert.DoesNotContain("TRF-009", Rules(Analyze(FlashScenario.Clean())));

    [Fact]
    public void ThroughputMatchesBytesOverBlockSpan()
    {
        var s = Assert.Single(Analyze(FlashScenario.Clean(5)).Sessions);
        Assert.Equal(50, s.BytesTransferred);
        Assert.InRange(s.ThroughputBytesPerSecond!.Value, 100, 1_000_000);
    }

    [Fact]
    public void UploadCountsResponseDataBytes()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        t.UdsExchange(Req, Resp, [0x35, 0x00, 0x44, 0, 8, 0, 0, 0, 0, 0, 0x08], [0x75, 0x20, 0x00, 0x40]).Advance(5);
        t.UdsExchange(Req, Resp, [0x36, 0x01], [0x76, 0x01, 1, 2, 3, 4, 5, 6, 7, 8]).Advance(5);
        FlashScenario.Exit(t);
        var s = Assert.Single(Analyze(t).Sessions);
        Assert.Equal(UdsTransferDirection.Upload, s.Direction);
        Assert.Equal(8, s.BytesTransferred);
        Assert.Equal(UdsTransferOutcome.Completed, s.Outcome);
    }

    [Fact]
    public void MultiEcuInterleavedFlashesStayIsolated()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t, Req, Resp);
        FlashScenario.Prologue(t, Req2, Resp2);
        FlashScenario.RequestDownload(t, Req, Resp, size: 20);
        FlashScenario.RequestDownload(t, Req2, Resp2, size: 20);
        FlashScenario.Block(t, 1, 10, Req, Resp);
        FlashScenario.Block(t, 1, 10, Req2, Resp2);
        FlashScenario.Block(t, 2, 10, Req, Resp);
        FlashScenario.Block(t, 3, 10, Req2, Resp2);
        FlashScenario.Exit(t, Req, Resp);
        FlashScenario.Exit(t, Req2, Resp2);
        var report = Analyze(t);
        Assert.Equal(2, report.Sessions.Count);
        Assert.NotEqual(report.Sessions[0].Ecu, report.Sessions[1].Ecu);
        var gap = Assert.Single(report.Findings, x => x.RuleId == "TRF-001");
        Assert.Equal(report.Sessions.Single(s => s.AcceptedBlocks == 2 && s.Ecu == gap.Ecu).Ecu, gap.Ecu);
    }

    [Fact]
    public void TruncatedRequestDownloadDoesNotThrow()
    {
        var t = new TraceBuilder().At(0);
        t.UdsExchange(Req, Resp, [0x34, 0x00, 0x44, 0x00], [0x74, 0x20]).Advance(5);
        t.UdsExchange(Req, Resp, [0x36], [0x76]);
        var report = Analyze(t);
        Assert.NotNull(report);
        Assert.Equal(UdsTransferOutcome.Incomplete, report.Sessions.Single().Outcome);
    }

    [Fact]
    public void NoTransferTrafficYieldsEmptyReport()
    {
        var t = new TraceBuilder().At(0).UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41]);
        var report = Analyze(t);
        Assert.Empty(report.Sessions);
        Assert.Empty(report.Findings);
        Assert.Empty(UdsTransferAnalyzer.Analyze([]).Sessions);
    }

    [Fact]
    public void CancellationIsHonoured()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => UdsTransferAnalyzer.Analyze(Transactions(FlashScenario.Clean()), cts.Token));
    }

    // ------------------------------------------------------------------- detector
    [Fact]
    public void DetectorEmitsStartEraseCheckAndCompletion()
    {
        var events = Run(new UdsTransferDetector(), FlashScenario.Clean(3));
        var kinds = events.Select(e => e.KindId).ToList();
        Assert.Contains(UdsTransferDetector.StartKind, kinds);
        Assert.Contains(UdsTransferDetector.EraseKind, kinds);
        Assert.Contains(UdsTransferDetector.CheckKind, kinds);
        Assert.Contains(UdsTransferDetector.CompletedKind, kinds);
        Assert.All(events, e => Assert.Equal(VehicleEventCategory.Transfer, e.Category));
        Assert.Contains("KiB/s", events.Single(e => e.KindId == UdsTransferDetector.CompletedKind).Description);
    }

    [Fact]
    public void DetectorEmitsAbortAsError()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        FlashScenario.RequestDownload(t, size: 30);
        FlashScenario.Block(t, 1);
        FlashScenario.BlockRefused(t, 2, 0x73);
        var events = Run(new UdsTransferDetector(), t);
        var abort = Assert.Single(events, e => e.KindId == UdsTransferDetector.AbortedKind);
        Assert.Equal(VehicleEventSeverity.Error, abort.Severity);
        Assert.Single(events, e => e.KindId == UdsTransferDetector.StartKind);
    }

    [Fact]
    public void DetectorEmitsGapFindingEvent()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        FlashScenario.RequestDownload(t, size: 20);
        FlashScenario.Block(t, 1);
        FlashScenario.Block(t, 3);
        FlashScenario.Exit(t);
        var events = Run(new UdsTransferDetector(), t);
        Assert.Contains(events, e => e.KindId == "transfer.finding.trf-001");
    }

    [Fact]
    public void DetectorIsQuietWithoutTransfers()
    {
        Assert.Empty(Run(new UdsTransferDetector(), new TraceBuilder()));
        Assert.Empty(Run(new UdsTransferDetector(), new TraceBuilder().At(0).Periodic(0x100, [1, 2, 3], 5, 10)));
    }

    [Fact]
    public void DetectorIsRegisteredDeterministicAndCancellable()
    {
        AssertRegistered<UdsTransferDetector>(VehicleEventSlots.UdsTransfer);
        AssertDeterministic(new UdsTransferDetector(), FlashScenario.Clean());
        AssertCancellable(new UdsTransferDetector(), FlashScenario.Clean());
    }
}
