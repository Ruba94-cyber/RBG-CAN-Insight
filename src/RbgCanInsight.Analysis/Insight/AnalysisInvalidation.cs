namespace RbgCanInsight.Analysis.Insight;

/// <summary>A user-changeable input of the analyses (a "settings section").</summary>
public enum AnalysisSettingsSection
{
    VehicleEvents,
    Catalogs,
    Redaction,
    Alignment,
    DbcSet,
    J1939UdsPgns
}

/// <summary>An analysis stage whose cached result may become stale.</summary>
[Flags]
public enum AnalysisStage
{
    None = 0,
    /// <summary>Vehicle events, DTC stories, ECU state lanes, conformance rows and the plot event strip.</summary>
    Events = 1,
    /// <summary>UDS transactions and the unified conversation list.</summary>
    Conversations = 2,
    /// <summary>HTML / PDF report model.</summary>
    Report = 4,
    /// <summary>The Export-for-AI document (built on demand; a cached copy must be dropped).</summary>
    AiExportCache = 8,
    /// <summary>The command-line tool reads the same settings from the project; it caches nothing in the app.</summary>
    Cli = 16
}

/// <summary>Central map from a settings section to the stages that must be re-run when it changes, so every code path
/// that applies settings re-runs the same analyses. Pure and total: adding an enum member without a map entry fails the test.</summary>
public static class AnalysisInvalidation
{
    private static readonly IReadOnlyDictionary<AnalysisSettingsSection, AnalysisStage> Map =
        new Dictionary<AnalysisSettingsSection, AnalysisStage>
        {
            [AnalysisSettingsSection.VehicleEvents] = AnalysisStage.Events | AnalysisStage.Report | AnalysisStage.AiExportCache | AnalysisStage.Cli,
            [AnalysisSettingsSection.Catalogs] = AnalysisStage.Events | AnalysisStage.Conversations | AnalysisStage.Report | AnalysisStage.AiExportCache | AnalysisStage.Cli,
            [AnalysisSettingsSection.Redaction] = AnalysisStage.Report | AnalysisStage.AiExportCache,
            [AnalysisSettingsSection.Alignment] = AnalysisStage.Events | AnalysisStage.Conversations | AnalysisStage.Report | AnalysisStage.AiExportCache,
            [AnalysisSettingsSection.DbcSet] = AnalysisStage.Events | AnalysisStage.Report | AnalysisStage.AiExportCache,
            [AnalysisSettingsSection.J1939UdsPgns] = AnalysisStage.Events | AnalysisStage.Conversations | AnalysisStage.Report | AnalysisStage.AiExportCache | AnalysisStage.Cli
        };

    public static AnalysisStage StagesFor(AnalysisSettingsSection section) =>
        Map.TryGetValue(section, out var stages) ? stages : AnalysisStage.Events | AnalysisStage.Conversations | AnalysisStage.Report | AnalysisStage.AiExportCache;

    /// <summary>True when the conversation list itself must be rebuilt (a full UDS refresh); otherwise rebuilding the
    /// event pipeline and the insight analysers on the existing conversations is enough.</summary>
    public static bool NeedsFullRefresh(AnalysisSettingsSection section) =>
        StagesFor(section).HasFlag(AnalysisStage.Conversations);
}

/// <summary>Generation counter for stale-result guarding: a result computed for an older generation is dropped.</summary>
public sealed class AnalysisGeneration
{
    private long _current;

    public long Current => Interlocked.Read(ref _current);

    /// <summary>Starts a new analysis run; every earlier run becomes stale.</summary>
    public long Begin() => Interlocked.Increment(ref _current);

    public bool IsCurrent(long generation) => Interlocked.Read(ref _current) == generation;
}
