using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Diagnostics.Obd;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis;

/// <summary>
/// Shared, memoizing diagnostic prescan of one frame list. The expensive full-trace passes (UDS transaction pairing, OBD
/// decoding, conversations, identification DIDs, DTC lifecycles) run at most once, however many consumers (conversations,
/// events, conformance, reports, CLI) ask for them. Results are computed lazily and thread-safely; a pass that is cancelled
/// leaves nothing behind, so the next request starts it again. The object never copies the frames and holds no reference to
/// anything but the lists it produced. It is registered with the event pipeline as a service:
/// <c>services.With(prescan)</c> (see <see cref="Events.VehicleEventServices"/>); detectors that want it ask for
/// <c>services.Get&lt;DiagnosticPrescan&gt;()</c>.
/// </summary>
public sealed class DiagnosticPrescan
{
    private readonly object _gate = new();
    private IReadOnlyList<DiagnosticTransaction>? _uds;
    private IReadOnlyList<ObdTransaction>? _obd;
    private IReadOnlyList<DiagnosticConversation>? _conversations;
    private IReadOnlyList<EcuIdentity>? _identities;
    private IReadOnlyList<DtcStory>? _stories;
    private readonly Dictionary<string, int> _runs = new(StringComparer.Ordinal);

    public DiagnosticPrescan(
        IReadOnlyList<CanFrame> frames,
        IReadOnlyList<DidCatalog>? catalogs = null,
        Func<int, int>? sourceAt = null)
    {
        Frames = frames ?? throw new ArgumentNullException(nameof(frames));
        Catalogs = catalogs ?? [];
        SourceAt = sourceAt;
    }

    public IReadOnlyList<CanFrame> Frames { get; }
    public IReadOnlyList<DidCatalog> Catalogs { get; }
    public Func<int, int>? SourceAt { get; }

    /// <summary>How often each pass really ran (stage name to count); for tests and the benchmark.</summary>
    public IReadOnlyDictionary<string, int> Runs
    {
        get { lock (_gate) return new Dictionary<string, int>(_runs); }
    }

    /// <summary>True when this prescan was built for exactly this frame list (same instance), catalogs and source map.</summary>
    public bool IsFor(IReadOnlyList<CanFrame> frames, IReadOnlyList<DidCatalog>? catalogs, Func<int, int>? sourceAt = null) =>
        ReferenceEquals(Frames, frames) &&
        ReferenceEquals(SourceAt, sourceAt) &&
        (catalogs is null ? Catalogs.Count == 0 : ReferenceEquals(Catalogs, catalogs) || Catalogs.SequenceEqual(catalogs));

    /// <summary>Seeds already-computed UDS transactions so downstream consumers reuse them without running a second pass.</summary>
    public void SeedUdsTransactions(IReadOnlyList<DiagnosticTransaction> transactions)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        lock (_gate)
        {
            _uds ??= transactions;
        }
    }

    public IReadOnlyList<DiagnosticTransaction> UdsTransactions(CancellationToken cancellationToken = default,
        IProgress<UdsAnalysisProgress>? progress = null) =>
        Get(ref _uds, "uds", () => UdsTransactionAnalyzer.Analyze(Frames, Catalogs, progress, cancellationToken, SourceAt), cancellationToken);

    public IReadOnlyList<ObdTransaction> ObdTransactions(CancellationToken cancellationToken = default) =>
        Get(ref _obd, "obd", () => ObdDecoder.Decode(Frames, cancellationToken: cancellationToken), cancellationToken);

    public IReadOnlyList<DiagnosticConversation> Conversations(CancellationToken cancellationToken = default) =>
        Get(ref _conversations, "conversations", () => DiagnosticConversationBuilder.Build(
            Frames, UdsTransactions(cancellationToken), SourceAt, cancellationToken, ObdTransactions(cancellationToken), Catalogs), cancellationToken);

    public IReadOnlyList<EcuIdentity> Identities(CancellationToken cancellationToken = default) =>
        Get(ref _identities, "identities", () => EcuIdentityBuilder.Build(IsoTpReassembler.Reassemble(Frames, cancellationToken, null, SourceAt)), cancellationToken);

    public IReadOnlyList<DtcStory> DtcStories(CancellationToken cancellationToken = default) =>
        Get(ref _stories, "dtc", () =>
        {
            var observations = new List<DtcObservation>(DtcObservationSources.FromUds(UdsTransactions(cancellationToken)));
            observations.AddRange(DtcObservationSources.FromObd(ObdTransactions(cancellationToken)));
            observations.AddRange(J1939DmLifecycle.StoryObservations(Frames, SourceAt, cancellationToken));
            return DtcLifecycleBuilder.Build(observations, cancellationToken).Stories;
        }, cancellationToken);

    private T Get<T>(ref T? slot, string name, Func<T> compute, CancellationToken cancellationToken) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (slot is not null) return slot;
            // The lock is held while computing: concurrent callers wait for the one pass instead of repeating it.
            var value = compute();
            _runs[name] = _runs.GetValueOrDefault(name) + 1;
            slot = value;
            return value;
        }
    }
}
