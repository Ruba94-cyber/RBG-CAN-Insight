using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Reports;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B6.B6TestSupport;

namespace RbgCanInsight.Tests.R3.B3;

public sealed class PrescanSharingTests
{
    private static TraceBuilder Trace() => new TraceBuilder()
        .UdsExchange(Req, Resp, [0x10, 0x03], [0x50, 0x03, 0x00, 0x32, 0x01, 0xF4]).Advance(5)
        .UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41, 0x42]).Advance(5)
        .UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41, 0x42]).Advance(5)
        .UdsNegative(Req, Resp, [0x22, 0xF1, 0x91], 0x31);

    private static IReadOnlyList<DidCatalog> Catalogs() => [Catalog([Did(0xF405)])];

    [Fact]
    public void UdsPassRunsOnceForEventsConversationsReportAndAiExport()
    {
        var frames = Trace().ToFrames();
        var catalogs = Catalogs();
        var prescan = new DiagnosticPrescan(frames, catalogs);
        var services = VehicleEventServicesComposer.Compose(null, null, catalogs, null).With(prescan);

        // Events without conversations: detectors take the shared pass.
        var events = VehicleEventPipeline.Default.Run(
            new VehicleEventContext(frames, [], null, VehicleEventContext.DefaultGapThresholdNanoseconds, services),
            CancellationToken.None);
        Assert.NotEmpty(events);
        // Conversations, report data and AI export on the same prescan.
        _ = prescan.Conversations();
        var data = DiagnosticReportData.Compute(frames, catalogs, services, CancellationToken.None, prescan);
        Assert.NotEmpty(data.Conversations);
        var diagnostics = AiDiagnosticsInput.Compute(frames, new AiDiagnosticsSeed(catalogs, services, prescan));
        Assert.NotEmpty(diagnostics.Conversations);
        _ = AiDiagnosticsInput.Compute(frames, new AiDiagnosticsSeed(catalogs, services), prescan: prescan);

        Assert.Equal(1, prescan.Runs["uds"]);
        Assert.Equal(1, prescan.Runs["obd"]);
        Assert.Equal(1, prescan.Runs["conversations"]);
    }

    [Fact]
    public void ResultsAreIdenticalWithAndWithoutPrescan()
    {
        var frames = Trace().ToFrames();
        var catalogs = Catalogs();
        var plain = VehicleEventServicesComposer.Compose(null, null, catalogs, null);
        var shared = plain.With(new DiagnosticPrescan(frames, catalogs));

        List<VehicleEvent> Run(VehicleEventServices s) => VehicleEventPipeline.Default.Run(
            new VehicleEventContext(frames, [], null, VehicleEventContext.DefaultGapThresholdNanoseconds, s),
            CancellationToken.None).ToList();

        Assert.Equal(Run(plain), Run(shared));

        var a = AiDiagnosticsInput.Compute(frames, new AiDiagnosticsSeed(catalogs, plain));
        var b = AiDiagnosticsInput.Compute(frames, new AiDiagnosticsSeed(catalogs, plain), prescan: new DiagnosticPrescan(frames, catalogs));
        Assert.Equal(a.Events, b.Events);
        Assert.Equal(a.Conversations.Count, b.Conversations.Count);
        Assert.Equal(a.DtcStories.Count, b.DtcStories.Count);
        Assert.Equal(a.EcuIdentities.Count, b.EcuIdentities.Count);
    }

    [Fact]
    public void PrescanForAnotherFrameListIsIgnored()
    {
        var frames = Trace().ToFrames();
        var other = new DiagnosticPrescan(Trace().ToFrames(), Catalogs());
        var services = VehicleEventServices.Empty.With(other);
        var events = VehicleEventPipeline.Default.Run(
            new VehicleEventContext(frames, [], null, VehicleEventContext.DefaultGapThresholdNanoseconds, services),
            CancellationToken.None);
        Assert.NotNull(events);
        Assert.False(other.Runs.ContainsKey("uds"));
    }

    [Fact]
    public void CatalogsReachTheUdsEventsPass()
    {
        // Non-conventional identifiers are recognised as UDS only through catalog evidence (a DID of the catalog);
        // before the fix the events pass analysed the frames without catalogs and saw nothing here.
        var trace = new TraceBuilder()
            .UdsExchange(0x555, 0x556, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 0x01, 0x02]).Advance(5)
            .IsoTp(0x555, 0x556, [0x22, 0xF4, 0x05]);
        var frames = trace.ToFrames();
        var catalogs = Catalogs();
        var withCatalogs = VehicleEventServices.Empty.With(new SpecConformanceCatalogs(catalogs));
        var inputs = typeof(VehicleEventContext).Assembly.GetType("RbgCanInsight.Analysis.Events.UdsEventInputs")!;
        var method = inputs.GetMethod("Transactions")!;
        IReadOnlyList<DiagnosticTransaction> Tx(VehicleEventServices s) => (IReadOnlyList<DiagnosticTransaction>)method.Invoke(null,
            [new VehicleEventContext(frames, [], null, VehicleEventContext.DefaultGapThresholdNanoseconds, s), CancellationToken.None])!;
        var without = Tx(VehicleEventServices.Empty);
        var with = Tx(withCatalogs);
        Assert.Equal(UdsTransactionAnalyzer.Analyze(frames, catalogs).Count, with.Count);
        Assert.Equal(UdsTransactionAnalyzer.Analyze(frames, null).Count, without.Count);
        Assert.True(with.Count > without.Count);
        // The prescan's own catalogs are used when no catalog service is present.
        var viaPrescan = Tx(VehicleEventServices.Empty.With(new DiagnosticPrescan(frames, catalogs)));
        Assert.Equal(with.Count, viaPrescan.Count);
    }
}
