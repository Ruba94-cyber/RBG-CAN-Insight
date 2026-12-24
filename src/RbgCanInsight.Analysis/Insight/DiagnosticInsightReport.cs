using RbgCanInsight.Analysis.Events;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Diagnostics.Obd;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis.Insight;

/// <summary>Everything the diagnostic insight views show, computed once per analysis off the UI thread. Rows are built from
/// it by the pure row classes; nothing here depends on WPF.</summary>
public sealed record DiagnosticInsightReport(
    IReadOnlyList<VehicleEvent> Events,
    IReadOnlyList<DtcStory> DtcStories,
    IReadOnlyList<EcuIdentity> Identities,
    UdsTransferReport Transfers,
    SecurityAccessReport Security,
    IReadOnlyList<EcuStateSegment> StateSegments,
    IReadOnlyList<ConformanceRow> StructuralConformance,
    IReadOnlyList<DiagnosticTransaction> Transactions,
    long TraceEndNanoseconds)
{
    public static DiagnosticInsightReport Empty { get; } = new([], [], [], new UdsTransferReport([], []),
        new SecurityAccessReport([], [], []), [], [], [], 0);

    /// <summary>The loaded CDD/ODX files as seen by the views (names with source tags); empty without catalogs.</summary>
    public InsightCatalogContext Catalog { get; init; } = InsightCatalogContext.Empty;

    /// <summary>0x29 Authentication exchanges and findings (AUTH-001..005); null when none were analysed.</summary>
    public AuthenticationReport? Authentication { get; init; }

    /// <summary>0x86 ResponseOnEvent setups and event-triggered responses; null when none were analysed.</summary>
    public RoeReport? ResponseOnEvent { get; init; }

    /// <summary>Ignition / engine / bus-silence drive cycles of the trace (R2-15); feeds the cycle column of the DTC stories.</summary>
    public DriveCycleModel? DriveCycles { get; init; }

    /// <summary>Findings that do not depend on a loaded specification: UDS rules and ISO-TP rules.</summary>
    public int StructuralFindingCount => StructuralConformance.Count;
}

public static class DiagnosticInsightBuilder
{
    /// <summary>Runs the vehicle-event pipeline and the diagnostic analysers on a decoded trace.</summary>
    /// <param name="transactions">The UDS transactions of the same frame list (indices refer to <paramref name="frames"/>).</param>
    /// <param name="services">Detector inputs from <see cref="VehicleEventServicesComposer"/>.</param>
    public static DiagnosticInsightReport Build(
        IReadOnlyList<CanFrame> frames,
        IReadOnlyList<DiagnosticConversation> conversations,
        IReadOnlyList<DiagnosticTransaction> transactions,
        VehicleEventServices? services,
        CancellationToken cancellationToken = default,
        IReadOnlyList<ObdTransaction>? obdTransactions = null,
        IReadOnlyList<EcuIdentity>? identities = null,
        IReadOnlyList<DidCatalog>? catalogs = null,
        Func<int, int>? sourceAt = null)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(conversations);
        ArgumentNullException.ThrowIfNull(transactions);
        if (frames.Count == 0) return DiagnosticInsightReport.Empty;

        var context = new VehicleEventContext(frames, conversations, null, VehicleEventContext.DefaultGapThresholdNanoseconds,
            services ?? VehicleEventServices.Empty);
        var events = VehicleEventPipeline.Default.Run(context, cancellationToken);

        var observations = new List<DtcObservation>(DtcObservationSources.FromUds(transactions));
        observations.AddRange(DtcObservationSources.FromObd(obdTransactions ?? ObdDecoder.Decode(frames, cancellationToken: cancellationToken)));
        observations.AddRange(J1939DmLifecycle.StoryObservations(frames, sourceAt, cancellationToken));
        var stories = DtcLifecycleBuilder.Build(observations, cancellationToken).Stories;
        cancellationToken.ThrowIfCancellationRequested();

        identities ??= EcuIdentityBuilder.Build(IsoTpReassembler.Reassemble(frames, cancellationToken));
        var transfers = UdsTransferAnalyzer.Analyze(transactions, cancellationToken);
        var security = SecurityAccessAnalyzer.Analyze(transactions, cancellationToken);
        var traceEnd = frames[^1].TimestampNanoseconds;
        var tracker = DiagnosticSessionStateTracker.Reconstruct(transactions,
            new DiagnosticStateOptions { InferS3Expiry = true, TraceEndNanoseconds = traceEnd });
        var conformance = new List<ConformanceRow>();
        conformance.AddRange(ConformanceRows.FromUds(UdsConformanceChecker.Check(transactions, cancellationToken)));
        var isoTp = IsoTpConformanceAnalyzer.Analyze(frames, new IsoTpConformanceOptions(), cancellationToken);
        conformance.AddRange(ConformanceRows.FromIsoTp(isoTp.Findings));

        var catalog = catalogs is { Count: > 0 } ? new InsightCatalogContext(catalogs, conversations) : InsightCatalogContext.Empty;
        var driveCycles = BuildCycles(frames, conversations, services, cancellationToken);
        var responseOnEvent = ResponseOnEventTracker.AnalyzePerEcu(transactions,
            ecu => RoeCycleBoundaries.From(driveCycles, transactions, ecu), cancellationToken);
        var lanes = EcuStateLanes.Build(tracker.Changes, responseOnEvent);
        return new DiagnosticInsightReport(events, stories, identities, transfers, security, lanes,
            ConformanceRows.WithCatalog(conformance, catalog), transactions, traceEnd)
        {
            Catalog = catalog,
            DriveCycles = driveCycles,
            Authentication = AuthenticationAnalyzer.Analyze(transactions, cancellationToken),
            ResponseOnEvent = responseOnEvent
        };
    }

    private static DriveCycleModel BuildCycles(IReadOnlyList<CanFrame> frames, IReadOnlyList<DiagnosticConversation> conversations,
        VehicleEventServices? services, CancellationToken cancellationToken) =>
        DriveCycleSegmenter.Build(frames, conversations, services?.Get<DriveCycleSettings>(), services?.Get<DriveCycleInputs>(),
            cancellationToken);

    /// <summary>The specification findings of the loaded catalogs (all of them or one chosen), as grid rows.</summary>
    public static IReadOnlyList<ConformanceRow> SpecRows(
        IReadOnlyList<DiagnosticTransaction> transactions, IReadOnlyList<DidCatalog> catalogs, CancellationToken cancellationToken = default,
        InsightCatalogContext? catalog = null) =>
        catalogs.Count == 0 || transactions.Count == 0
            ? []
            : ConformanceRows.WithCatalog(
                ConformanceRows.FromSpec(SpecConformanceChecker.Check(transactions, catalogs, cancellationToken)), catalog);
}
