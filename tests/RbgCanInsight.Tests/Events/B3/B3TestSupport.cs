using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.Events.B3;

internal static class B3TestSupport
{
    public const uint Req = 0x7E0, Resp = 0x7E8, Req2 = 0x7E1, Resp2 = 0x7E9;
    public const long Ms = 1_000_000L;

    public static IReadOnlyList<DiagnosticTransaction> Transactions(TraceBuilder trace) =>
        UdsTransactionAnalyzer.Analyze(trace.ToFrames());

    public static VehicleEventContext Context(IReadOnlyList<CanFrame> frames) =>
        new(frames, [], null, VehicleEventContext.DefaultGapThresholdNanoseconds);

    public static List<VehicleEvent> Run(IVehicleEventDetector detector, TraceBuilder trace)
    {
        var frames = trace.ToFrames();
        var events = detector.Detect(Context(frames), CancellationToken.None).ToList();
        Assert.Empty(VehicleEventValidator.Validate(events, frames.Count));
        return events;
    }

    public static void AssertCancellable(IVehicleEventDetector detector, TraceBuilder trace)
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            detector.Detect(Context(trace.ToFrames()), cts.Token).ToList());
    }

    public static void AssertDeterministic(IVehicleEventDetector detector, TraceBuilder trace)
    {
        var frames = trace.ToFrames();
        var a = detector.Detect(Context(frames), CancellationToken.None).ToList();
        var b = detector.Detect(Context(frames), CancellationToken.None).ToList();
        Assert.Equal(a, b);
    }

    public static void AssertRegistered<T>(string slot) where T : IVehicleEventDetector
    {
        var stage = VehicleEventDetectorRegistry.Default.ImplementedStages.Single(s => s.Slot.Id == slot);
        Assert.IsType<T>(stage.Detector);
    }

    /// <summary>A hand-built transaction for cases the pairing logic would never produce (SID mismatch ...).</summary>
    public static DiagnosticTransaction Tx(int seq, byte[] request, byte[][] responses, long startMs = 0,
        long[]? responseMs = null, string ecu = "ECU 0", uint requestId = Req, uint responseId = Resp,
        DiagnosticOutcome outcome = DiagnosticOutcome.Positive)
    {
        var req = new IsoTpMessage(0, requestId, false, startMs * Ms, startMs * Ms + Ms, [seq * 10], request, true, "");
        var resps = new List<IsoTpMessage>();
        for (var i = 0; i < responses.Length; i++)
        {
            var t = (responseMs is null ? startMs + 5 + i * 10 : responseMs[i]) * Ms;
            resps.Add(new IsoTpMessage(0, responseId, false, t, t + Ms, [seq * 10 + 1 + i], responses[i], true, ""));
        }
        var end = resps.Count > 0 ? resps[^1].EndTimestampNanoseconds : req.EndTimestampNanoseconds;
        return new DiagnosticTransaction(seq, req, resps, new DiagnosticEndpoint("Tester", ecu,
                DiagnosticDirection.TesterToEcu, DiagnosticEvidence.Confirmed, "normal"),
            outcome, new DecodedUdsOperation(request[0], "", "", "", "", [], [], null, ""),
            req.StartTimestampNanoseconds, end, null, [seq * 10, seq * 10 + 1], "")
        { };
    }
}
