using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Events.B3;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B3.B3TestSupport;

namespace RbgCanInsight.Tests;

/// <summary>Regression tests for the third code review of roadmap batches B0-B8.</summary>
public sealed class ReviewRound3Tests
{
    // J1939-21: ACK / NACK go to the global address and name the acknowledged node in byte 5.
    [Fact]
    public void J1939_GlobalAck_NamingTheRequester_AcknowledgesADirectedClearRequest()
    {
        const byte tester = 0xF9;
        var b = new TraceBuilder().At(1);
        b.Frame(TraceBuilder.J1939Id(0xEA00, tester, 0x00), [0xCC, 0xFE, 0x00], extended: true).Advance(20);
        b.Frame(TraceBuilder.J1939Id(0xE800, 0x00, 0xFF), [0, 0xFF, 0xFF, 0xFF, tester, 0xCC, 0xFE, 0x00], extended: true);
        var r = J1939DmLifecycle.Analyze(b.ToFrames());
        Assert.Single(r.Events, e => e.Kind == J1939DmEventKind.ClearAcknowledged);
        Assert.DoesNotContain(r.Events, e => e.Kind == J1939DmEventKind.ClearUnanswered);
    }

    [Fact]
    public void J1939_GlobalAck_NamingAnotherNode_IsNotMatched()
    {
        var b = new TraceBuilder().At(1);
        b.Frame(TraceBuilder.J1939Id(0xEA00, 0xF9, 0x00), [0xCC, 0xFE, 0x00], extended: true).Advance(20);
        b.Frame(TraceBuilder.J1939Id(0xE800, 0x00, 0xFF), [0, 0xFF, 0xFF, 0xFF, 0xFA, 0xCC, 0xFE, 0x00], extended: true);
        var r = J1939DmLifecycle.Analyze(b.ToFrames());
        Assert.DoesNotContain(r.Events, e => e.Kind == J1939DmEventKind.ClearAcknowledged);
        Assert.Single(r.Events, e => e.Kind == J1939DmEventKind.ClearUnanswered);
    }

    // NRC 0x78 is not a final answer; the later positive response must still be paired.
    [Fact]
    public void DynamicDid_ResponsePending_DoesNotDropTheFinalResponse()
    {
        var b = new TraceBuilder();
        b.UdsExchange(0x7E0, 0x7E8, [0x2C, 0x01, 0xF3, 0x00, 0xF4, 0x0C, 0x01, 0x02], [0x6C, 0x01, 0xF3, 0x00]).Advance(10);
        b.UdsExchange(0x7E0, 0x7E8, [0x22, 0xF3, 0x00], [0x7F, 0x22, 0x78]).Advance(100);
        b.Frame(0x7E8, [0x05, 0x62, 0xF3, 0x00, 0x1A, 0xF8, 0x00, 0x00]);
        var analysis = DynamicDidTracker.Analyze(IsoTpReassembler.Reassemble(b.ToFrames()));
        var read = Assert.Single(analysis.Reads);
        Assert.True(read.IsComplete);
    }

    // A reset ends the programming session and the security unlock.
    [Fact]
    public void Transfer_ResetBeforeRequestDownload_ForgetsProgrammingSessionAndSecurity()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        t.UdsExchange(Req, Resp, [0x11, 0x01], [0x51, 0x01]).Advance(10);
        FlashScenario.RequestDownload(t);
        FlashScenario.Block(t, 1);
        FlashScenario.Exit(t);
        var report = UdsTransferAnalyzer.Analyze(Transactions(t));
        Assert.Contains(report.Findings, f => f.Rule == UdsTransferAnalyzer.PreconditionsNotObserved &&
                                              f.Message.Contains("programming session not observed"));
    }

    [Fact]
    public void Transfer_RapidPowerShutdownDoesNotResetTheProgrammingSession()
    {
        var t = new TraceBuilder().At(0);
        FlashScenario.Prologue(t);
        t.UdsExchange(Req, Resp, [0x11, 0x04], [0x51, 0x04, 0x05]).Advance(10);
        FlashScenario.RequestDownload(t);
        FlashScenario.Block(t, 1);
        FlashScenario.Exit(t);
        var report = UdsTransferAnalyzer.Analyze(Transactions(t));
        Assert.DoesNotContain(report.Findings, f => f.Rule == UdsTransferAnalyzer.PreconditionsNotObserved);
    }

    // 0x28 sub-function 0x05 enables communication again.
    [Fact]
    public void Tracker_CommunicationControlEnableWithEnhancedAddress_IsNotAnOffState()
    {
        var t = new TraceBuilder().At(0);
        t.UdsExchange(Req, Resp, [0x28, 0x03, 0x01], [0x68, 0x03]).Advance(50);
        t.UdsExchange(Req, Resp, [0x28, 0x05, 0x01], [0x68, 0x05]).Advance(50);
        t.UdsExchange(Req, Resp, [0x10, 0x01], [0x50, 0x01, 0x00, 0x32, 0x01, 0xF4]);
        var tracker = DiagnosticSessionStateTracker.Reconstruct(Transactions(t));
        Assert.DoesNotContain(tracker.Changes, c => c.Kind == DiagnosticStateChangeKind.CommunicationRestored);
    }

    // CAN_DRIVER_ERROR style status records are not error frames on the wire.
    [Fact]
    public void BusError_DriverReports_AreNotCountedAsErrorFrames()
    {
        var frames = new List<CanFrame>();
        long ts = 0;
        for (var i = 0; i < 40; i++)
        {
            frames.Add(new CanFrame(0, 0, [], ts, CanFrameFlags.Error)
            {
                ErrorCode = CanErrorCodes.DriverReport, TransmitErrorCount = 10, ReceiveErrorCount = 0
            });
            ts += 100_000;
        }
        var events = new BusErrorDetector().Detect(
            new VehicleEventContext(frames, [], null, VehicleEventContext.DefaultGapThresholdNanoseconds),
            CancellationToken.None).ToList();
        Assert.Empty(events);
    }

    // Stored files may hold numeric enum text; undefined values must fall back instead of reaching the detectors.
    [Fact]
    public void Project_UndefinedEnumValues_FallBackOrAreDropped()
    {
        var stored = new ProjectVehicleEventSettings
        {
            SignalRules = [new ProjectSignalRule { Name = "r", SignalKey = "k", Mode = "99", Threshold = 1 }],
            LevelRules = [new ProjectLevelRule { Name = "l", SignalKey = "k", Threshold = 1, Direction = "77" }]
        };
        var settings = ProjectVehicleEventSettings.ToSettings(stored);
        Assert.Empty(settings.SignalRules);
        Assert.All(settings.LevelRules, l => Assert.True(Enum.IsDefined(l.Direction)));
    }
}
