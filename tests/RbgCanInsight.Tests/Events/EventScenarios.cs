using RbgCanInsight.Analysis;
using RbgCanInsight.Correlation;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO.Demo;
using RbgCanInsight.Tests.Synthetic;

namespace RbgCanInsight.Tests.Events;

/// <summary>Reusable synthetic scenarios for the event pipeline tests.</summary>
internal static class EventScenarios
{
    public const uint Req = 0x7E0;
    public const uint Resp = 0x7E8;

    /// <summary>A mixed diagnostic trace: session change, VIN read, DTC read, security NRC with pending
    /// responses, an unanswered request, DM1 traffic, an error burst, a long silence and background traffic.</summary>
    public static List<CanFrame> MixedFrames()
    {
        var b = new TraceBuilder().At(1);
        b.Periodic(0x100, [1, 2, 3, 4, 5, 6, 7, 8], 20, 5);
        b.UdsExchange(Req, Resp, [0x10, 0x03], [0x50, 0x03, 0x00, 0x32, 0x01, 0xF4]);
        b.Advance(20);
        b.UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, .. "SYNTHVIN0000000001"u8.ToArray()]);
        b.Advance(20);
        b.UdsExchange(Req, Resp, [0x19, 0x02, 0xFF], [0x59, 0x02, 0xFF, 0x12, 0x34, 0x56, 0x09, 0x1A, 0x2B, 0x3C, 0x2F]);
        b.Advance(20);
        b.UdsNegative(Req, Resp, [0x27, 0x01], 0x37, pendingCount: 1, pendingSpacingMilliseconds: 50);
        b.Advance(20);
        b.UdsExchange(Req, Resp, [0x2E, 0xF1, 0x23, 0x01], null);
        b.Advance(50);
        b.Dm1(0x00, 110, 3).Advance(100);
        b.Dm1NoFaults(0x00).Advance(100);
        b.ErrorBurst(3, 1);
        b.Advance(10);
        b.Periodic(0x100, [1, 2, 3, 4, 5, 6, 7, 8], 5, 5);
        b.Silence(3000);
        b.Periodic(0x100, [1, 2, 3, 4, 5, 6, 7, 8], 5, 5);
        return b.ToFrames();
    }

    public static IReadOnlyList<DiagnosticConversation> Conversations(IReadOnlyList<CanFrame> frames) =>
        DiagnosticConversationBuilder.Build(frames, UdsTransactionAnalyzer.Analyze(frames));

    public static IReadOnlyList<PlotMarkerInfo> Markers(IReadOnlyList<CanFrame> frames) =>
    [
        new(frames[3].TimestampNanoseconds, "First bookmark", 3),
        new(frames[^1].TimestampNanoseconds + 5, "", -1),
        new(frames[10].TimestampNanoseconds, "Same time, other frame", 11)
    ];

    /// <summary>Every scenario as (name, frames, markers) for golden / equivalence runs.</summary>
    public static IEnumerable<(string Name, IReadOnlyList<CanFrame> Frames, IReadOnlyList<PlotMarkerInfo>? Markers)> All()
    {
        var mixed = MixedFrames();
        yield return ("mixed", mixed, null);
        yield return ("mixed-markers", mixed, Markers(mixed));
        yield return ("demo", DemoTraceFactory.CreateFrames(), null);
        yield return ("empty", [], null);
        yield return ("errors-only", new TraceBuilder().At(1).ErrorBurst(5, 2).Silence(2000).ErrorFrame().ToFrames(), null);
        yield return ("functional-obd", new TraceBuilder().At(1).FunctionalRequest(0x7DF, [0x02, 0x01, 0x0C],
            (0x7E8, [0x04, 0x41, 0x0C, 0x1A, 0xF8])).ToFrames(), null);
    }

    /// <summary>One stable text line per event, used for golden comparisons.</summary>
    public static string Describe(PlotEvent e) => $"{e.TimestampNanoseconds}|{e.Kind}|{e.FrameIndex}|{e.Label}";
}
