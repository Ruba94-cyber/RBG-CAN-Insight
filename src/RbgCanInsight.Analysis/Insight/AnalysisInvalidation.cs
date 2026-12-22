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
    Cli = 16,
    /// <summary>The comparison of the open trace with a reference trace (regression findings, diagnostic diff).</summary>
    Compare = 32
}

/// <summary>What the application has to run after a settings change: exactly the analyses the section affects.</summary>
public readonly record struct AnalysisRunPlan(bool FullRefresh, bool RebuildEvents, bool RerunCompare, bool DropReportCaches)
{
    public bool IsEmpty => !FullRefresh && !RebuildEvents && !RerunCompare && !DropReportCaches;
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
            [AnalysisSettingsSection.Alignment] = AnalysisStage.Compare | AnalysisStage.Report | AnalysisStage.AiExportCache,
            [AnalysisSettingsSection.DbcSet] = AnalysisStage.Events | AnalysisStage.Report | AnalysisStage.AiExportCache,
            [AnalysisSettingsSection.J1939UdsPgns] = AnalysisStage.Events | AnalysisStage.Conversations | AnalysisStage.Report | AnalysisStage.AiExportCache | AnalysisStage.Cli
        };

    public static AnalysisStage StagesFor(AnalysisSettingsSection section) =>
        Map.TryGetValue(section, out var stages) ? stages : AnalysisStage.Events | AnalysisStage.Conversations | AnalysisStage.Report | AnalysisStage.AiExportCache;

    /// <summary>The runs a change of <paramref name="section"/> requires. While a full analysis is already running
    /// (<paramref name="isBusy"/>), a light event rebuild would cancel it and work from stale conversations, so it is
    /// widened to a full refresh, which supersedes the running analysis cleanly. Use the overload with
    /// <c>isFullAnalysisRunning</c> when unrelated busy work (e.g. export or indexing) should not widen an event rebuild.</summary>
    public static AnalysisRunPlan PlanFor(AnalysisSettingsSection section, bool isBusy) =>
        PlanFor(section, isBusy, isFullAnalysisRunning: isBusy);

    /// <summary>The runs a change of <paramref name="section"/> requires, distinguishing an active full-analysis run
    /// (<paramref name="isFullAnalysisRunning"/>) from unrelated busy work (<paramref name="isBusy"/>).</summary>
    public static AnalysisRunPlan PlanFor(AnalysisSettingsSection section, bool isBusy, bool isFullAnalysisRunning)
    {
        var stages = StagesFor(section);
        var full = stages.HasFlag(AnalysisStage.Conversations) ||
                   (isFullAnalysisRunning && stages.HasFlag(AnalysisStage.Events));
        return new AnalysisRunPlan(
            FullRefresh: full,
            RebuildEvents: !full && stages.HasFlag(AnalysisStage.Events),
            RerunCompare: stages.HasFlag(AnalysisStage.Compare),
            DropReportCaches: stages.HasFlag(AnalysisStage.Report) || stages.HasFlag(AnalysisStage.AiExportCache));
    }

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
