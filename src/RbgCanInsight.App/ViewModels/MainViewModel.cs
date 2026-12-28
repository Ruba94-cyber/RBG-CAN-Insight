using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Analysis.Reports;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.App.Common;
using RbgCanInsight.Correlation;
using RbgCanInsight.Dbc;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using RbgCanInsight.TraceIO.Demo;
using RbgCanInsight.TraceIO.Doip;
using RbgCanInsight.TraceIO.Sessions;

namespace RbgCanInsight.App.ViewModels;

public sealed record RecentFile(string Path, string Kind)
{
    public string FileName => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? string.Empty;
}

/// <summary>One source in the trace file explorer. Null Path selects the combined view.</summary>
public sealed record TraceWorkspaceEntry(string? Path, string DisplayName, bool IsCurrent, bool CanRemove,
    string? Details = null)
{
    public string Description => Path is null ? "All source traces, aligned according to the session mode" :
        string.IsNullOrWhiteSpace(Details) ? SourceDisplayName.Location(Path) : SourceDisplayName.Location(Path) + Environment.NewLine + Details;
    public string ActionLabel => IsCurrent ? "Viewing" : "View";
    public string FocusLabel => Path is null ? "All rows" : "Focus";
    public bool CanView => !IsCurrent;
}
public sealed record TraceImportChannelRow(TraceChannelHealth Health)
{
    public string ChannelText => $"CAN {Health.Channel + 1}";
    public long Frames => Health.Frames;
    public long ErrorFrames => Health.ErrorFrames;
    public long RemoteFrames => Health.RemoteFrames;
    public long CanFdFrames => Health.CanFdFrames;
    public long OutOfOrderTimestamps => Health.OutOfOrderTimestamps;
}


public sealed record WorkspacePreset(
    int SelectedNavIndex,
    int ThemeIndex,
    int TraceViewModeIndex,
    double TracePlaybackSpeed,
    double SignalPlaybackSpeed,
    double SignalWindowSeconds,
    double ByteMatrixPlaybackSpeed,
    int MappingStatusFilterIndex,
    IReadOnlyList<string> WatchKeys);

/// <summary>
/// A full offline analysis session: which files were loaded (trace, DBC/ARXML, CDD/ODX, a
/// reviewed DID map) plus enough workspace state (filters, watch list, plotted signals) to pick
/// up exactly where the analyst left off — as opposed to <see cref="WorkspacePreset"/>, which only
/// remembers UI state and assumes the same files are already loaded.
/// </summary>
public sealed record SessionData(
    string? TracePath,
    IReadOnlyList<string> DbcPaths,
    IReadOnlyList<string> CatalogPaths,
    string? MappingPath,
    int SelectedNavIndex,
    int ThemeIndex,
    int TraceViewModeIndex,
    double TracePlaybackSpeed,
    double SignalPlaybackSpeed,
    double SignalWindowSeconds,
    double ByteMatrixPlaybackSpeed,
    int MappingStatusFilterIndex,
    IReadOnlyList<string> WatchKeys,
    IReadOnlyList<string> PlottedKeys,
    string TraceSearchText,
    string TraceRuleText,
    string SignalsSearchText,
    string MatrixSearchText,
    string ByteMatrixFilterText,
    string StatisticsSearchText,
    string MappingSearchText,
    string? TraceRelativePath = null,
    IReadOnlyList<string>? DbcRelativePaths = null,
    IReadOnlyList<string>? CatalogRelativePaths = null,
    string? MappingRelativePath = null,
    IReadOnlyList<string>? TracePaths = null,
    IReadOnlyList<string>? TraceRelativePaths = null,
    string? TraceMergeMode = null,
    IReadOnlyList<TraceNotebookPage>? TraceNotebooks = null,
    string? ActiveTraceNotebookId = null,
    int? DataStudioSectionIndex = null);

public sealed record UnmatchedIdentifierRow(
    int Channel,
    string Identifier,
    long FrameCount,
    string FirstTimeText,
    string LastTimeText,
    string Hint)
{
    /// <summary>Same "0x" notation as the coverage and E2E windows.</summary>
    public string IdentifierText => Identifier.EndsWith('x') ? "0x" + Identifier[..^1] + " (29-bit)" : "0x" + Identifier;
}

public sealed record CompareTraceRow(
    int Channel,
    string Identifier,
    long BaseFrames,
    long CompareFrames,
    long FrameDelta,
    string BaseRate,
    string CompareRate,
    string Status);

public sealed record CompareSignalRow(
    string Ecu,
    string Message,
    string Signal,
    string Unit,
    int BaseSamples,
    int CompareSamples,
    string BaseLast,
    string CompareLast,
    string DeltaLast,
    string BaseRange,
    string CompareRange,
    string Status,
    SignalChangeReport? BaseReport,
    SignalChangeReport? CompareReport);

public sealed class WatchSignalRow : ObservableObject
{
    private string _valueText = "-";
    private string _timeText = "-";

    public WatchSignalRow(PlotSeriesViewModel series)
    {
        Series = series;
    }

    public PlotSeriesViewModel Series { get; }
    public string Ecu => Series.Transmitter;
    public string Message => Series.MessageName;
    public string Signal => Series.SignalName;
    public string Unit => Series.Unit;
    public string Identifier => "0x" + Series.IdentifierHex;

    public string ValueText
    {
        get => _valueText;
        private set => SetProperty(ref _valueText, value);
    }

    public string TimeText
    {
        get => _timeText;
        private set => SetProperty(ref _timeText, value);
    }

    public void Update(long cursorTimestampNanoseconds)
    {
        if (Series.Samples.Count == 0)
        {
            ValueText = "-";
            TimeText = "-";
            return;
        }

        var timestamp = cursorTimestampNanoseconds >= 0
            ? cursorTimestampNanoseconds
            : Series.Samples[^1].TimestampNanoseconds;
        var sample = LatestSampleAtOrBefore(Series.Samples, timestamp);
        if (sample is null)
        {
            ValueText = "-";
            TimeText = "-";
            return;
        }
        var unit = string.IsNullOrWhiteSpace(Unit) ? string.Empty : " " + Unit;
        ValueText = sample.Value.Value.ToString("G6", System.Globalization.CultureInfo.InvariantCulture) + unit;
        TimeText = (sample.Value.TimestampNanoseconds / 1_000_000_000d)
            .ToString("F6", System.Globalization.CultureInfo.InvariantCulture) + " s";
    }

    private static SignalSample? LatestSampleAtOrBefore(IReadOnlyList<SignalSample> samples, long timestamp)
    {
        var low = 0;
        var high = samples.Count;
        while (low < high)
        {
            var mid = low + (high - low) / 2;
            if (samples[mid].TimestampNanoseconds <= timestamp) low = mid + 1;
            else high = mid;
        }
        // A future sample must not be displayed as if the ECU had already sent it.
        return low == 0 ? null : samples[low - 1];
    }
}

public sealed class StatisticsRowViewModel : Common.IRowIdentity
{
    public object RowKey => (Row.Channel, Row.Identifier, Row.IsExtended, SourceIndex, SourceName);

    public StatisticsRowViewModel(MessageStatisticsRow row, string messageName, string ecu,
        int? sourceIndex = null, string sourceName = "Combined")
    {
        Row = row;
        // Without a database a 29-bit identifier still says who sends what, if it is read as J1939.
        var j1939 = messageName.Length == 0 && row.IsExtended ? J1939.Explain(row.Identifier) : null;
        MessageName = j1939 is null ? messageName : $"PGN {j1939.Pgn} (J1939?)";
        Ecu = j1939 is null || ecu.Length > 0 ? ecu : $"SA 0x{j1939.SourceAddress:X2}?";
        SourceIndex = sourceIndex;
        SourceName = sourceName;
    }

    public MessageStatisticsRow Row { get; }
    public int RawChannel => Row.Channel;
    public uint RawIdentifier => Row.Identifier;
    public bool IsExtended => Row.IsExtended;
    public int Channel => Row.Channel + 1;
    public string Identifier =>
        Row.Identifier.ToString(Row.IsExtended ? "X8" : "X3", System.Globalization.CultureInfo.InvariantCulture) +
        (Row.IsExtended ? "x" : string.Empty);
    public string MessageName { get; }
    public string Ecu { get; }
    public int? SourceIndex { get; }
    public string SourceName { get; }
    public long FrameCount => Row.FrameCount;
    public double AveragePeriodMs => Row.AveragePeriodMilliseconds;
    /// <summary>"-" when no period exists (a single frame), instead of a misleading 0.0.</summary>
    public string AveragePeriodText => Row.FrameCount < 2 || Row.AveragePeriodMilliseconds <= 0
        ? "-"
        : Row.AveragePeriodMilliseconds.ToString("F1", System.Globalization.CultureInfo.InvariantCulture);
    public double MinPeriodMs => Row.MinPeriodMilliseconds;
    public double MaxPeriodMs => Row.MaxPeriodMilliseconds;
    public string RateText => Row.AveragePeriodMilliseconds <= 0
        ? "-"
        : (1000d / Row.AveragePeriodMilliseconds).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " Hz";
    public string JitterText => Row.FrameCount < 2
        ? "-"
        : (Row.MaxPeriodMilliseconds - Row.MinPeriodMilliseconds).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " ms";
    public string StdDevText => Row.FrameCount < 2
        ? "-"
        : Row.StdDevPeriodMilliseconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + " ms";
    public int BurstCount => Row.BurstCount;
    public string BurstCountText => Row.BurstCount > 0
        ? Row.BurstCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
        : "-";
    public string LengthText => Row.MinLength == Row.MaxLength
        ? Row.MinLength.ToString(System.Globalization.CultureInfo.InvariantCulture)
        : $"{Row.MinLength}-{Row.MaxLength}";
    public string PresenceText { get; init; } = string.Empty;
    public string FirstTimeText => (Row.FirstTimestampNanoseconds / 1_000_000_000d).ToString("F3", System.Globalization.CultureInfo.InvariantCulture);
    public string LastTimeText => (Row.LastTimestampNanoseconds / 1_000_000_000d).ToString("F3", System.Globalization.CultureInfo.InvariantCulture);

    public bool Matches(string search) =>
        string.IsNullOrWhiteSpace(search) ||
        Identifier.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        MessageName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        Ecu.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        SourceName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        Channel.ToString(System.Globalization.CultureInfo.InvariantCulture) == search.Trim();
}

/// <summary>Estimated bus load for one channel, driven by a user-editable assumed bitrate (see
/// <see cref="BusLoadCalculator"/> for why this is never silently auto-detected).</summary>
public sealed class ChannelBusLoadRowViewModel : ObservableObject
{
    private readonly long _totalBits;
    private readonly long _spanNanoseconds;
    private double _bitrateKbps = 500;

    /// <param name="totalBits">Nominal unstuffed bit total of this channel's frames. Only the
    /// aggregate is kept, never a copy of the frames, so a disk-backed trace stays disk-backed.</param>
    public ChannelBusLoadRowViewModel(int channel, long frameCount, long totalBits, long spanNanoseconds,
        double? loggedMeanPercent = null)
    {
        LoggedLoadText = loggedMeanPercent is { } logged
            ? "· logged by recorder: " + logged.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + " % (mean)"
            : string.Empty;
        Channel = channel;
        FrameCount = frameCount;
        _totalBits = totalBits;
        _spanNanoseconds = spanNanoseconds;
    }

    public int Channel { get; }
    public string ChannelText => $"Ch {Channel + 1}";
    public long FrameCount { get; }

    public double BitrateKbps
    {
        get => _bitrateKbps;
        set
        {
            if (SetProperty(ref _bitrateKbps, Math.Max(1, value)))
            {
                OnPropertyChanged(nameof(LoadPercent));
                OnPropertyChanged(nameof(LoadPercentText));
            }
        }
    }

    /// <summary>Non-empty only when the source file carried logger-written Statistic: lines.</summary>
    public string LoggedLoadText { get; }

    public double LoadPercent => BusLoadCalculator.ComputeLoadPercent(_totalBits, _spanNanoseconds, _bitrateKbps * 1000);
    public string LoadPercentText => LoadPercent.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + " %";
}

/// <summary>
/// One chronological timing incident (see <see cref="TimingIncident"/>), dressed up with the
/// ECU/message names resolved from the loaded DBC for display. Trace health is read as a
/// timeline of individual events, not a per-signal roll-up — the same ID can appear on several
/// rows if it had more than one anomalous gap over the trace.
/// </summary>
public sealed class TraceHealthRowViewModel
{
    public TraceHealthRowViewModel(TimingIncident incident, string ecu, string messageName, string severity, int estimatedMissingFrames)
    {
        Incident = incident;
        Ecu = ecu;
        MessageName = messageName;
        Severity = severity;
        EstimatedMissingFrames = estimatedMissingFrames;
    }

    public TimingIncident Incident { get; }
    public int FrameIndex => Incident.FrameIndex;
    public int RawChannel => Incident.Channel;
    public uint RawIdentifier => Incident.Identifier;
    public bool IsExtended => Incident.IsExtended;
    public int Channel => Incident.Channel + 1;
    public string Identifier =>
        Incident.Identifier.ToString(Incident.IsExtended ? "X8" : "X3", System.Globalization.CultureInfo.InvariantCulture) +
        (Incident.IsExtended ? "x" : string.Empty);
    public string Ecu { get; }
    public string MessageName { get; }
    public long TimestampNanoseconds => Incident.TimestampNanoseconds;
    public string TimeText => (Incident.TimestampNanoseconds / 1_000_000_000d).ToString("F3", System.Globalization.CultureInfo.InvariantCulture);
    public double GapMs => Incident.GapMilliseconds;
    public double AveragePeriodMs => Incident.AveragePeriodMilliseconds;
    public double GapRatio => Incident.RatioVsAverage;
    public int EstimatedMissingFrames { get; }
    public string Severity { get; }
    public string Finding => EstimatedMissingFrames > 0
        ? $"Gap of {GapMs:F1} ms ({GapRatio:F1}x average period); about {EstimatedMissingFrames:N0} frame(s) may be missing."
        : $"Gap of {GapMs:F1} ms ({GapRatio:F1}x average period).";
    public string GapText => GapMs.ToString("F1", System.Globalization.CultureInfo.InvariantCulture);
    public string AveragePeriodText => AveragePeriodMs <= 0 ? "-" : AveragePeriodMs.ToString("F3", System.Globalization.CultureInfo.InvariantCulture);
    public string GapRatioText => GapRatio.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "x";
}

public sealed class PresetLibraryRowViewModel(PresetLibraryEntry entry)
{
    public PresetLibraryEntry Entry { get; private set; } = entry;
    public string Path => Entry.Path;
    public string SavedAtText => Entry.SavedAt.LocalDateTime.ToString("g", System.Globalization.CultureInfo.CurrentCulture);

    public string Name
    {
        get => Entry.Name;
        set
        {
            if (string.IsNullOrWhiteSpace(value) || value == Entry.Name)
            {
                return;
            }

            PresetLibraryStore.Rename(Entry.Path, value);
            Entry = Entry with { Name = value };
        }
    }
}

public sealed record DbcMessageCatalogRow(
    string Database,
    string SourceFile,
    string Identifier,
    string Name,
    string Transmitter,
    int Length,
    int SignalCount,
    string CoverageText,
    string Comment,
    string NominalCycleText = "—");

public sealed record DbcSignalCatalogRow(
    string Database,
    string Ecu,
    string Message,
    string Identifier,
    string Signal,
    string Unit,
    string StartBit,
    int BitLength,
    string RangeText,
    string ScalingText,
    string Comment,
    string ByteOrderText = "",
    string EncodingText = "",
    string MultiplexText = "",
    int NamedValuesCount = 0,
    long ObservedSamples = 0,
    int ObservedChannels = 0)
{
    public string ObservedText => ObservedSamples == 0
        ? "Not observed"
        : $"{ObservedSamples:N0} {(ObservedSamples == 1 ? "sample" : "samples")} · {ObservedChannels} CAN";
}

public sealed class DbcDatabaseRowViewModel : ObservableObject
{
    private readonly Action? _optionsChanged;
    private bool _matchByPgn;
    private int _channelIndex;

    public DbcDatabaseRowViewModel(
        string name,
        string path,
        int messageCount,
        int signalCount,
        int matchedIdentifierCount,
        long matchedFrameCount,
        IReadOnlyList<string> warnings,
        IReadOnlyList<string> channelChoices,
        bool matchByPgn,
        int channelIndex,
        Action? optionsChanged)
    {
        Name = name;
        Path = path;
        MessageCount = messageCount;
        SignalCount = signalCount;
        MatchedIdentifierCount = matchedIdentifierCount;
        MatchedFrameCount = matchedFrameCount;
        Warnings = warnings;
        ChannelChoices = channelChoices;
        _matchByPgn = matchByPgn;
        _channelIndex = Math.Clamp(channelIndex, 0, Math.Max(0, channelChoices.Count - 1));
        _optionsChanged = optionsChanged;
    }

    public string Name { get; }
    public string Path { get; }
    public string FileName => System.IO.Path.GetFileName(Path);
    public int MessageCount { get; }
    public int SignalCount { get; }
    public int MatchedIdentifierCount { get; }
    public long MatchedFrameCount { get; }
    public IReadOnlyList<string> Warnings { get; }
    public bool HasWarnings => Warnings.Count > 0;
    public string WarningBadge => HasWarnings ? $"⚠ {Warnings.Count}" : string.Empty;
    public string WarningsText => Warnings.Count == 0
        ? "No parse warnings."
        : string.Join(Environment.NewLine, Warnings);

    public IReadOnlyList<string> ChannelChoices { get; }

    /// <summary>J1939 mode: match trace frames to this DBC by PGN instead of the full 29-bit ID.</summary>
    public bool MatchByPgn
    {
        get => _matchByPgn;
        set
        {
            if (SetProperty(ref _matchByPgn, value))
            {
                _optionsChanged?.Invoke();
            }
        }
    }

    /// <summary>0 = all channels; N = only channel N.</summary>
    public int ChannelIndex
    {
        get => _channelIndex;
        set
        {
            if (SetProperty(ref _channelIndex, value))
            {
                _optionsChanged?.Invoke();
            }
        }
    }

    public string CoverageText => MatchedFrameCount == 0
        ? "No trace match"
        : $"{MatchedIdentifierCount:N0} IDs · {MatchedFrameCount:N0} frames";
}

/// <summary>
/// Application shell and session: owns the loaded trace, DBC databases and analysis results,
/// wires the per-view models together and handles navigation.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private sealed record DbcOptionsState(bool MatchByPgn, int ChannelIndex);

    private sealed record CoverageSnapshot(
        Dictionary<string, (int MatchedIds, long MatchedFrames)> ByDatabase,
        long DecodedFrames,
        int DecodedIdentifiers,
        HashSet<uint> SeenMessageIdentifiers,
        List<UnmatchedIdentifierRow> Unmatched);

    // Swap the fully imported List reference atomically instead of copying every
    // 80+ byte CanFrame into a second List and a third array. This keeps active
    // analysis/UI readers on their original immutable-in-practice snapshot.
    private IReadOnlyList<CanFrame> _frames = [];
    private IReadOnlyList<CanFrame> _framesSnapshot = [];
    // Owns the frame storage of the loaded trace (a memory-mapped spill file for very large ones).
    private CanFrameCollection? _loadedFrames;
    private readonly List<DbcDatabase> _databases = [];
    // User configuration of the vehicle-event detectors (NM mapping, power-state options, signal rules). Restored from the
    // project; the defaults apply when nothing is configured.
    public RbgCanInsight.Analysis.Events.VehicleEventSettings VehicleEventSettings { get; set; } = new();
    private readonly Dictionary<string, string> _databasePaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DbcOptionsState> _dbcOptions = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _autoResolvedDbcFixKeys = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, (int MatchedIds, long MatchedFrames)> _coverageByDb = new(StringComparer.OrdinalIgnoreCase);
    private List<UnmatchedIdentifierRow> _unmatchedRows = [];
    private int _lastAutoResolvedUnmatchedCount;
    private IReadOnlyList<SignalTimeline> _timelines = [];
    private IReadOnlyList<SignalChangeReport> _reports = [];
    private IReadOnlyList<MessageStatisticsRow> _statistics = [];
    private DbcCycleTimingResult _cycleTimingResult = DbcCycleTimingResult.Empty;
    private SignalStateTransitionReport _stateTransitionReport = new([], 0, 0, 0);
    private DbcNetworkMatrixReport _networkMatrixReport = new([], [], 0, 0, 0);
    private IReadOnlyList<DbcDecoder> _decoders = [];
    private long _decodedFrameCount;
    private long _decodedSampleCount;
    private int _decodedIdentifierCount;

    private int _selectedNavIndex;
    private bool _isBusy;
    private string _busyText = string.Empty;
    private double? _busyProgressPercent;
    private System.Threading.CancellationTokenSource? _analysisCancellation;
    /// <summary>Set while <c>RebuildAnalysisAsync</c> runs; see <c>ApplyAnalysisInvalidationAsync</c>.</summary>
    private System.Threading.CancellationTokenSource? _fullAnalysis;
    private string _statusText = "Open a CAN trace to start.";
    private int _themeIndex;
    private string _traceName = string.Empty;
    private string _tracePath = string.Empty;
    private readonly List<string> _traceWorkspacePaths = new();
    private TraceMergeMode _traceWorkspaceMode = TraceMergeMode.ByTime;
    private TraceSessionSourceIndex? _traceSourceIndex;
    private IReadOnlyList<TraceSessionSourceSummary> _traceSourceSummaries = [];
    private readonly Dictionary<string, string> _traceSourceLabels = new(StringComparer.OrdinalIgnoreCase);
    private string? _activeTraceWorkspacePath;
    private bool _traceImportRunningValue;
    /// <summary>True while an import, removal, undo or AI export owns the loaded frames. Changing it refreshes the
    /// commands that depend on it, so buttons never look enabled while a click would be ignored.</summary>
    private bool _traceImportRunning
    {
        get => _traceImportRunningValue;
        set
        {
            if (_traceImportRunningValue == value) return;
            _traceImportRunningValue = value;
            _removeAllTraceSourcesCommand?.RaiseCanExecuteChanged();
            _removeTraceSourceCommand?.RaiseCanExecuteChanged();
            _removeTraceSourcePathCommand?.RaiseCanExecuteChanged();
            RaiseUndoStateChanged();
        }
    }
    // Bumped whenever a trace import/restore commits new frames. A source removal records the value after its
    // OWN reload, so its Undo stays valid until any later import changes the loaded data.
    private int _importGeneration;
    // True only while RemoveTraceSourcesAsync reloads the remaining files: the previous frames are retained for
    // Undo instead of being disposed, and the reload does not move the user to another view.
    private bool _internalReload;
    private CanFrameCollection? _retainedFrames;
    private SourceRemovalUndo? _undo;
    private AsyncCommand? _undoSourceRemovalCommand;
    private AsyncCommand? _addTraceFilesCommand;
    private RelayCommand<TraceWorkspaceEntry>? _viewTraceSourceCommand;
    private RelayCommand<TraceWorkspaceEntry>? _focusTraceSourceCommand;
    private RelayCommand? _clearTraceSourceFocusCommand;
    private RelayCommand<TraceWorkspaceEntry>? _removeTraceSourceCommand;
    private AsyncCommand? _openOriginalTraceSourceCommand;
    private TraceImportHealthSnapshot? _traceImportHealth;
    private TraceSourceFingerprint? _traceSourceFingerprint;
    private string _dbcCatalogSearchText = string.Empty;
    private bool _dbcObservedOnly;
    private readonly DebounceTimer _dbcSearchDebounce = new();
    private string _statisticsSearchText = string.Empty;
    private string _statisticsScope = "Combined";
    private bool _isSourceStatisticsLoading;
    private IReadOnlyList<CanFrame>? _sourceStatisticsSnapshot;
    private TraceSessionSourceIndex? _sourceStatisticsIndex;
    private List<StatisticsRowViewModel>? _sourceStatisticsRows;
    private Task<IReadOnlyList<SourceMessageStatisticsRow>>? _sourceStatisticsTask;
    private IReadOnlyList<CanFrame>? _sourceStatisticsTaskSnapshot;
    private TraceSessionSourceIndex? _sourceStatisticsTaskIndex;
    private readonly CancellableTaskRegistry _sourceStatisticsJobs = new();
    private bool _sourceStatisticsBlocked;
    private long _sourceStatisticsGeneration;
    private DbcDatabaseRowViewModel? _selectedDbcDatabase;
    private DbcMessageCatalogRow? _selectedDbcMessage;
    private DbcSignalCatalogRow? _selectedDbcSignal;
    private RelayCommand? _plotSelectedDbcSignalCommand;
    private RelayCommand? _openSelectedDbcSignalFrameCommand;
    private RelayCommand? _mapSelectedDiagnosticDidCommand;
    private RelayCommand? _browseDiagnosticCatalogCommand;
    private RelayCommand? _browseSelectedMappingDidCommand;
    private RelayCommand? _showSelectedDiagnosticDidSamplesCommand;
    private StatisticsRowViewModel? _selectedStatisticsRow;
    private long _plotCursorNs = -1;
    private RelayCommand<object>? _navigateCommand;
    private RelayCommand<string>? _openStatisticsRowCommand;
    private RelayCommand<string>? _filterTraceByIdentifierCommand;

    private AsyncCommand? _openTraceCommand;
    private AsyncCommand? _openDemoCommand;
    private AsyncCommand? _loadDbcCommand;
    private AsyncCommand? _exportDecodedSignalsCommand;
    private AsyncCommand? _exportDbcDefinitionsCommand;
    private AsyncCommand? _compareDbcFilesCommand;
    private AsyncCommand? _exportDbcComparisonCommand;
    private RelayCommand? _inspectBaselineDbcDiffCommand;
    private RelayCommand? _inspectCurrentDbcDiffCommand;
    private DbcDefinitionDiffRow? _selectedDbcComparisonDiffRow;
    private AsyncCommand? _exportDiagnosticDefinitionsCommand;
    private AsyncCommand? _compareDiagnosticFilesCommand;
    private AsyncCommand? _exportDiagnosticComparisonCommand;
    private RelayCommand? _inspectBaselineDiagnosticDiffCommand;
    private RelayCommand? _inspectCurrentDiagnosticDiffCommand;
    private DiagnosticDefinitionDiffRow? _selectedDiagnosticDiffRow;
    private IReadOnlyList<DidCatalog>? _comparisonDiagnosticBefore;
    private IReadOnlyList<DidCatalog>? _comparisonDiagnosticAfter;
    private DiagnosticDefinitionDiffReport? _diagnosticDefinitionComparison;
    private string _comparisonDiagnosticBeforeFile = string.Empty;
    private string _comparisonDiagnosticAfterFile = string.Empty;
    private bool _diagnosticComparisonChangesOnly = true;
    private string _diagnosticComparisonSearchText = string.Empty;
    private string _selectedDiagnosticComparisonEcu = "All ECUs";
    private string _selectedDiagnosticComparisonScope = "All types";
    private DbcDatabase? _comparisonDbcBaseline;
    private DbcDatabase? _comparisonDbcCurrent;
    private DbcDefinitionDiffReport? _dbcDefinitionComparison;
    private bool _dbcComparisonChangesOnly = true;
    private string _comparisonDbcBaselineFile = string.Empty;
    private string _comparisonDbcCurrentFile = string.Empty;
    private AsyncCommand? _exportEngineeringParametersCommand;
    private AsyncCommand? _exportSelectedDiagnosticDidCommand;
    private AsyncCommand? _savePresetCommand;
    private AsyncCommand? _saveSessionCommand;
    private AsyncCommand? _loadSessionCommand;
    private AsyncCommand? _compareTraceCommand;
    private AsyncCommand? _exportReportCommand;

    /// <summary>
    /// Set by the view to a delegate that renders whichever analysis view is currently on screen
    /// to a PNG. The view model has no rendering capability of its own (no FrameworkElement
    /// reference), so it calls back into the view only when building an export report.
    /// </summary>
    public Func<byte[]?>? CaptureViewScreenshot { get; set; }

    private RelayCommand? _aboutCommand;
    private RelayCommand<DbcDatabaseRowViewModel>? _removeDbcCommand;
    private RelayCommand? _clearDbcCommand;
    private RelayCommand<RecentFile>? _openRecentCommand;
    private RelayCommand<SignalDetailRow>? _plotTraceSignalCommand;
    private RelayCommand<SignalDetailRow>? _quickPlotTraceSignalCommand;
    private RelayCommand<SignalDetailRow>? _watchTraceSignalCommand;
    private RelayCommand<WatchSignalRow>? _removeWatchSignalCommand;
    private RelayCommand? _plotSelectedTraceMessageCommand;
    private RelayCommand? _inspectSelectedTraceUdsCommand;
    private RelayCommand? _inspectSelectedTraceDbcCommand;
    private RelayCommand? _showUdsProblemsCommand;
    private RelayCommand<string>? _startInvestigationCommand;
    private RelayCommand? _plotSelectedByteMatrixRowCommand;
    private RelayCommand? _plotSelectedMappingCommand;

    public MainViewModel()
    {
        // Created once, on the thread that owns the view-model (the UI thread in the app).
        _statusExpiryTimer = new System.Windows.Threading.DispatcherTimer(
            System.Windows.Threading.DispatcherPriority.Background)
        {
            Interval = StatusLifetime
        };
        _statusExpiryTimer.Tick += OnStatusExpiryTick;
        Trace = new TraceViewModel();
        Notebook = new TraceNotebookWorkspace(this);
        DataStudio = new DataStudioViewModel(this);
        Trace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TraceViewModel.SelectedRow))
                OnPropertyChanged(nameof(CanOpenOriginalSource));
        };
        Signals = new SignalsViewModel();
        // The Signals playback cursor is the canonical offline time while
        // that workspace is active. Keep plot crosshair and watch values in
        // sync with scrubbing/replay instead of showing a stale Trace selection.
        Signals.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SignalsViewModel.PlotWindowEndNanoseconds) &&
                SelectedNavIndex == 3 && Signals.PlotWindowEndNanoseconds >= 0)
                PlotCursorNanoseconds = Signals.PlotWindowEndNanoseconds;
        };
        Matrix = new MatrixViewModel();
        ByteMatrix = new ByteMatrixViewModel();
        Mapping = new MappingViewModel();
        NextSteps = new NextStepsViewModel(RunNextStepAction, Notice, BuildNextStepsContext);
        Uds = new UdsAnalysisViewModel();
        Insight = new DiagnosticInsightViewModel(text => StatusText = text)
        {
            TraceNameProvider = () => CurrentTracePhysicalPath
        };
        Insight.FrameRequested += (_, frameIndex) =>
        {
            if (IsDiagnosticSourceCurrent())
                OpenTraceFrame(frameIndex);
            else
                StatusText = "The events belong to a different trace. Wait for the analysis to finish before opening frames.";
        };
        Insight.TimeRequested += (_, time) => PlotCursorNanoseconds = time;
        Insight.SettingsRequested += (_, _) => VehicleEventSettingsRequested?.Invoke(this, EventArgs.Empty);
        CatalogExplorer = new DiagnosticCatalogExplorerViewModel();
        CycleTiming = new DbcCycleTimingViewModel();
        StateTransitions = new SignalStateTransitionsViewModel();
        NetworkMatrix = new DbcNetworkMatrixViewModel();
        Triggers = new SignalTriggerViewModel();
        Sequences = new SignalTriggerSequenceViewModel();
        Sequences.FrameRequested += (_, frameIndex) =>
        {
            SelectedNavIndex = 1;
            Trace.JumpToFrameIndex(frameIndex);
        };
        DbcValues.FrameRequested += (_, frameIndex) =>
        {
            SelectedNavIndex = 1;
            Trace.JumpToFrameIndex(frameIndex);
        };
        Triggers.FrameRequested += (_, frameIndex) =>
        {
            SelectedNavIndex = 1;
            Trace.JumpToFrameIndex(frameIndex);
        };
        NetworkMatrix.InspectDbcRequested += (_, selected) =>
        {
            // A DBC-definition row is not proof of the physical sender. Only
            // navigate to a uniquely loaded declaration with the same wire
            // identity and message name. Never guess an ECU from CAN ID alone.
            var matched = _databases.Where(db => db.Name == selected.Database)
                .SelectMany(db => db.AllMessageDefinitions)
                .Where(message => message.Identifier == selected.Identifier &&
                    message.IsExtended == selected.IsExtended &&
                    message.Name == selected.Message).ToArray();
            if (matched.Length != 1)
            {
                StatusText = "Cannot open an ambiguous or missing DBC network definition.";
                return;
            }
            DbcCatalogSearchText = string.Empty;
            SelectedDbcDatabase = DbcDatabases.SingleOrDefault(db =>
                db.Name == selected.Database);
            if (SelectedDbcDatabase is null)
            {
                StatusText = "DBC network source is no longer loaded.";
                return;
            }
            RebuildDbcMessageRows(); // bypass deferred catalog search refresh
            var idText = selected.Identifier.ToString(selected.IsExtended ? "X8" : "X3",
                System.Globalization.CultureInfo.InvariantCulture) +
                (selected.IsExtended ? "x" : string.Empty);
            var matches = DbcMessages.Where(message => message.Database == selected.Database &&
                message.Identifier == idText && message.Name == selected.Message).ToArray();
            if (matches.Length != 1)
            {
                StatusText = "DBC message selection is ambiguous; source data was not changed.";
                return;
            }
            SelectedDbcMessage = matches[0];
            SelectedNavIndex = 2;
            StatusText = $"Inspecting the declared network message {selected.Message}. " +
                "Observed CAN frames do not independently prove ECU identity.";
        };
        StateTransitions.FrameRequested += (_, index) => { SelectedNavIndex = 1; Trace.JumpToFrameIndex(index); };
        Investigation = new InvestigationViewModel(
            Trace, Uds, () => SelectedNavIndex == InvestigationNavIndex,
            new InvestigationLayoutStore(Path.Combine(AppStorage.ConfigDirectory, "investigation-layouts.json")));
        CycleTiming.FrameRequested += (_, frameIndex) =>
        {
            SelectedNavIndex = 1;
            Trace.JumpToFrameIndex(frameIndex);
        };

        Matrix.PlotRequested += (_, timeline) =>
        {
            // The matrix row already identifies a real logger. A plot
            // launched from it must be visible even when Signals last
            // displayed a different physical recording.
            if (timeline.OriginalSourceIndex >= 0 &&
                Signals.HasMultipleLoggers)
                Signals.SelectedLoggerIndex = timeline.OriginalSourceIndex;
            Signals.Plot(timeline);
            SelectedNavIndex = 3;
        };
        Matrix.FrameRequested += (_, frameIndex) =>
        {
            SelectedNavIndex = 1;
            Trace.JumpToFrameIndex(frameIndex);
        };

        // Feed CDD/ODX DID names into the trace grid's UDS interpretation, so a diagnostic
        // response frame reads "DID 0xF190 (VIN)" instead of just the raw identifier.
        Mapping.CatalogsChanged += async (_, _) =>
        {
            try
            {
                Trace.SetCatalogInterpreter(Mapping.Catalogs.Count > 0
                    ? new RbgCanInsight.Diagnostics.CatalogUdsInterpreter(Mapping.Catalogs) : null);
                Trace.SetDidNameResolver(Mapping.ResolveDidName);
                CatalogExplorer.SetCatalogs(Mapping.Catalogs);
                await ApplyAnalysisInvalidationAsync(RbgCanInsight.Analysis.Insight.AnalysisSettingsSection.Catalogs);
            }
            catch (Exception exception)
            {
                StatusText = StatusFormat.Failure("Refreshing diagnostic catalogs", exception);
                FileLog.Error("CatalogsChanged", exception);
            }
        };
        Insight.MaskIdentityChanged += async (_, _) =>
            await ApplyAnalysisInvalidationAsync(RbgCanInsight.Analysis.Insight.AnalysisSettingsSection.Redaction);
        Uds.TraceFrameRequested += (_, frameIndex) =>
        {
            if (IsDiagnosticSourceCurrent())
                OpenTraceFrame(frameIndex);
            else
                StatusText = "Diagnostic source belongs to a different trace. Refresh UDS analysis to navigate original CAN frames.";
        };
        Uds.TraceSourceSpanRequested += (_, source) =>
        {
            if (!IsDiagnosticSourceCurrent())
            {
                StatusText = "Diagnostic source belongs to a different trace. Refresh UDS analysis before opening the original bytes.";
                return;
            }
            SelectedNavIndex = 1;
            if (!Trace.JumpToSourceByteSpan(source))
                StatusText = "The verified DID source byte range is no longer available in the current Trace view.";
        };

        LoadRecentFiles();
    }



    public TraceViewModel Trace { get; }
    public SignalsViewModel Signals { get; }
    public MatrixViewModel Matrix { get; }
    public ByteMatrixViewModel ByteMatrix { get; }
    public MappingViewModel Mapping { get; }

    /// <summary>Dismissible "Next steps" panel shown after a trace is opened.</summary>
    public NextStepsViewModel NextSteps { get; }

    /// <summary>The "Events &amp; Diagnostics" workspace (event timeline, DTC stories, identity, flash/security/state,
    /// conformance report).</summary>
    public DiagnosticInsightViewModel Insight { get; }

    /// <summary>Raised when the vehicle event settings dialog is requested; the window owns the dialog.</summary>
    public event EventHandler? VehicleEventSettingsRequested;

    private IReadOnlyList<DiagnosticConversation> _insightConversations = [];
    private DoipDiagnosticsResult _doipDiagnostics = DoipDiagnosticsResult.Empty;
    // The converted DoIP messages and the load window are kept, so a catalog change re-reads the DoIP rows
    // instead of dropping them from the conversation list.
    private IReadOnlyList<IsoTpMessage> _doipMessages = [];
    private (long From, long To)? _doipWindow;
    private TraceLoadWindow? _pendingLoadWindow;
    private PartialLoadInfo? _partialLoad;
    /// <summary>Banner text of a windowed load ("Partial load: only the window ... was loaded"); empty for a full load.</summary>
    public string PartialLoadBanner => _partialLoad?.BannerText ?? string.Empty;
    public bool HasPartialLoad => _partialLoad is not null;
    /// <summary>"Ethernet / DoIP" when the loaded capture carries UDS over DoIP, else empty.</summary>
    public string DoipSourceLabel => _doipDiagnostics.Conversations.Count > 0 ? _doipDiagnostics.SourceLabel : string.Empty;
    private IReadOnlyList<DiagnosticTransaction> _insightTransactions = [];

    /// <summary>Raised when the Next steps panel asks for the Export for AI file dialog (owned by the window).</summary>
    public event EventHandler? ExportForAiRequested;

    private object? _nextStepsFramesRef;






    private string? _lastComparePath;
    private System.Threading.CancellationTokenSource? _alignmentDebounce;


    public UdsAnalysisViewModel Uds { get; }
    public DiagnosticCatalogExplorerViewModel CatalogExplorer { get; }
    public DbcCycleTimingViewModel CycleTiming { get; }
    public SignalStateTransitionsViewModel StateTransitions { get; }
    public DbcNetworkMatrixViewModel NetworkMatrix { get; }
    public SignalTriggerViewModel Triggers { get; }
    public SignalTriggerSequenceViewModel Sequences { get; }

    /// <summary>Workspace index of the synchronized-pane Investigation view.</summary>
    public const int InvestigationNavIndex = NavigationProfile.InvestigationNavIndex;
    /// <summary>Dedicated guided workspace; previous navigation indices are
    /// preserved for saved sessions, presets and UI test compatibility.</summary>
    public const int DataStudioNavIndex = NavigationProfile.DataStudioNavIndex;

    public InvestigationViewModel Investigation { get; }

    public RelayCommand BrowseDiagnosticCatalogCommand =>
        _browseDiagnosticCatalogCommand ??= new RelayCommand(() =>
        {
            Uds.SelectedViewIndex = 12;
            SelectedNavIndex = 8;
        });

    /// <summary>Reverse link from an analyst-selected mapping row to the
    /// exact loaded DID definition. Do not infer a matching ECU by DID alone.</summary>
    public RelayCommand BrowseSelectedMappingDidCommand =>
        _browseSelectedMappingDidCommand ??= new RelayCommand(() =>
        {
            if (Mapping.SelectedRow is not { } selected)
            {
                StatusText = "Select a DID mapping row before opening its diagnostic description.";
                return;
            }
            var did = selected.Did;
            var focus = new DiagnosticDiffNavigationTarget(
                "DID", $"0x{did.Did:X4}", did.Ecu, did.SourceFile);
            if (!CatalogExplorer.TryFocus(focus))
            {
                StatusText = $"DID 0x{did.Did:X4} / ECU {did.Ecu} cannot be uniquely " +
                    "identified in the currently loaded descriptions. Review source variants.";
                return;
            }
            Uds.SelectedViewIndex = 12;
            SelectedNavIndex = 8;
            StatusText = $"Browsing source-backed DID 0x{did.Did:X4} / ECU " +
                $"{did.Ecu}. Original diagnostic fields and Engineering PARs remain unmodified.";
        });

    /// <summary>Go from a source-backed DID definition to RECORDED positive
    /// UDS samples, without treating matching DID numbers as proof of ECU
    /// or variant identity. All observed endpoint groups remain visible.</summary>
    public RelayCommand ShowSelectedDiagnosticDidSamplesCommand =>
        _showSelectedDiagnosticDidSamplesCommand ??= new RelayCommand(() =>
            ShowSelectedDiagnosticDidSamples());


    public RelayCommand MapSelectedDiagnosticDidCommand =>
        _mapSelectedDiagnosticDidCommand ??= new RelayCommand(() =>
        {
            if (CatalogExplorer.SelectedDefinition is not { Did: { } did } selected)
            {
                StatusText = "Select a diagnostic DID definition before opening CAN correlation.";
                return;
            }
            if (!Mapping.TryFocusDid(did, selected.Ecu, selected.SourceFile))
            {
                StatusText = $"DID 0x{did:X4} / ECU {selected.Ecu} does not resolve " +
                    "to one unique source definition in the mapping workspace. " +
                    "Reload the exact diagnostic description or review competing variants.";
                return;
            }
            SelectedNavIndex = 7;
            StatusText = $"Focused DID 0x{did:X4} / ECU {selected.Ecu} from " +
                $"{Path.GetFileName(selected.SourceFile)}. Candidate confidence " +
                "does not verify CAN signal identity.";
        });

    public ObservableCollection<RecentFile> RecentFiles { get; } = [];
    public ObservableCollection<TraceWorkspaceEntry> TraceWorkspaceEntries { get; } = [];

    /// <summary>The loaded sources as listed on the Dashboard (one row per file or session, no aggregate row).</summary>
    public ObservableCollection<TraceSourceListItem> DashboardSources { get; } = [];
    public bool HasDashboardSources => DashboardSources.Count > 0;
    /// <summary>Notebook-like named Trace query tabs. Other analysis views
    /// continue using the combined source until explicitly scoped.</summary>
    public TraceNotebookWorkspace Notebook { get; }
    public DataStudioViewModel DataStudio { get; }
    public IReadOnlyList<string> TraceWorkspacePaths => _traceWorkspacePaths.ToArray();
    public TraceMergeMode TraceWorkspaceMergeMode => _traceWorkspaceMode;
    public bool HasTraceWorkspace => _traceWorkspacePaths.Count > 0;
    public bool HasMultipleTraceSources => _traceWorkspacePaths.Count > 1;
    public bool CanCompareTraceSources => _traceSourceIndex is { SourceCount: > 1 };
    public bool CanFocusTraceSource => _traceSourceIndex is { SourceCount: > 1 };
    public bool CanOpenOriginalSource => _traceSourceIndex is not null && Trace.SelectedRow is not null;
    public string TraceWorkspaceSummary => _traceWorkspacePaths.Count switch
    {
        0 => "Open files · no trace loaded",
        1 => "Open files · 1 trace",
        _ => $"Open files · {_traceWorkspacePaths.Count} traces · {_traceWorkspaceMode}" +
             (_activeTraceWorkspacePath is null ? " · combined view" : " · one-file view")
    };
    public ObservableCollection<string> DatabaseSummaries { get; } = [];
    public ObservableCollection<DbcDatabaseRowViewModel> DbcDatabases { get; } = [];

    /// <summary>Comparison of independent diagnostic description files.
    /// Results are read-only and never replace active UDS/DBC decoder inputs.</summary>
    public IReadOnlyList<DiagnosticDefinitionDiffRow> DiagnosticComparisonRows { get; private set; } = [];
    public IReadOnlyList<string> DiagnosticComparisonEcuChoices { get; private set; } = ["All ECUs"];
    public IReadOnlyList<string> DiagnosticComparisonScopeChoices { get; private set; } = ["All types"];

    public string DiagnosticComparisonSearchText
    {
        get => _diagnosticComparisonSearchText;
        set
        {
            if (SetProperty(ref _diagnosticComparisonSearchText, value ?? string.Empty))
                RefreshDiagnosticComparisonRows();
        }
    }

    public string SelectedDiagnosticComparisonEcu
    {
        get => _selectedDiagnosticComparisonEcu;
        set
        {
            if (SetProperty(ref _selectedDiagnosticComparisonEcu, value ?? "All ECUs"))
                RefreshDiagnosticComparisonRows();
        }
    }

    public string SelectedDiagnosticComparisonScope
    {
        get => _selectedDiagnosticComparisonScope;
        set
        {
            if (SetProperty(ref _selectedDiagnosticComparisonScope, value ?? "All types"))
                RefreshDiagnosticComparisonRows();
        }
    }
    public string DiagnosticComparisonVisibleSummary =>
        _diagnosticDefinitionComparison is null ? "No comparison loaded." :
        $"{DiagnosticComparisonRows.Count:N0} of {_diagnosticDefinitionComparison.Rows.Count:N0} definitions visible · " +
        "Export always includes every original row.";
    public DiagnosticDefinitionDiffRow? SelectedDiagnosticDiffRow
    {
        get => _selectedDiagnosticDiffRow;
        set
        {
            if (SetProperty(ref _selectedDiagnosticDiffRow, value))
                OnPropertyChanged(nameof(HasSelectedDiagnosticDiff));
        }
    }
    public bool HasSelectedDiagnosticDiff => SelectedDiagnosticDiffRow is not null;
    public bool HasDiagnosticComparison => _diagnosticDefinitionComparison is not null;
    public string DiagnosticComparisonSummary => _diagnosticDefinitionComparison?.Summary ??
        "Choose baseline and current diagnostic descriptions to compare.";
    public bool DiagnosticComparisonChangesOnly
    {
        get => _diagnosticComparisonChangesOnly;
        set
        {
            if (SetProperty(ref _diagnosticComparisonChangesOnly, value))
                RefreshDiagnosticComparisonRows();
        }
    }

    public IReadOnlyList<DbcDefinitionDiffRow> DbcComparisonRows { get; private set; } = [];
    public DbcDefinitionDiffRow? SelectedDbcComparisonDiffRow
    {
        get => _selectedDbcComparisonDiffRow;
        set
        {
            if (SetProperty(ref _selectedDbcComparisonDiffRow, value))
                OnPropertyChanged(nameof(HasSelectedDbcComparisonDiff));
        }
    }
    public bool HasSelectedDbcComparisonDiff => SelectedDbcComparisonDiffRow is not null;
    /// <summary>Default to actionable differences on large DBC catalogs;
    /// exports always include the full comparison regardless of this view filter.</summary>
    public bool DbcComparisonChangesOnly
    {
        get => _dbcComparisonChangesOnly;
        set
        {
            if (SetProperty(ref _dbcComparisonChangesOnly, value))
                RefreshDbcComparisonRows();
        }
    }
    public bool HasDbcComparison => _dbcDefinitionComparison is not null;
    public string DbcComparisonSummary => _dbcDefinitionComparison?.Summary ??
        "Choose baseline and current DBC files to compare their definitions.";

    public ObservableCollection<UnmatchedIdentifierRow> UnmatchedIdentifiers { get; } = [];
    public ObservableCollection<DbcMessageCatalogRow> DbcMessages { get; } = [];
    public ObservableCollection<DbcSignalCatalogRow> DbcSignals { get; } = [];
    public ObservableCollection<StatisticsRowViewModel> StatisticsRows { get; } = [];
    public ObservableCollection<TraceHealthRowViewModel> TraceHealthRows { get; } = [];
    public ObservableCollection<ChannelBusLoadRowViewModel> BusLoadRows { get; } = [];
    private readonly Dictionary<int, double> _channelBitrateKbps = [];
    public ObservableCollection<PresetLibraryRowViewModel> PresetLibraryEntries { get; } = [];
    public bool HasPresetLibraryEntries => PresetLibraryEntries.Count > 0;
    public ObservableCollection<WatchSignalRow> WatchSignals { get; } = [];
    public ObservableCollection<CompareTraceRow> CompareTraceRows { get; } = [];
    public ObservableCollection<CompareSignalRow> CompareSignalRows { get; } = [];
    public ObservableCollection<RegressionFinding> RegressionRows { get; } = [];
    private DiagnosticInsightSnapshot _diagnosticSnapshot = DiagnosticInsightSnapshot.Empty;
    private string _regressionSummary = "Compare a trace to list differences in identifiers, timing, signal status and diagnostics.";
    public string RegressionSummary
    {
        get => _regressionSummary;
        private set => SetProperty(ref _regressionSummary, value);
    }
    private CompareSignalRow? _selectedCompareSignalRow;
    public CompareSignalRow? SelectedCompareSignalRow
    {
        get => _selectedCompareSignalRow;
        set => SetProperty(ref _selectedCompareSignalRow, value);
    }

    private List<StatisticsRowViewModel> _allStatisticsRows = [];
    private List<StatisticsRowViewModel> _combinedStatisticsRows = [];
    private string _compareSummary = "Load a second trace to compare frame counts and rates per ID.";

    public StatisticsRowViewModel? SelectedStatisticsRow
    {
        get => _selectedStatisticsRow;
        set => SetProperty(ref _selectedStatisticsRow, value);
    }

    /// <summary>Master-detail selection: the selected DBC scopes the message table.</summary>
    public DbcSignalInspectorViewModel DbcInspector { get; } = new();
    public DbcSignalEditorViewModel DbcEditor { get; } = new();
    public DbcValueExplorerViewModel DbcValues { get; } = new();

    /// <summary>Selecting a DBC signal is equivalent to opening its CANdb-style
    /// definition: physical bit map, byte order, scaling and symbolic raw meanings.</summary>
    public DbcSignalCatalogRow? SelectedDbcSignal
    {
        get => _selectedDbcSignal;
        set
        {
            if (SetProperty(ref _selectedDbcSignal, value))
                RefreshDbcInspector();
        }
    }

    public RelayCommand PlotSelectedDbcSignalCommand =>
        _plotSelectedDbcSignalCommand ??= new RelayCommand(() =>
        {
            if (_selectedDbcSignal is not { } selected) return;
            var idText = selected.Identifier.TrimEnd('x', 'X');
            if (!uint.TryParse(idText, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out var wireId))
            {
                StatusText = "Selected DBC signal has an invalid CAN identifier.";
                return;
            }
            var series = Signals.EnsurePlotted(selected.Message, selected.Signal,
                channel: DbcInspector.SelectedPhysicalChannel, databaseName: selected.Database,
                identifier: wireId, isExtended: selected.Identifier.EndsWith("x", StringComparison.OrdinalIgnoreCase));
            if (series is null)
            {
                StatusText = "Select one source CAN channel in the DBC inspector if this signal appears on multiple buses, or load a trace/DBC first.";
                return;
            }
            SelectedNavIndex = 3;
        });

    private RelayCommand? _showRelatedDidsCommand;
    private RelayCommand? _showCorrelatedSignalInDbcCommand;
    private RelayCommand? _showDidSampleCorrelationsCommand;
    private RelayCommand? _showSelectedTraceFrameCorrelationsCommand;

    /// <summary>Raw trace frame → source-paired UDS/CAN evidence. A single
    /// recorded frame may participate in more than one correlation, so
    /// navigate to the shortlist and never assert a proven identity.</summary>
    public RelayCommand ShowSelectedTraceFrameCorrelationsCommand =>
        _showSelectedTraceFrameCorrelationsCommand ??= new RelayCommand(() =>
        {
            if (Trace.SelectedRow is not { FrameIndex: >= 0 } selected)
            {
                StatusText = "Select a recorded Trace frame before inspecting UDS↔CAN pairs.";
                return;
            }

            var frameIndex = selected.FrameIndex;
            var matches = Uds.CorrelationRows.Where(result =>
                result.HasSourcePairs && result.Points.Any(point =>
                    point.SignalFrameIndex == frameIndex ||
                    point.DidFrameIndex == frameIndex ||
                    point.DidResponseFrameIndices?.Contains(frameIndex) == true))
                .OrderByDescending(result => result.Confidence).ToArray();
            if (matches.Length == 0)
            {
                StatusText = $"Frame #{frameIndex + 1:N0} is not present in any " +
                    "source-paired UDS↔CAN hypothesis from this analysis. " +
                    "This does not imply the frame or its signal is invalid.";
                return;
            }

            var best = matches[0];
            if (!Uds.RevealCorrelation(best))
            {
                StatusText = "Source correlation is no longer in the active analysis. Refresh the loaded trace.";
                return;
            }
            var matchedPairIndex = CorrelationEvidenceNavigator.FindPairForFrame(
                best.Points, frameIndex);
            if (matchedPairIndex >= 0)
                Uds.SelectedCorrelationPairIndex = matchedPairIndex;
            Uds.SelectedViewIndex = 6;
            SelectedNavIndex = 8;
            StatusText = $"Frame #{frameIndex + 1:N0} appears in {matches.Length:N0} " +
                "recorded UDS↔CAN candidate(s). Inspect each DID/CAN source pair; " +
                "statistical association does not verify ECU signal identity.";
        });

    /// <summary>Recorded UDS DID field → correlated observed CAN sources.
    /// A DID number alone is not enough: preserve the decoded field and
    /// reconstructed endpoint label and require actual paired source frames.
    /// Show the shortlist, never claim the highest-scoring signal is proven.</summary>
    public RelayCommand ShowDidSampleCorrelationsCommand =>
        _showDidSampleCorrelationsCommand ??= new RelayCommand(() =>
        {
            if (Uds.SelectedDidSample is not { } sample)
            {
                StatusText = "Select a recorded DID field first.";
                return;
            }

            if (string.IsNullOrWhiteSpace(sample.Ecu) ||
                string.IsNullOrWhiteSpace(sample.Field))
            {
                StatusText = "This DID sample has no unambiguous endpoint/field context. " +
                    "Review its raw UDS response before comparing CAN signals.";
                return;
            }

            var matches = Uds.CorrelationRows.Where(result =>
                result.HasSourcePairs &&
                result.Candidate.Did.Did == sample.Did &&
                string.Equals(result.Candidate.Did.Ecu, sample.Ecu, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(result.ObservedField, sample.Field, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(result => result.Confidence).ToArray();
            if (matches.Length == 0)
            {
                StatusText = $"No source-paired CAN correlation for DID 0x{sample.Did:X4} / " +
                    $"{sample.Ecu} / {sample.Field}. This does not mean the signal is absent; " +
                    "inspect ISO-TP quality, loaded DBC and independent sample counts.";
                return;
            }

            var best = matches[0];
            if (!Uds.RevealCorrelation(best))
            {
                StatusText = "Selected DID correlation is no longer in the active analysis.";
                return;
            }
            // Focus the last exact response frame belonging to THIS selected
            // recorded DID field instead of arbitrarily opening pair #1.
            var frames = sample.Samples.Where(observation => observation.FrameIndex >= 0)
                .Select(observation => observation.FrameIndex).ToHashSet();
            var matchedPairIndex = CorrelationEvidenceNavigator.FindLastDidPair(
                best.Points, frames);
            if (matchedPairIndex >= 0)
                Uds.SelectedCorrelationPairIndex = matchedPairIndex;
            Uds.SelectedViewIndex = 6;
            SelectedNavIndex = 8;
            StatusText = $"{matches.Length:N0} source-paired CAN candidate(s) for " +
                $"DID 0x{sample.Did:X4} / {sample.Ecu} / {sample.Field}. " +
                "Review every paired frame before accepting an identity.";
        });



    /// <summary>DBC signal → UDS correlations, preserving the physical CAN
    /// source. Never auto-select a winning bus among several matching buses.</summary>
    public RelayCommand ShowRelatedDidsCommand =>
        _showRelatedDidsCommand ??= new RelayCommand(() =>
        {
            if (_selectedDbcSignal is not { } selected)
            {
                StatusText = "Select a DBC signal first.";
                return;
            }

            var related = RelatedDidCorrelations(selected);
            if (related.Count == 0)
            {
                StatusText = $"No source-paired UDS↔CAN evidence for {selected.Database} / " +
                             $"{selected.Message}.{selected.Signal} on the selected CAN bus. " +
                             "This is not evidence that the ECU lacks a DID.";
                return;
            }

            var channels = related.Select(row => row.SignalChannel).Distinct().ToArray();
            if (channels.Length > 1 && DbcInspector.SelectedPhysicalChannel is null)
            {
                StatusText = $"Observed UDS↔CAN pairs span {channels.Length} CAN interfaces. " +
                    "Select the physical CAN channel in DBC → Recorded evidence first. " +
                    "No correlation source was guessed.";
                return;
            }

            if (!Uds.RevealCorrelation(related[0]))
            {
                StatusText = "Related DID correlation is no longer present in this trace analysis.";
                return;
            }
            SelectedNavIndex = 8;
            StatusText = $"{related.Count:N0} statistical DID candidate(s) for " +
                $"{selected.Database} / CAN {related[0].SignalChannel + 1} / " +
                $"{selected.Message}.{selected.Signal}: " +
                string.Join(", ", related.Take(8).Select(row => row.DidText)) +
                ". Source-frame pairs are inspectable; no automatic identity confirmation.";
        });

    /// <summary>UDS correlation → exact loaded DBC declaration. A DBC with
    /// the same visible signal name on another database is NOT interchangeable.
    /// A hidden catalog filter is cleared intentionally for navigation.</summary>
    public RelayCommand ShowCorrelatedSignalInDbcCommand =>
        _showCorrelatedSignalInDbcCommand ??= new RelayCommand(() =>
        {
            if (Uds.SelectedCorrelation is not { } correlation)
            {
                StatusText = "Select a UDS↔CAN correlation first.";
                return;
            }
            if (!correlation.HasSourcePairs)
            {
                StatusText = "This candidate has no paired, channel-identified CAN observations. " +
                    "Open its declared DBC source separately; a metadata match is not a recorded correlation.";
                return;
            }

            var sourceDatabases = _databases.Where(database =>
                string.Equals(database.Name, correlation.Candidate.Database,
                    StringComparison.OrdinalIgnoreCase)).ToArray();
            var displayDatabases = DbcDatabases.Where(database =>
                string.Equals(database.Name, correlation.Candidate.Database,
                    StringComparison.OrdinalIgnoreCase)).ToArray();
            if (sourceDatabases.Length != 1 || displayDatabases.Length != 1)
            {
                StatusText = $"Source DBC '{correlation.Candidate.Database}' is missing or ambiguous. " +
                    "Do not navigate by an identically named signal in another database.";
                return;
            }

            // The correlation was built using these actual immutable parsed
            // definitions. Refuse a stale source if DBC editing/reloading
            // has replaced them, even if names and numeric IDs still match.
            var sourceMatches = sourceDatabases[0].AllMessageDefinitions.Where(message =>
                ReferenceEquals(message, correlation.Candidate.Message) &&
                message.Signals.Count(signal => ReferenceEquals(signal,
                    correlation.Candidate.Signal)) == 1).ToArray();
            if (sourceMatches.Length != 1)
            {
                StatusText = "The correlation refers to a DBC snapshot that is no longer loaded. " +
                    "Rebuild the offline UDS↔CAN analysis before following this link.";
                return;
            }

            DbcCatalogSearchText = string.Empty;
            // Clearing a debounced search during an explicit source jump can
            // leave a scheduled callback that rebuilds the catalog AFTER
            // selecting the target. Cancel it before changing scope.
            _dbcSearchDebounce.Cancel();
            DbcObservedOnly = false;
            SelectedDbcDatabase = displayDatabases[0];
            SelectedDbcMessage = null;
            RebuildDbcMessageRows();

            var sourceMessage = sourceMatches[0];
            var selectedMessages = DbcMessages.Where(row =>
                string.Equals(row.Database, correlation.Candidate.Database, StringComparison.OrdinalIgnoreCase) &&
                row.Identifier == DbcIdentifierText(sourceMessage) &&
                row.Name == sourceMessage.Name).ToArray();
            if (selectedMessages.Length != 1)
            {
                StatusText = "Cannot uniquely display the source DBC message. " +
                    "Check competing definitions and the active catalog filters.";
                return;
            }

            SelectedDbcMessage = selectedMessages[0];
            var selectedSignals = DbcSignals.Where(row =>
                CorrelationSourceIdentity.MatchesDefinition(correlation,
                    row.Database, sourceMessage.Identifier, sourceMessage.IsExtended,
                    row.Message, row.Signal) &&
                row.Identifier == DbcIdentifierText(sourceMessage)).ToArray();
            if (selectedSignals.Length != 1)
            {
                StatusText = "Cannot uniquely locate this DBC signal in the source message.";
                return;
            }

            SelectedDbcSignal = selectedSignals[0];
            if (correlation.SignalChannel >= 0)
            {
                // Inspect the actual CAN frame used for the selected fit,
                // not the latest unrelated frame on an equally named bus.
                var preferred = Uds.SelectedCorrelationPoint;
                var paired = preferred is not null &&
                    preferred.SignalFrameIndex >= 0 &&
                    preferred.SignalFrameIndex < _framesSnapshot.Count &&
                    _framesSnapshot[preferred.SignalFrameIndex].Channel == correlation.SignalChannel
                        ? preferred
                        : correlation.Points.FirstOrDefault(point =>
                            point.SignalFrameIndex >= 0 &&
                            point.SignalFrameIndex < _framesSnapshot.Count &&
                            _framesSnapshot[point.SignalFrameIndex].Channel == correlation.SignalChannel);
                if (paired is not null)
                    DbcInspector.PinSourceFrame(paired.SignalFrameIndex);
                if (!DbcInspector.TrySelectObservedChannel(correlation.SignalChannel))
                {
                    StatusText = "DBC definition opened, but the original correlation CAN " +
                        "channel is no longer present in the decoded trace. Reload the source evidence.";
                    SelectedNavIndex = 2;
                    return;
                }
            }

            SelectedNavIndex = 2;
            StatusText = $"Opened the exact source DBC '{correlation.Candidate.Database}' / " +
                $"{correlation.SignalText}" +
                (correlation.SignalChannel >= 0 ? $" / CAN {correlation.SignalChannel + 1}" : "") +
                $" for DID {correlation.DidText}. Statistical agreement is not a confirmed mapping.";
        });
    public RelayCommand OpenSelectedDbcSignalFrameCommand =>
        _openSelectedDbcSignalFrameCommand ??= new RelayCommand(() =>
        {
            if (DbcInspector.SourceFrameIndex < 0)
            {
                StatusText = "Select a CAN channel with decoded samples in the DBC inspector first.";
                return;
            }
            SelectedNavIndex = 1;
            Trace.JumpToFrameIndex(DbcInspector.SourceFrameIndex);
        });


    public DbcDatabaseRowViewModel? SelectedDbcDatabase
    {
        get => _selectedDbcDatabase;
        set
        {
            if (SetProperty(ref _selectedDbcDatabase, value))
            {
                _selectedDbcMessage = null;
                OnPropertyChanged(nameof(SelectedDbcMessage));
                RebuildDbcMessageRows();
                RebuildDbcSignalRows();
                OnPropertyChanged(nameof(DbcDetailScopeText));
            }
        }
    }

    /// <summary>Master-detail selection: the selected message scopes the signal table.</summary>
    public DbcMessageCatalogRow? SelectedDbcMessage
    {
        get => _selectedDbcMessage;
        set
        {
            if (SetProperty(ref _selectedDbcMessage, value))
            {
                RebuildDbcSignalRows();
                OnPropertyChanged(nameof(DbcDetailScopeText));
            }
        }
    }

    public string DbcDetailScopeText => _selectedDbcMessage is { } message
        ? $"Signals of {message.Name}"
        : _selectedDbcDatabase is { } database
            ? $"Signals of {database.FileName}"
            : "All signals";

    public string StatisticsSearchText
    {
        get => _statisticsSearchText;
        set
        {
            if (SetProperty(ref _statisticsSearchText, value))
            {
                RefreshStatisticsRows();
            }
        }
    }

    public IReadOnlyList<string> StatisticsScopeChoices { get; } = ["Combined", "Per logger"];

    public string StatisticsScope
    {
        get => _statisticsScope;
        set
        {
            var normalized = value == "Per logger" && CanShowPerLoggerStatistics
                ? "Per logger" : "Combined";
            if (!SetProperty(ref _statisticsScope, normalized)) return;
            OnPropertyChanged(nameof(StatisticsSummary));
            if (_statisticsScope == "Per logger")
            {
                _ = LoadSourceStatisticsAsync();
            }
            else
            {
                _sourceStatisticsGeneration++;
                CancelSourceStatistics();
                IsSourceStatisticsLoading = false;
                RefreshStatisticsRows();
            }
        }
    }

    public bool CanShowPerLoggerStatistics => _traceSourceIndex is { SourceCount: > 1 };

    private bool IsSourceStatisticsLoading
    {
        get => _isSourceStatisticsLoading;
        set
        {
            if (SetProperty(ref _isSourceStatisticsLoading, value))
                OnPropertyChanged(nameof(StatisticsSummary));
        }
    }

    public string StatisticsSummary => _statisticsScope == "Per logger"
        ? IsSourceStatisticsLoading
            ? "Computing independent timing per logger…"
            : _sourceStatisticsRows is null
                ? "Per-logger timing is available for multi-trace sessions."
                : $"{_sourceStatisticsRows.Count:N0} logger/bus/ID rows · periods use each logger’s own timestamps"
        : _statistics.Count == 0
            ? "Load a trace to compute per-ID statistics."
            : $"{_statistics.Count:N0} combined bus/ID rows · period, rate and payload length per identifier";

    /// <summary>First frame timestamp, for positioning incidents on the trace health timeline.</summary>
    public long TraceHealthTimelineStartNanoseconds => _frames.Count == 0 ? 0 : _frames[0].TimestampNanoseconds;

    /// <summary>Last frame timestamp, for positioning incidents on the trace health timeline.</summary>
    public long TraceHealthTimelineEndNanoseconds => _frames.Count == 0 ? 0 : _frames[^1].TimestampNanoseconds;

    public string TraceHealthSummary
    {
        get
        {
            if (TraceHealthRows.Count == 0)
            {
                return "No timing incidents detected across the trace.";
            }

            var critical = TraceHealthRows.Count(row => row.Severity == "Crit");
            var high = TraceHealthRows.Count(row => row.Severity == "High");
            var missing = TraceHealthRows.Sum(row => row.EstimatedMissingFrames);
            var spanText = _frames.Count == 0
                ? string.Empty
                : $" across {(_frames[^1].TimestampNanoseconds - _frames[0].TimestampNanoseconds) / 1_000_000_000d:F1}s";
            var severityText = critical + high == 0 ? string.Empty : $" · {critical:N0} critical, {high:N0} high severity";
            return $"{TraceHealthRows.Count:N0} timing incident(s){spanText}{severityText} · ~{missing:N0} estimated missing frame(s)";
        }
    }

    public string CompareSummary
    {
        get => _compareSummary;
        private set => SetProperty(ref _compareSummary, value);
    }


    /// <summary>From a selected raw Trace frame, navigate to the exact matching
    /// DBC message and expose its bits, value tables and signals. A single
    /// unambiguous decoder must be active on this physical CAN interface.</summary>
    public RelayCommand InspectSelectedTraceDbcCommand =>
        _inspectSelectedTraceDbcCommand ??= new RelayCommand(() =>
        {
            if (Trace.SelectedRow is not { } selected)
            {
                StatusText = "Select a CAN trace frame first.";
                return;
            }
            var sources = _decoders.Select(decoder =>
            {
                var matches = decoder.TryGetMessage(selected.Frame, out var message);
                return (Decoder: decoder, Message: matches ? message : null);
            }).Where(result => result.Message is not null).ToArray();
            if (sources.Length != 1)
            {
                StatusText = sources.Length == 0
                    ? "No loaded DBC describes this frame on the current CAN channel. Load a matching DBC or check bus assignment."
                    : $"{sources.Length} DBC definitions match this frame. Set the correct CAN channel per DBC in DBC Manager before inspecting.";
                SelectedNavIndex = 2;
                return;
            }

            var source = sources[0];
            SelectedDbcDatabase = DbcDatabases.FirstOrDefault(row =>
                string.Equals(row.Name, source.Decoder.Database.Name, StringComparison.OrdinalIgnoreCase));
            var identifier = source.Message!.Identifier.ToString(source.Message.IsExtended ? "X8" : "X3",
                System.Globalization.CultureInfo.InvariantCulture) +
                (source.Message.IsExtended ? "x" : string.Empty);
            SelectedDbcMessage = DbcMessages.FirstOrDefault(row =>
                row.Database == source.Decoder.Database.Name &&
                row.Identifier == identifier && row.Name == source.Message.Name);
            SelectedDbcSignal = DbcSignals.FirstOrDefault();
            DbcInspector.PinSourceFrame(selected.FrameIndex);
            SelectedNavIndex = 2;
            StatusText = $"DBC: {source.Decoder.Database.Name} / {source.Message.Name} · CAN {selected.Frame.Channel + 1}. Inspect the recorded 0/1 bit values and choose any signal.";
        });

    /// <summary>Trace → UDS investigation with the matched ISO-TP request, response,
    /// quality, decoded fields and raw source-frame links already selected.</summary>
    public RelayCommand InspectSelectedTraceUdsCommand =>
        _inspectSelectedTraceUdsCommand ??= new RelayCommand(() =>
        {
            if (Trace.SelectedRow is not { } selected)
            {
                StatusText = "Select a frame in Trace first.";
                return;
            }
            if (!Uds.SelectTransactionContainingFrame(selected.FrameIndex))
            {
                StatusText = "No reconstructed UDS transaction includes this frame. Try the UDS quick filter, or inspect its decoded CAN signals.";
                return;
            }
            SelectedNavIndex = 8;
            StatusText = $"UDS transaction found for raw CAN frame {selected.FrameIndex + 1:N0}. Double-check the endpoint and quality evidence.";
        });

    /// <summary>Go straight to offline UDS problems rather than forcing analysts
    /// to navigate two drop-down filters by hand.</summary>
    public RelayCommand ShowUdsProblemsCommand =>
        _showUdsProblemsCommand ??= new RelayCommand(() =>
        {
            Uds.SelectedViewIndex = 2;
            Uds.SearchText = string.Empty;
            Uds.FilterIndex = 1; // Problems
            SelectedNavIndex = 8;
        });

    /// <summary>Dashboard tasks describe a user goal, not an internal workspace.
    /// Missing prerequisites are explained and the raw capture remains unchanged.</summary>
    public RelayCommand<string> StartInvestigationCommand =>
        _startInvestigationCommand ??= new RelayCommand<string>(goal =>
        {
            if (!IsTraceLoaded)
            {
                SelectedNavIndex = 0;
                StatusText = "First open a recorded CAN trace (BLF, ASC, TRC, CSV or MDF4).";
                return;
            }

            switch (goal?.ToLowerInvariant())
            {
                case "uds":
                    ShowUdsProblemsCommand.Execute(null);
                    break;
                case "changes":
                    Trace.QuickAnalysisCommand.Execute("changes");
                    SelectedNavIndex = 1;
                    break;
                case "unmatched":
                    if (_decoders.Count == 0)
                    {
                        SelectedNavIndex = 2;
                        StatusText = "Load a DBC/ARXML database first. Then select No DBC in the Trace focus bar.";
                        break;
                    }
                    Trace.QuickAnalysisCommand.Execute("unmatched");
                    SelectedNavIndex = 1;
                    break;
                case "signals":
                    if (_timelines.Count == 0)
                    {
                        SelectedNavIndex = 2;
                        StatusText = "Decode a trace with a DBC first; plot and watch controls will appear in Signals.";
                        break;
                    }
                    SelectedNavIndex = 3;
                    break;
                case "mapping":
                    SelectedNavIndex = 7;
                    break;
                default:
                    SelectedNavIndex = 1;
                    break;
            }
        });







    public string AppTitle => "RBG CAN Insight";
    public string AppTagline => "Offline CAN trace analysis studio";
    public string DesignerCredit => "Designed by Paolo Rubagotti";
    public IReadOnlyList<string> ThemeChoices { get; } = ["Dark", "Light", "High Contrast"];

    public int ThemeIndex
    {
        get => _themeIndex;
        set => SetProperty(ref _themeIndex, Math.Clamp(value, 0, ThemeChoices.Count - 1));
    }

    public IReadOnlyList<string> LanguageChoices => Localization.UiText.Languages;
    private int _languageIndex = Common.AppSettingsStore.LoadLanguageIndex();

    /// <summary>Saved at once, used from the next start.</summary>
    public int LanguageIndex
    {
        get => _languageIndex;
        set
        {
            if (!SetProperty(ref _languageIndex, Math.Clamp(value, 0, LanguageChoices.Count - 1))) return;
            Common.AppSettingsStore.SaveLanguageIndex(_languageIndex);
            StatusText = _languageIndex == 1
                ? "Italiano: riavvia RBG CAN Insight per cambiare lingua."
                : "English: restart RBG CAN Insight to change the language.";
        }
    }

    /// <summary>Non-blocking banner shared by every feature that needs to tell the user something.</summary>
    public AppNotice Notice { get; } = new();

    private bool _showAdvancedViews;
    private readonly HashSet<int> _revealedViews = [];
    private int _navAvailabilityVersion;

    /// <summary>Raised whenever the set of visible workspace buttons may have changed.</summary>
    public int NavAvailabilityVersion
    {
        get => _navAvailabilityVersion;
        private set => SetProperty(ref _navAvailabilityVersion, value);
    }

    /// <summary>"Show advanced views" toggle. Off = Essential profile (Dashboard, Trace, Signals, CAN Explorer,
    /// DBC Manager). Turning it off while a hidden view is open moves to CAN Explorer.</summary>
    public bool ShowAdvancedViews
    {
        get => _showAdvancedViews;
        set
        {
            if (!SetProperty(ref _showAdvancedViews, value)) return;
            AppSettingsStore.SaveShowAdvancedViews(value);
            ApplyNavProfileChange();
        }
    }






    private readonly AutoNavigationGuard _autoNavigation = new();

    public int SelectedNavIndex
    {
        get => _selectedNavIndex;
        set
        {
            // Opening a hidden view programmatically (session, preset, saved analysis, shortcut) reveals
            // it silently for this session; the caller decides whether to announce it.
            if (value != _selectedNavIndex && NavigationProfile.IsHidden(value, _showAdvancedViews) &&
                _revealedViews.Add(value))
                NavAvailabilityVersion++;
            if (SetProperty(ref _selectedNavIndex, value))
            {
                _autoNavigation.NoteNavigation();
                // Opening another page drops an old failure/prompt that no longer applies to it.
                ClearStaleStatus(TimeSpan.FromSeconds(2));
                if (value == 3 && Signals.PlotWindowEndNanoseconds >= 0)
                    PlotCursorNanoseconds = Signals.PlotWindowEndNanoseconds;
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public string BusyText
    {
        get => _busyText;
        private set => SetProperty(ref _busyText, value);
    }

    /// <summary>Determinate progress (0-100) for the busy indicator's current phase, or null while
    /// a phase has no meaningful percent (shown as an indeterminate bar instead).</summary>
    public double? BusyProgressPercent
    {
        get => _busyProgressPercent;
        private set => SetProperty(ref _busyProgressPercent, value);
    }

    public string StatusText
    {
        get => _statusText;
        set
        {
            if (!SetProperty(ref _statusText, value))
                return;
            _statusSetUtc = DateTime.UtcNow;
            RestartStatusExpiry();
        }
    }

    private DateTime _statusSetUtc = DateTime.UtcNow;
    private System.Windows.Threading.DispatcherTimer? _statusExpiryTimer;
    private bool _disposed;

    /// <summary>How long a one-off status message stays in the status bar before it is replaced by the neutral summary.</summary>
    public static readonly TimeSpan StatusLifetime = TimeSpan.FromSeconds(20);

    /// <summary>A neutral status for the current state: what is loaded, not the outcome of some earlier action.</summary>
    public string BaselineStatusText => _frames.Count == 0
        ? "Open a CAN trace to start."
        : $"{_frames.Count:N0} frames loaded · {DbcSummary}";





    public string TraceName
    {
        get => _traceName;
        private set => SetProperty(ref _traceName, value);
    }

    public string DbcCatalogSearchText
    {
        get => _dbcCatalogSearchText;
        set
        {
            if (SetProperty(ref _dbcCatalogSearchText, value))
            {
                // Debounced: a burst of keystrokes rebuilds the catalog tables once instead of
                // once per character — matters on a database with thousands of signals. Search
                // only refilters the catalog tables; the database list stays untouched.
                _dbcSearchDebounce.Trigger(() =>
                {
                    RebuildDbcMessageRows();
                    RebuildDbcSignalRows();
                });
            }
        }
    }

    /// <summary>Hide unobserved database definitions in the catalog without
    /// removing them from the loaded DBC or making inferred evidence claims.</summary>
    public bool DbcObservedOnly
    {
        get => _dbcObservedOnly;
        set
        {
            if (SetProperty(ref _dbcObservedOnly, value))
            {
                RebuildDbcMessageRows();
                RebuildDbcSignalRows();
            }
        }
    }

    public bool IsTraceLoaded => _frames.Count > 0 || _doipDiagnostics.Conversations.Count > 0;
    public bool CanExportForAi => IsTraceLoaded && !IsAiExporting;
    public int FrameCount => _frames.Count;
    public IReadOnlyList<CanFrame> Frames => _framesSnapshot;
    /// <summary>The original physical logging source for the loaded frame
    /// snapshot. In a combined session use CurrentTraceSourceIndex instead.</summary>
    public string CurrentTracePhysicalPath => _activeTraceWorkspacePath ?? _tracePath;
    public TraceSessionSourceIndex? CurrentTraceSourceIndex => _traceSourceIndex;

    /// <summary>LIN / FlexRay / CAN XL records found in the loaded trace (empty for CAN-only files).</summary>
    public BusFrameCollection BusFrames { get; private set; } = new();
    public TraceImportHealthSnapshot? ImportHealth => _traceImportHealth;
    public string ImportHealthSummary => _traceImportHealth?.Summary ??
        "Open a CAN trace to inspect import completeness, rejected records and per-bus evidence.";
    public IReadOnlyList<TraceImportChannelRow> ImportChannelRows =>
        _traceImportHealth?.Channels.Select(channel => new TraceImportChannelRow(channel)).ToArray() ?? [];
    public IReadOnlyList<TraceImportIssue> ImportIssueRows =>
        _traceImportHealth?.IssueExamples ?? [];
    public IReadOnlyList<DbcDatabase> Databases => _databases;
    public IReadOnlyList<MessageStatisticsRow> Statistics => _statistics;
    public IReadOnlyList<SignalChangeReport> Reports => _reports;

    public string TraceSummary
    {
        get
        {
            if (!IsTraceLoaded)
            {
                return "No trace loaded";
            }

            // A DoIP-only capture has no CAN frames, so there is no CAN time span to report.
            var duration = _frames.Count == 0 ? 0d : (_frames[^1].TimestampNanoseconds - _frames[0].TimestampNanoseconds) / 1_000_000_000d;
            // ImportHealth is an immutable snapshot calculated during ingestion.
            // Do not re-enumerate 10M frames every time a status/summary binding
            // repaints on the WPF UI thread.
            var channels = _traceImportHealth?.Channels.Count ??
                _frames.Select(frame => frame.Channel).Distinct().Count();
            var ids = _statistics.Count;
            var errorFrames = _traceImportHealth is { } health
                ? health.Channels.Sum(row => row.ErrorFrames)
                : _frames.LongCount(frame => frame.IsError);
            var timingWarnings = _statistics.Count(HasTimingWarning);
            var anomalousSignals = _reports.Count(report => report.Activity == SignalActivity.Anomalous);
            var missingSignals = _reports.Count(report => report.Activity == SignalActivity.Missing);
            var decoded = _databases.Count == 0
                ? "no database"
                : $"{_decodedFrameCount * 100d / Math.Max(1, FrameCount):F1}% decoded";
            var warnings = new List<string>();
            if (errorFrames > 0)
            {
                warnings.Add($"{errorFrames:N0} error frame(s)");
            }

            if (timingWarnings > 0)
            {
                warnings.Add($"{timingWarnings:N0} timing gap(s)");
            }

            if (anomalousSignals > 0)
            {
                warnings.Add($"{anomalousSignals:N0} out-of-range signal(s)");
            }

            if (missingSignals > 0)
            {
                warnings.Add($"{missingSignals:N0} missing signal(s)");
            }

            if (_traceImportHealth?.RequiresReview == true)
                warnings.Add($"IMPORT REVIEW: {_traceImportHealth.RejectedRecords:N0} rejected records");

            var warningText = warnings.Count == 0 ? "no aggregate anomalies" : string.Join(" · ", warnings);
            return $"{FrameCount:N0} frames · {duration:F1} s · {channels} channel(s) · {ids:N0} IDs · {decoded} · {warningText}";
        }
    }


    public string DbcSummary => _databases.Count == 0
        ? "No DBC loaded"
        : $"{_databases.Count} DBC · {_databases.Sum(db => db.MessageDefinitionCount):N0} messages · {_databases.Sum(db => db.AllSignals.Count()):N0} signals";

    public string DecodeCoverageSummary
    {
        get
        {
            if (_frames.Count == 0)
            {
                return "Load a trace to check DBC coverage.";
            }

            if (_databases.Count == 0)
            {
                return "Load one or more DBC files to interpret CAN frames.";
            }

            var framePercent = _frames.Count == 0 ? 0 : _decodedFrameCount * 100d / _frames.Count;
            var idCount = _frames.Select(frame => frame.Identifier).Distinct().Count();
            var idPercent = idCount == 0 ? 0 : _decodedIdentifierCount * 100d / idCount;
            var autoResolvedSuffix = _lastAutoResolvedUnmatchedCount > 0
                ? $" · auto-resolved {_lastAutoResolvedUnmatchedCount:N0} unmatched ID(s) — see DBC options"
                : string.Empty;
            return $"{_decodedFrameCount:N0}/{_frames.Count:N0} frames interpreted ({framePercent:F1}%) · " +
                   $"{_decodedIdentifierCount:N0}/{idCount:N0} IDs matched ({idPercent:F1}%) · " +
                   $"{_decodedSampleCount:N0} signal samples{autoResolvedSuffix}";
        }
    }

    /// <summary>Top signals by change count for the dashboard "top movers" card.</summary>
    public IReadOnlyList<MatrixRowViewModel> TopMovers =>
        _reports
            .Where(report => report.ChangeCount > 0)
            .OrderByDescending(report => report.ChangeCount)
            .Take(8)
            .Select(report => new MatrixRowViewModel(report))
            .ToArray();

    private IReadOnlyList<PlotEvent> _plotEvents = [];

    /// <summary>Diagnostic, error-frame and traffic-gap events shown on the strip above the signal plot.
    /// Rebuilt together with the conversation list; empty when the trace has none.</summary>
    public IReadOnlyList<PlotEvent> PlotEvents
    {
        get => _plotEvents;
        private set
        {
            if (!SetProperty(ref _plotEvents, value)) return;
            OnPropertyChanged(nameof(HasPlotEvents));
        }
    }

    public bool HasPlotEvents => _plotEvents.Count > 0;

    /// <summary>Trace-plot sync cursor (set from the trace grid selection).</summary>
    public long PlotCursorNanoseconds
    {
        get => _plotCursorNs;
        set
        {
            if (SetProperty(ref _plotCursorNs, value))
            {
                // Keep the chart time window aligned with Trace/Quick Plot
                // selection even while Signals & Plot is not the active tab.
                // The Signals setter rejects times outside observed data.
                Signals.TryFollowSharedCursor(value);
                RefreshWatchSignals();
            }
        }
    }






    private AsyncCommand? _openSessionFolderCommand;







    private AsyncCommand? _openTraceWindowCommand;





    /// <summary>Focus the Trace grid on one recorded file without reloading any data.
    /// Other decoders, plots and investigative views still analyze the combined session.</summary>
    public RelayCommand<TraceWorkspaceEntry> FocusTraceSourceCommand =>
        _focusTraceSourceCommand ??= new RelayCommand<TraceWorkspaceEntry>(entry =>
        {
            if (_traceImportRunning || entry is null || _traceSourceIndex is not { SourceCount: > 1 } index)
                return;
            if (entry.Path is null)
            {
                Trace.ClearSourceScope();
                StatusText = "Trace rows now include all recordings.";
            }
            else
            {
                var source = -1;
                for (var i = 0; i < index.SourceCount; i++)
                    if (string.Equals(index.Paths[i], entry.Path, StringComparison.OrdinalIgnoreCase))
                    {
                        source = i;
                        break;
                    }
                if (source < 0) return;
                var selectedSource = source;
                Trace.FocusSource(selectedSource,
                    frameIndex => index.SourceAt(frameIndex) == selectedSource,
                    entry.DisplayName);
                StatusText = $"Trace rows focused on {entry.DisplayName}; combined analysis is unchanged.";
            }
            SelectedNavIndex = 1;
        });

    public RelayCommand ClearTraceSourceFocusCommand =>
        _clearTraceSourceFocusCommand ??= new RelayCommand(() =>
        {
            Trace.ClearSourceScope();
            StatusText = "Trace rows now include all recordings.";
        });

    public RelayCommand<TraceWorkspaceEntry> ViewTraceSourceCommand =>
        _viewTraceSourceCommand ??= new RelayCommand<TraceWorkspaceEntry>(async entry =>
        {
            if (entry is not null) await ActivateTraceWorkspaceEntryAsync(entry);
        });

    public RelayCommand<TraceWorkspaceEntry> RemoveTraceSourceCommand =>
        _removeTraceSourceCommand ??= new RelayCommand<TraceWorkspaceEntry>(async entry =>
        {
            if (entry?.Path is null) return;
            await RemoveTraceSourcesAsync([entry.Path]);
        }, _ => !_traceImportRunning);

    /// <summary>Removes the source with this workspace path (Dashboard list, context menus).</summary>
    public RelayCommand<string> RemoveTraceSourcePathCommand =>
        _removeTraceSourcePathCommand ??= new RelayCommand<string>(async path =>
        {
            if (TraceSourceListing.ResolveSource(_traceWorkspacePaths, path) is { } source)
                await RemoveTraceSourcesAsync([source]);
        }, _ => !_traceImportRunning);

    /// <summary>Removes every loaded source (undoable like any removal).</summary>
    public AsyncCommand RemoveAllTraceSourcesCommand =>
        _removeAllTraceSourcesCommand ??= new AsyncCommand(async () => { await ClearTraceWorkspaceAsync(); },
            () => HasTraceWorkspace && !_traceImportRunning);

    /// <summary>Trace rows of this source only (same behaviour as the Focus button of the source panel).</summary>
    public RelayCommand<string> FocusTraceSourcePathCommand =>
        _focusTraceSourcePathCommand ??= new RelayCommand<string>(path =>
        {
            if (TraceSourceListing.ResolveSource(_traceWorkspacePaths, path) is not { } source) return;
            FocusTraceSourceCommand.Execute(new TraceWorkspaceEntry(source,
                _traceSourceLabels.GetValueOrDefault(source) ?? SourceDisplayName.Label(source), false, true));
        });



    /// <summary>Everything needed to take a source removal back while its notice is visible: the previous frame
    /// storage (kept in memory, no re-import) and the view state that depends on the removed files.</summary>
    private sealed class SourceRemovalUndo
    {
        public int Generation;
        public bool NoticeShown;
        public CanFrameCollection? Loaded;
        public IReadOnlyList<CanFrame> Frames = [];
        public TraceImportHealthSnapshot? Health;
        public BusFrameCollection Bus = new();
        public TraceSourceFingerprint? Fingerprint;
        public TraceSessionSourceIndex? SourceIndex;
        public IReadOnlyList<TraceSessionSourceSummary> Summaries = [];
        public string TraceName = string.Empty;
        public string TracePath = string.Empty;
        public string[] WorkspacePaths = [];
        public TraceMergeMode Mode;
        public string? ActivePath;
        public string[] Removed = [];
        public string[] RemovedNames = [];
        public IReadOnlyList<SignalSourceRef> Plots = [];
        public SignalSourceRef? Selected;
        public IReadOnlyList<SignalSourceRef> Watches = [];
        public IReadOnlyList<DerivedSignalSnapshot> Derived = [];
        public IReadOnlyList<TraceViewModel.ExactMarker> Markers = [];
        public IReadOnlyList<(CanFrame Frame, MarkerCategory Category)> SurvivingMarkers = [];
        public IReadOnlyList<TraceNotebookPage> Pages = [];
        public string? ActiveNotebookId;
    }

    /// <summary>True while the last source removal can still be taken back (its notice is visible and no newer
    /// import has replaced the loaded data).</summary>
    public bool CanUndoSourceRemoval =>
        _undo is { } undo && undo.Generation == _importGeneration && !_traceImportRunning;




    private RelayCommand<string>? _removeTraceSourcePathCommand;
    private AsyncCommand? _removeAllTraceSourcesCommand;
    private RelayCommand<string>? _focusTraceSourcePathCommand;



















    public RelayCommand InspectBaselineDbcDiffCommand =>
        _inspectBaselineDbcDiffCommand ??= new RelayCommand(() =>
            InspectDbcDiffInLoadedDatabase(currentVersion: false));

    public RelayCommand InspectCurrentDbcDiffCommand =>
        _inspectCurrentDbcDiffCommand ??= new RelayCommand(() =>
            InspectDbcDiffInLoadedDatabase(currentVersion: true));







    private AsyncCommand? _exportDiagnosticConditionsCommand;



    public RelayCommand InspectBaselineDiagnosticDiffCommand =>
        _inspectBaselineDiagnosticDiffCommand ??= new RelayCommand(() =>
            InspectDiagnosticDiffInLoadedCatalog(currentVersion: false));

    public RelayCommand InspectCurrentDiagnosticDiffCommand =>
        _inspectCurrentDiagnosticDiffCommand ??= new RelayCommand(() =>
            InspectDiagnosticDiffInLoadedCatalog(currentVersion: true));
















    /// <summary>Files the current workspace is built on (recordings, DBC, catalogs): what a saved Data Studio analysis must be
    /// able to verify later.</summary>
    public IReadOnlyList<(string Kind, string Path)> StudioSourcePaths()
    {
        var list = new List<(string, string)>();
        var traces = _traceWorkspacePaths.Count > 0
            ? _traceWorkspacePaths.ToArray()
            : string.IsNullOrWhiteSpace(_tracePath) ? [] : new[] { _tracePath! };
        list.AddRange(traces.Select(p => ("trace", p)));
        list.AddRange(_databasePaths.Values.Select(p => ("dbc", p)));
        list.AddRange(Mapping.CatalogPaths.Select(p => ("catalog", p)));
        return list;
    }


    /// <summary>
    /// Reopens a saved analysis. Missing sources abort it; changed sources abort unless <paramref name="confirmChanged"/>
    /// returns true. Never silently binds the analysis to different data. Returns a message for the user.
    /// </summary>
    public async Task<(bool Opened, string Message)> OpenStudioAnalysisAsync(
        StudioSavedAnalysis analysis, Func<string, bool> confirmChanged)
    {
        if (_traceImportRunning) return (false, "Finish the current trace import first.");
        var checks = await Task.Run(() => StudioSavedAnalysisStore.CheckSources(analysis));
        var problems = StudioSavedAnalysisStore.DescribeProblems(checks);
        if (checks.Any(c => c.State == StudioSourceState.Missing))
            return (false, $"“{analysis.Name}” was not opened. {problems}");
        if (problems.Length > 0 && !confirmChanged(problems))
            return (false, $"“{analysis.Name}” was not opened. {problems}");

        IsBusy = true;
        BusyText = "Opening analysis…";
        try
        {
            var tracePaths = analysis.Sources.Where(s => s.Kind == "trace").Select(s => s.Path).ToList();
            var dbcPaths = analysis.Sources.Where(s => s.Kind == "dbc").Select(s => s.Path).ToList();
            var catalogPaths = analysis.Sources.Where(s => s.Kind == "catalog").Select(s => s.Path).ToList();
            if (tracePaths.Count > 0)
            {
                var mode = Enum.TryParse<TraceMergeMode>(analysis.MergeMode, true, out var parsed) ? parsed : TraceMergeMode.ByTime;
                await LoadTraceSessionAsync(tracePaths, mode);
            }
            if (dbcPaths.Count > 0) await LoadDbcAsync(dbcPaths);
            if (catalogPaths.Count > 0) await Mapping.LoadCatalogsAsync(catalogPaths);

            Trace.ViewModeIndex = analysis.TraceViewModeIndex;
            Trace.SearchText = analysis.TraceSearchText ?? string.Empty;
            Trace.ApplyFilterCommand.Execute(null);
            Trace.RuleText = analysis.TraceRuleText ?? string.Empty;
            // Exact paths only: the saved sources were just verified to exist, so tabs rebind to the same files.
            var exact = tracePaths.ToDictionary(p => p, p => p, StringComparer.OrdinalIgnoreCase);
            var tabsRestored = Notebook.RestoreFromSession(analysis.Pages, analysis.ActiveTabId, exact);
            DataStudio.SectionIndex = Math.Clamp(analysis.SectionIndex, DataStudioViewModel.DataSection, DataStudioViewModel.CompareSection);
            SelectedNavIndex = DataStudioNavIndex;
            AnnounceRevealedView();
            return (true, $"Opened analysis “{analysis.Name}”." + (tabsRestored ? "" : " Its active tab could not be restored."));
        }
        catch (Exception exception)
        {
            return (false, "Analysis not opened: " + exception.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }


    private SignalOverlayContext? _signalOverlayContext;

    /// <summary>True after a trace comparison that decoded signals in both recordings.</summary>
    public bool HasSignalOverlay => _signalOverlayContext is not null;
    public SignalOverlayContext? SignalOverlayContext => _signalOverlayContext;


    /// <summary>True when a previously compared trace is remembered as the stable reference.</summary>
    public bool HasReferenceTrace =>
        AppSettingsStore.LoadReferenceTracePath() is { Length: > 0 } reference && File.Exists(reference);

    private AsyncCommand? _compareWithReferenceCommand;


    private string _compareAlignOffsetText = string.Empty;
    private string _compareAlignmentText = string.Empty;

    /// <summary>Optional manual clock offset in milliseconds added to the comparison trace; blank means: use the offset
    /// remembered on the project, else estimate it from shared diagnostic requests.</summary>
    public string CompareAlignOffsetText
    {
        get => _compareAlignOffsetText;
        set
        {
            if (!SetProperty(ref _compareAlignOffsetText, value ?? string.Empty) || _lastComparePath is null) return;
            _ = RerunCompareAfterAlignmentChangeAsync();
        }
    }


    public string CompareAlignmentText
    {
        get => _compareAlignmentText;
        private set => SetProperty(ref _compareAlignmentText, value);
    }











    private RelayCommand? _openSelectedPlotSourceCommand;











    private DbcFolderMemory? _dbcMemory;
    private DbcFolderMemory DbcMemory => _dbcMemory ??= AppSettingsStore.LoadDbcFolderMemory();

    /// <summary>Folder of the opened trace, the key of the per-folder DBC memory (empty when no trace is open).</summary>
    private string DbcMemoryFolder
    {
        get
        {
            // A log session is keyed by the root folder that was opened, not by one of its split files.
            var path = _traceWorkspacePaths.Count > 0 ? _traceWorkspacePaths[0] : _tracePath;
            return SourceDisplayName.Folder(path);
        }
    }








    /// <summary>True while an "Export for AI" run holds the loaded frames; imports and removals are refused meanwhile.</summary>
    public bool IsAiExporting { get; private set; }

    private CancellationTokenSource? _aiExportCancellation;
    private RelayCommand? _cancelAiExportCommand;

    public bool CanCancelAiExport => IsAiExporting && _aiExportCancellation is not null;

    public RelayCommand CancelAiExportCommand => _cancelAiExportCommand ??= new RelayCommand(
        () => _aiExportCancellation?.Cancel(),
        () => CanCancelAiExport);

    /// <summary>PGNs the analyst confirmed as UDS carriers on J1939 (empty by default; no PGN is assumed).</summary>
    public IReadOnlyList<uint> J1939UdsPgns =>
        J1939UdsPgnList.Parse(RbgCanInsight.App.Common.AppSettingsStore.LoadJ1939UdsPgns()).Pgns;


    private readonly object _sharedPrescanLock = new();
    private DiagnosticPrescan? _sharedPrescan;
    private Func<int, int>? _analysisSourceAt;


























    private (string MessageName, string Ecu) ResolveStatisticsMessage(MessageStatisticsRow row) =>
        ResolveStatisticsMessage(row.Channel, row.Identifier, row.IsExtended);

    private (string MessageName, string Ecu) ResolveStatisticsMessage(int channel, uint identifier, bool isExtended)
    {
        foreach (var decoder in _decoders)
        {
            if (decoder.TryGetMessage(channel, identifier, isExtended, out var message))
            {
                return (message.Name, message.Transmitter);
            }
        }

        return (string.Empty, string.Empty);
    }






















    // ----- Recent files (persisted in the portable config folder) -----

    private static string RecentFilePath => Path.Combine(AppStorage.ConfigDirectory, "recent.json");





}
