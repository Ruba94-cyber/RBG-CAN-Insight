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

public sealed partial class MainViewModel
{
    public RelayCommand AboutCommand => _aboutCommand ??= new RelayCommand(() =>
        MessageBox.Show(
            $"{AppTitle}\n{AppTagline}\n\n" +
            "Offline workflow guide:\n\n" +
            "1. Load trace\n" +
            "Open ASC, BLF, TRC, CSV, LOG/TXT or MF4/MDF. The Trace view shows every frame, the full density overview, payload deltas, decoded signals and source ECU/TX when available.\n\n" +
            "2. Load CAN databases\n" +
            "Load DBC or ARXML. Use DBC Manager to check exactly which file is loaded, message/signal comments, bus assignment, J1939 PGN matching and unmatched IDs.\n\n" +
            "3. Navigate the trace\n" +
            "Use the search box for ID, message, channel or payload. Enter filters rows; F3/Shift+F3 jumps between matches. Mark rows manually or with rule sets such as id:18FEF100, payload:62F190 or VehicleSpeed > 20.\n\n" +
            "4. Plot and replay\n" +
            "Use Signals & Plot, Trace signal details, Change Matrix or Byte Matrix to plot signals. Play resumes from wherever the view currently is, restarting from the beginning only once it reaches the end; speed controls the offline replay rate.\n\n" +
            "5. Analyze changes\n" +
            "Change Matrix classifies every decoded signal as stable, variable, anomalous or missing. Statistics shows rate, period, jitter and compare between two traces, including decoded signal comparison when databases are loaded.\n\n" +
            "6. Map DIDs to CAN\n" +
            "Load CDD/ODX in DID-CAN Mapping, run auto-correlate, then review candidates. ISO-TP UDS 0x62 responses found in the trace are used as extra evidence, but low-confidence matches remain To verify or Unmatched.\n\n" +
            "7. Export and layouts\n" +
            "Export visible traces, decoded signals, matrix, mapping and full analysis reports. Use Columns, Export layout and Import layout to keep table setup consistent between portable folders.\n\n" +
            $"Version {System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)}\n" +
            $"{DesignerCredit}\n© 2026 Paolo Rubagotti. All rights reserved.",
            $"About {AppTitle}",
            MessageBoxButton.OK,
            MessageBoxImage.Information));

    public RelayCommand<DbcDatabaseRowViewModel> RemoveDbcCommand => _removeDbcCommand ??= new RelayCommand<DbcDatabaseRowViewModel>(
        async row =>
        {
            if (row is null)
            {
                return;
            }

            if (DbcEditor.HasStagedChangesFor(row.Name) &&
                MessageBox.Show("This DBC has staged edits. Remove it and discard the working copy?",
                    "Discard DBC changes", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            DbcEditor.ForgetDatabase(row.Name);
            _databases.RemoveAll(database => string.Equals(database.Name, row.Name, StringComparison.OrdinalIgnoreCase));
            _databasePaths.Remove(row.Name);
            _dbcOptions.Remove(row.Name);
            await RebuildAnalysisAsync();
            StatusText = $"{row.FileName} removed. {DbcSummary}";
            RecordDbcMemory();
        });

    public RelayCommand ClearDbcCommand => _clearDbcCommand ??= new RelayCommand(async () =>
    {
        if (DbcEditor.HasStagedChanges &&
            MessageBox.Show("Discard all staged DBC edits and unload the databases?",
                "Discard DBC changes", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        DbcEditor.ForgetAll();
        _databases.Clear();
        _databasePaths.Clear();
        _dbcOptions.Clear();
        await RebuildAnalysisAsync();
        StatusText = "All DBC databases removed.";
        RecordDbcMemory();
    });

    public RelayCommand<RecentFile> OpenRecentCommand => _openRecentCommand ??= new RelayCommand<RecentFile>(
        async recent =>
        {
            if (recent is null)
            {
                return;
            }

            if (!File.Exists(recent.Path))
            {
                StatusText = "File not found: " + recent.Path;
                RecentFiles.Remove(recent);
                SaveRecentFiles();
                return;
            }

            if (recent.Kind == "dbc")
            {
                await LoadDbcAsync([recent.Path]);
            }
            else
            {
                await LoadTraceWithRememberedDbcAsync(recent.Path);
            }
        });

    public RelayCommand<SignalDetailRow> PlotTraceSignalCommand => _plotTraceSignalCommand ??= new RelayCommand<SignalDetailRow>(
        signal =>
        {
            if (signal is null)
            {
                return;
            }

            var series = Signals.Plot(signal.Message, signal.Signal,
                channel: signal.SourceChannel >= 0 ? signal.SourceChannel : null,
                databaseName: string.IsNullOrWhiteSpace(signal.DatabaseName) ? null : signal.DatabaseName,
                identifier: signal.DefinitionIdentifier,
                isExtended: signal.SourceIsExtended,
                sourceIdentifier: signal.FrameIdentifier);
            if (series?.IsPlotted == true)
            {
                if (Trace.SelectedRow is { } source)
                    Signals.SeekToTimestamp(source.TimestampNanoseconds);
                SelectedNavIndex = 3;
            }
        });

    /// <summary>Trace decoded-signal ＋: idempotent, exact-source add to the
    /// existing chart, without leaving the current page or clearing curves.
    /// Keep the main chart positioned on the actual selected CAN evidence.</summary>
    public RelayCommand<SignalDetailRow> QuickPlotTraceSignalCommand => _quickPlotTraceSignalCommand ??= new RelayCommand<SignalDetailRow>(
        signal =>
        {
            if (signal is null) return;

            var series = Signals.EnsurePlotted(signal.Message, signal.Signal,
                channel: signal.SourceChannel >= 0 ? signal.SourceChannel : null,
                databaseName: string.IsNullOrWhiteSpace(signal.DatabaseName) ? null : signal.DatabaseName,
                identifier: signal.DefinitionIdentifier,
                isExtended: signal.SourceIsExtended,
                sourceIdentifier: signal.FrameIdentifier);
            if (series is null)
            {
                StatusText = "Cannot resolve the exact CAN/DBC/logger source for this signal. " +
                    Signals.StatusText;
                return;
            }
            if (Signals.HasMultipleLoggers && Signals.SelectedLoggerIndex >= 0 &&
                Signals.SelectedLoggerIndex != series.Timeline.OriginalSourceIndex &&
                series.Timeline.OriginalSourceIndex >= 0)
                Signals.SelectedLoggerIndex = series.Timeline.OriginalSourceIndex;

            if (signal.SourceTimestampNanoseconds >= 0)
            {
                Signals.SeekToTimestamp(signal.SourceTimestampNanoseconds);
                PlotCursorNanoseconds = signal.SourceTimestampNanoseconds;
            }
            StatusText = $"Added {series.MessageName}.{series.SignalName} from " +
                $"{series.RecordingText} / {series.ChannelText} to main plot; " +
                "existing curves kept. Open Signals & Plot or Signals + trend to inspect it.";
        });

    public RelayCommand<SignalDetailRow> WatchTraceSignalCommand => _watchTraceSignalCommand ??= new RelayCommand<SignalDetailRow>(
        signal =>
        {
            if (signal is null)
            {
                return;
            }

            var series = Signals.EnsurePlotted(signal.Message, signal.Signal,
                channel: signal.SourceChannel >= 0 ? signal.SourceChannel : null,
                databaseName: string.IsNullOrWhiteSpace(signal.DatabaseName) ? null : signal.DatabaseName,
                identifier: signal.DefinitionIdentifier,
                isExtended: signal.SourceIsExtended,
                sourceIdentifier: signal.FrameIdentifier);
            if (series is null)
            {
                StatusText = "Signal is not available in the decoded timelines.";
                return;
            }

            if (WatchSignals.Any(row => row.Series.Timeline.Key == series.Timeline.Key))
            {
                StatusText = $"{series.MessageName}.{series.SignalName} is already in the watch list.";
                return;
            }

            var row = new WatchSignalRow(series);
            row.Update(PlotCursorNanoseconds);
            WatchSignals.Add(row);
            StatusText = $"Watching {series.MessageName}.{series.SignalName}.";
        });

    public RelayCommand<WatchSignalRow> RemoveWatchSignalCommand => _removeWatchSignalCommand ??= new RelayCommand<WatchSignalRow>(
        row =>
        {
            if (row is not null)
            {
                WatchSignals.Remove(row);
            }
        });

    public RelayCommand OpenSelectedPlotSourceCommand => _openSelectedPlotSourceCommand ??= new RelayCommand(() =>
    {
        var series = Signals.SelectedSeries;
        if (series is null)
        {
            StatusText = "Select a recorded signal in Signals & Plot first.";
            return;
        }

        var end = Signals.PlotWindowEndNanoseconds;
        var time = end >= 0 ? end :
            series.Samples.Count > 0 ? series.Samples[^1].TimestampNanoseconds : -1;
        var observed = series.Timeline.SampleAt(time);
        if (observed is not { } sample)
        {
            StatusText = "This signal has no recorded source sample at or before the plot cursor.";
            return;
        }

        OpenTraceFrame(sample.FrameIndex);
        StatusText = $"Source frame {sample.FrameIndex + 1:N0} of {series.ChannelText} / " +
            $"{series.MessageName}.{series.SignalName}, at {sample.TimestampNanoseconds / 1e9:F6}s.";
    });

    public RelayCommand PlotSelectedTraceMessageCommand => _plotSelectedTraceMessageCommand ??= new RelayCommand(() =>
        PlotSelectedTraceMessage(navigateToPlot: true));

    /// <summary>Adds the selected trace row's decoded signals to the main chart,
    /// optionally leaving the user on the Trace page.</summary>
    public void PlotSelectedTraceMessage(bool navigateToPlot)
    {
        if (Trace.SelectedRow is null)
        {
            StatusText = "Select a decoded trace row first.";
            return;
        }

        var plotted = 0;
        foreach (var signal in Trace.SelectedRowSignals)
        {
            if (Signals.EnsurePlotted(signal.Message, signal.Signal,
                    channel: signal.SourceChannel >= 0 ? signal.SourceChannel : null,
                    databaseName: string.IsNullOrWhiteSpace(signal.DatabaseName) ? null : signal.DatabaseName,
                    identifier: signal.DefinitionIdentifier,
                    isExtended: signal.SourceIsExtended,
                    sourceIdentifier: signal.FrameIdentifier) is not null)
            {
                plotted++;
            }
        }

        if (plotted > 0)
        {
            Signals.SeekToTimestamp(Trace.SelectedRow.TimestampNanoseconds);
            if (navigateToPlot)
                SelectedNavIndex = 3;
            StatusText = navigateToPlot
                ? $"Plotted {StatusFormat.Count(plotted, "signal")} from {Trace.SelectedRow.MessageName}."
                : $"Added {StatusFormat.Count(plotted, "signal")} from {Trace.SelectedRow.MessageName} to the chart — open Signals & Plot to see it.";
        }
        else
        {
            StatusText = "Selected trace row has no decoded signals to plot.";
        }
    }

    public RelayCommand PlotSelectedByteMatrixRowCommand => _plotSelectedByteMatrixRowCommand ??= new RelayCommand(() =>
    {
        if (ByteMatrix.SelectedRow is null)
        {
            StatusText = "Select a byte matrix row first.";
            return;
        }

        var plotted = 0;
        foreach (var signal in ByteMatrix.SelectedRowSignals)
        {
            if (Signals.EnsurePlotted(signal.Message, signal.Signal,
                    channel: signal.SourceChannel >= 0 ? signal.SourceChannel : null,
                    databaseName: string.IsNullOrWhiteSpace(signal.DatabaseName) ? null : signal.DatabaseName,
                    identifier: signal.DefinitionIdentifier,
                    isExtended: signal.SourceIsExtended,
                    sourceIdentifier: signal.FrameIdentifier) is not null)
            {
                plotted++;
            }
        }

        if (plotted > 0)
        {
            SelectedNavIndex = 3;
            StatusText = $"Plotted {StatusFormat.Count(plotted, "signal")} from ID {ByteMatrix.SelectedRow.Identifier}.";
        }
        else
        {
            StatusText = "Selected byte matrix row has no decoded signals to plot.";
        }
    });

    public RelayCommand PlotSelectedMappingCommand => _plotSelectedMappingCommand ??= new RelayCommand(() =>
    {
        var candidate = Mapping.SelectedRow?.ActiveCandidate;
        if (candidate is null)
        {
            StatusText = "Select a DID row with a CAN candidate first.";
            return;
        }

        var series = Signals.EnsurePlotted(candidate.Message.Name, candidate.Signal.Name,
            databaseName: candidate.Database,
            identifier: candidate.Message.Identifier, isExtended: candidate.Message.IsExtended);
        if (series is null)
        {
            StatusText = "Candidate signal is not present in the decoded trace. Check DBC coverage or load a trace.";
            return;
        }

        SelectedNavIndex = 3;
        StatusText = $"Plotted mapping candidate {candidate.Message.Transmitter}.{candidate.Message.Name}.{candidate.Signal.Name}.";
    });

    /// <summary>Start small for ordinary engineering captures instead of
    /// eagerly reserving roughly a million CAN structs before reading one
    /// line. Use a bounded file-size estimate for large recordings; BLF/MDF
    /// compression ratios vary, so this is only a memory-allocation hint.
    /// No record is ever dropped to meet the estimate.</summary>
    private static int EstimateInitialFrameCapacity(string path)
    {
        var fileLength = new FileInfo(path).Length;
        var bytesPerFrame = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".log" or ".txt" => 38L,
            ".blf" => 48L,
            ".mf4" or ".mdf" => 64L,
            _ => 52L // ASC/CSV/TRC metadata and ordinary text line overhead
        };
        return (int)Math.Clamp(fileLength / bytesPerFrame, 4_096L, 1 << 20);
    }

    public Task LoadTraceAsync(string path) => LoadTraceCoreAsync(path, null, TraceMergeMode.ByTime);

    /// <summary>Opens several logs as one offline session, combined by <paramref name="mode"/>.
    /// A single path behaves exactly like <see cref="LoadTraceAsync"/>.</summary>
    public Task LoadTraceSessionAsync(IReadOnlyList<string> paths, TraceMergeMode mode)
    {
        if (paths.Count == 0) throw new ArgumentException("At least one trace is required.", nameof(paths));
        var distinct = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return LoadTraceCoreAsync(distinct[0], distinct.Length > 1 ? distinct : null, mode);
    }

    private async Task LoadTraceCoreAsync(string path, IReadOnlyList<string>? sessionPaths,
        TraceMergeMode sessionMode, bool preserveWorkspace = false, string? activeSourcePath = null)
    {
        if (_traceImportRunning) return;
        var loadWindow = sessionPaths is null ? _pendingLoadWindow : null;
        _pendingLoadWindow = null;
        var windowFilter = loadWindow is { } lw ? new TraceWindowFilter(lw) : null;
        // A single log session is imported through the multi-source path (it is one source made of many files).
        var promotedSingleSession = sessionPaths is null && SourceDisplayName.IsSession(path);
        if (promotedSingleSession) sessionPaths = new[] { path };
        _traceImportRunning = true;
        _sourceStatisticsBlocked = true;
        // A background aggregate may be enumerating a memory-mapped frame
        // snapshot. Cancel AND await its completion before this import can
        // replace/dispose that snapshot, never race a large trace reload.
        await CancelAndDrainSourceStatisticsAsync();
        await DataStudio.CancelAndInvalidateAggregatesAsync();
        IsBusy = true;
        BusyText = sessionPaths is null
            ? $"Importing {SourceDisplayName.Label(path)}…"
            : sessionPaths.Count == 1
                ? $"Importing {SourceDisplayName.Label(sessionPaths[0])}…"
                : $"Importing {sessionPaths.Count} traces ({sessionMode})…";
        var importDiagnostics = new TraceImportHealth();
        var sourceCommitted = false;
        CanFrameCollection? imported = null;
        TraceSessionImportResult? multiImport = null;
        DoipDiagnosticsResult doipResult = DoipDiagnosticsResult.Empty;
        IReadOnlyList<IsoTpMessage> doipMessages = [];
        (long From, long To)? doipWindow = windowFilter is null ? null : (windowFilter.Window.FromNanoseconds, windowFilter.Window.ToNanoseconds);
        var previousFrames = _loadedFrames;
        try
        {
            var originalSourceStamp = sessionPaths is not null ? default : TraceSourceFingerprint.ReadStamp(path);
            AdaptiveCanFrameCollector.CleanUpStaleSpillFiles();
            // Ordinary traces stay in a plain in-memory list. Past the spill threshold the capture
            // is streamed to a memory-mapped file instead, so multi-million-frame recordings do
            // not need to fit in RAM. No frame is dropped either way.
            using var collector = new AdaptiveCanFrameCollector(
                sessionPaths is not null ? 65_536 : EstimateInitialFrameCapacity(path));
            await Task.Run(async () =>
            {
                if (sessionPaths is not null)
                {
                    multiImport = await TraceSession.ImportIntoAsync(sessionPaths,
                        sessionMode, importDiagnostics, frame => collector.Add(frame));
                    return;
                }

                await foreach (var frame in TraceImporter.ReadAsync(path,
                                   diagnostics: importDiagnostics))
                {
                    if (windowFilter is null || windowFilter.Accept(frame))
                        collector.Add(frame);
                }
                // A pcap / pcapng can also carry UDS over Ethernet (DoIP): read it with the separate DoIP reader.
                if (DoipDiagnostics.IsDoipCandidate(path))
                {
                    var capture = await TraceImporter.ReadDoipAsync(path);
                    doipMessages = DoipUdsAdapter.ToIsoTpMessages(capture);
                    doipResult = DoipDiagnostics.Analyze(doipMessages, Mapping.Catalogs, doipWindow);
                }
            });
            var importedHealth = importDiagnostics.Snapshot();

            if (collector.Count == 0 && doipResult.Conversations.Count == 0)
            {
                if (importDiagnostics.BusFrames.Total > 0)
                    BusFrames = importDiagnostics.BusFrames;
                var empty = LoadFailureReport.NoUsableFrames(
                    SourceDisplayName.Label(path), importedHealth.Summary, previousFrames is not null);
                StatusText = empty.StatusLine;
                MessageBox.Show(empty.Message, empty.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Most BLF/ASC captures already arrive chronologically. Sorting
            // millions of correctly ordered frames wastes O(N log N) CPU.
            // ImportHealth observes the ORIGINAL file order, before any sort.
            // Only disorder needs a sort, and equal timestamp ties preserve
            // the recorder's source sequence for ISO-TP correctness.
            imported = await Task.Run(() =>
                collector.Complete(sortByTime: sessionPaths is null && importedHealth.OutOfOrderTimestamps > 0));
            // Hash the source while it still has the same metadata as at the
            // beginning of import. A moved/modified trace gets no trusted ID.
            // A multi-file session has no single source file to fingerprint.
            var sourceFingerprint = sessionPaths is not null ? null : await Task.Run(() =>
                TraceSourceFingerprint.TryCapture(path, originalSourceStamp));
            var frames = imported.Frames;
            _frames = frames;
            Common.KeepSelectedRow.NewRecording();
            _framesSnapshot = frames;
            lock (_sharedPrescanLock) { _sharedPrescan = null; } // drops the reference to the previous frames
            _loadedFrames = imported;
            _importGeneration++;
            _doipDiagnostics = doipResult;
            _doipMessages = doipMessages;
            _doipWindow = doipWindow;
            _partialLoad = windowFilter?.Info;
            OnPropertyChanged(nameof(PartialLoadBanner));
            OnPropertyChanged(nameof(HasPartialLoad));
            _traceImportHealth = importedHealth;
            BusFrames = importDiagnostics.BusFrames;
            _traceSourceFingerprint = sourceFingerprint;
            _traceSourceIndex = multiImport?.SourceIndex;
            _analysisSourceAt = BuildAnalysisSourceAt(frames, _traceSourceIndex, path);
            OnPropertyChanged(nameof(CanShowPerLoggerStatistics));
            // Focusing one session of several keeps the summaries of all of them.
            if (!preserveWorkspace || (multiImport is not null && !promotedSingleSession))
                _traceSourceSummaries = multiImport?.Sources ?? [];
            RegisterSessionNames(multiImport?.Sources);
            sourceCommitted = true;
            OnPropertyChanged(nameof(ImportHealth));
            OnPropertyChanged(nameof(ImportHealthSummary));
            OnPropertyChanged(nameof(ImportChannelRows));
            OnPropertyChanged(nameof(ImportIssueRows));
            OnPropertyChanged(nameof(Frames));
            TraceName = sessionPaths is null || sessionPaths.Count == 1
                ? SourceDisplayName.Label(path)
                : $"{SourceDisplayName.Label(path)} + {sessionPaths.Count - 1} more ({sessionMode})";
            _tracePath = path;
            if (!preserveWorkspace)
            {
                var newSources = sessionPaths ?? new[] { path };
                if (_traceWorkspacePaths.Count > 0 &&
                    !_traceWorkspacePaths.Any(existing =>
                        newSources.Contains(existing, StringComparer.OrdinalIgnoreCase)))
                    Notebook.ClearForNewDataset();
                _traceWorkspacePaths.Clear();
                _traceWorkspacePaths.AddRange(newSources);
                _traceWorkspaceMode = sessionMode;
            }
            _activeTraceWorkspacePath = preserveWorkspace ? activeSourcePath : null;
            RefreshTraceWorkspaceEntries();
            if (!preserveWorkspace)
                foreach (var sourcePath in sessionPaths ?? new[] { path })
                    if (!SourceDisplayName.IsSession(sourcePath)) AddRecent(sourcePath, "trace");
            await RebuildAnalysisAsync();
            StatusText = $"Trace loaded: {TraceSummary} · {ImportHealthSummary}" + (HasPartialLoad ? " · partial load (time window)" : "") +
                (DoipSourceLabel.Length > 0 ? $" · {DoipSourceLabel}: {_doipDiagnostics.Conversations.Count} diagnostic conversation(s)" : string.Empty);
            if (!preserveWorkspace) ShowSessionWarnings();
            if (SelectedNavIndex == 0 && !_internalReload)
            {
                SelectedNavIndex = 1;
            }
        }
        catch (Exception exception)
        {
            var attempt = importDiagnostics.Snapshot();
            if (sourceCommitted)
            {
                StatusText = $"Trace data imported, but subsequent analysis failed: {exception.Message}. " +
                             "The import snapshot remains attached to the loaded frames.";
                MessageBox.Show(exception.Message, "Trace analysis failed",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                imported?.Dispose(); // completed but never attached: release its spill file
                var failure = LoadFailureReport.Trace(
                    SourceDisplayName.Label(path), exception, attempt.Frames, previousFrames is not null);
                StatusText = failure.StatusLine;
                MessageBox.Show(failure.Message, failure.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            // Every view model has switched to the new frames (or the new trace was rejected);
            // only now is it safe to release the previous trace's spill file.
            if (sourceCommitted && !ReferenceEquals(previousFrames, _loadedFrames))
            {
                if (_internalReload)
                    _retainedFrames = previousFrames; // kept in memory for Undo of a source removal
                else
                {
                    ReleaseUndoSnapshot(dismissNotice: true); // a newer import makes the removal permanent
                    previousFrames?.Dispose();
                }
            }

            _traceImportRunning = false;
            IsBusy = false;
            _sourceStatisticsBlocked = _disposed;
            if (!_disposed && _statisticsScope == "Per logger")
                _ = LoadSourceStatisticsAsync();
        }
    }

    /// <summary>Releases the loaded trace's frame storage (deleting any spill file). Called on exit.</summary>
    public void ReleaseTraceStorage()
    {
        ReleaseUndoSnapshot(dismissNotice: false);
        _sourceStatisticsBlocked = true;
        _sourceStatisticsJobs.Dispose();
        _sourceStatisticsTask = null;
        _sourceStatisticsTaskSnapshot = null;
        _sourceStatisticsTaskIndex = null;
        var frames = _loadedFrames;
        _loadedFrames = null;
        _frames = [];
        Common.KeepSelectedRow.NewRecording();
        _framesSnapshot = [];
        _analysisSourceAt = null;
        lock (_sharedPrescanLock) { _sharedPrescan = null; } // drops the reference to the previous frames
        PlotEvents = [];
        _insightConversations = [];
        _doipDiagnostics = DoipDiagnosticsResult.Empty;
        _doipMessages = [];
        _doipWindow = null;
        _partialLoad = null;
        OnPropertyChanged(nameof(PartialLoadBanner));
        OnPropertyChanged(nameof(HasPartialLoad));
        _insightTransactions = [];
        Insight.Clear();
        BusFrames = new BusFrameCollection();
        _traceSourceFingerprint = null;
        _traceSourceIndex = null;
        OnPropertyChanged(nameof(CanShowPerLoggerStatistics));
        _traceSourceSummaries = [];
        _traceWorkspacePaths.Clear();
        _activeTraceWorkspacePath = null;
        RefreshTraceWorkspaceEntries();
        Triggers.SetTimelines([]);
        Sequences.SetSource([], []);
        frames?.Dispose();
    }

    public Task LoadDbcAsync(IReadOnlyList<string> paths) =>
        LoadDbcAsync(paths, initialOptionsByPath: null);

    public async Task LoadDbcAsync(
        IReadOnlyList<string> paths,
        IReadOnlyDictionary<string, (int ChannelIndex, bool MatchByPgn)>? initialOptionsByPath)
    {
        IsBusy = true;
        BusyText = "Parsing CAN database…";
        try
        {
            var maxChannelIndex = initialOptionsByPath is not null
                ? Math.Max(0, BuildChannelChoices().Count - 1)
                : 0;
            foreach (var path in paths)
            {
                try
                {
                    var database = await Task.Run(() =>
                        Path.GetExtension(path).Equals(".arxml", StringComparison.OrdinalIgnoreCase)
                            ? new ArxmlParser().ParseFile(path)
                            : new DbcParser().ParseFile(path));

                    // A file that yields no messages is not a usable database: refuse it loudly instead of
                    // adding an empty entry that looks like a successful load.
                    if (DbcLoadChecks.HasNoMessages(database))
                    {
                        var reason = database.ParseWarnings.Count > 0
                            ? Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, database.ParseWarnings.Take(3))
                            : string.Empty;
                        MessageBox.Show(
                            $"{Path.GetFileName(path)} contains no CAN messages, so it was not added. The file is not a valid DBC or ARXML database, or it is empty." + reason,
                            "CAN database not loaded",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                        StatusText = $"{Path.GetFileName(path)} was not added: no CAN messages could be parsed.";
                        continue;
                    }

                    // Same file reloaded → replace. Different file with the same name → keep
                    // both under a disambiguated name instead of silently swallowing one.
                    if (_databasePaths.TryGetValue(database.Name, out var existingPath) &&
                        !string.Equals(existingPath, path, StringComparison.OrdinalIgnoreCase))
                    {
                        var unique = database.Name;
                        var suffix = 2;
                        while (_databasePaths.ContainsKey(unique))
                        {
                            unique = $"{database.Name} ({suffix++})";
                        }

                        database = database with { Name = unique };
                    }
                    else
                    {
                        if (DbcEditor.HasStagedChangesFor(database.Name) &&
                            MessageBox.Show("Reloading this DBC discards its staged edits. Continue?",
                                "DBC reload", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                            continue;
                        DbcEditor.ForgetDatabase(database.Name);
                        _databases.RemoveAll(existing => existing.Name == database.Name);
                    }

                    var duplicateIds = DbcLoadChecks.FindDuplicateMessageIds(
                        database, _databases, other => DbcsCanShareChannel(database.Name, other.Name));
                    if (duplicateIds.Count > 0)
                        database = database with { Warnings = database.ParseWarnings.Concat(duplicateIds).ToArray() };

                    _databases.Add(database);
                    _databasePaths[database.Name] = path;
                    if (initialOptionsByPath is not null && initialOptionsByPath.TryGetValue(path, out var initialOpt))
                    {
                        var channelIndex = Math.Clamp(initialOpt.ChannelIndex, 0, maxChannelIndex);
                        _dbcOptions[database.Name] = new DbcOptionsState(initialOpt.MatchByPgn, channelIndex);
                    }
                    AddRecent(path, "dbc");
                }
                catch (Exception exception)
                {
                    var failure = LoadFailureReport.Database(Path.GetFileName(path), exception);
                    StatusText = failure.StatusLine;
                    MessageBox.Show(failure.Message, failure.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }

            await RebuildAnalysisAsync();
            StatusText = $"{DbcSummary} · {DecodeCoverageSummary}";
            RecordDbcMemory();
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Remembers the current DBC assignment (files and per-DBC options) for the opened trace's folder.
    /// Called after every assign, remove and option change; paths stay in the local settings only.</summary>
    private void RecordDbcMemory()
    {
        var folder = DbcMemoryFolder;
        if (folder.Length == 0 || _disposed) return;
        var assigned = _databases
            .Where(database => _databasePaths.ContainsKey(database.Name))
            .Select(database =>
            {
                var options = _dbcOptions.GetValueOrDefault(database.Name, new DbcOptionsState(false, 0));
                return new RememberedDbc(_databasePaths[database.Name], options.ChannelIndex, options.MatchByPgn);
            });
        DbcMemory.Record(folder, assigned);
        AppSettingsStore.SaveDbcFolderMemory(DbcMemory);
    }

    /// <summary>User-initiated trace open (file dialog, recent files, drag and drop): loads the trace and, when
    /// no DBC is loaded yet, restores the DBCs last used with this folder. Projects, saved sessions and saved
    /// configurations load through other paths and keep their own DBC references.</summary>
    public async Task LoadTraceWithRememberedDbcAsync(string path)
    {
        await LoadTraceAsync(path);
        if (_loadedFrames is null || !string.Equals(_tracePath, path, StringComparison.OrdinalIgnoreCase)) return;
        await ApplyRememberedDbcAsync();
    }

    /// <summary>Opens several traces as one session and, when no DBC is loaded yet, restores unique remembered
    /// DBCs across every distinct folder represented by <paramref name="paths"/>.</summary>
    public async Task LoadTraceSessionWithRememberedDbcAsync(IReadOnlyList<string> paths, TraceMergeMode mode)
    {
        if (paths.Count == 0) return;
        var distinct = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        await LoadTraceSessionAsync(distinct, mode);
        if (_loadedFrames is null || !string.Equals(_tracePath, distinct[0], StringComparison.OrdinalIgnoreCase)) return;
        await ApplyRememberedDbcAsync();
    }

    /// <summary>Opens one or more log sessions (keys from the session picker) as one workspace, restores the DBCs last used with
    /// the session root folder and shows the session warnings (no absolute time, skipped splits) in the notice banner.</summary>
    public async Task LoadSessionsWithRememberedDbcAsync(IReadOnlyList<string> sessionKeys, TraceMergeMode mode)
    {
        if (sessionKeys.Count == 0) return;
        await LoadTraceSessionAsync(sessionKeys, mode);
        if (_loadedFrames is null || !string.Equals(_tracePath, sessionKeys[0], StringComparison.OrdinalIgnoreCase)) return;
        await ApplyRememberedDbcAsync();
        ShowSessionWarnings();
    }

    /// <summary>Collects unique remembered DBCs across all distinct trace folders, preserving first-seen order
    /// and skipping duplicate paths.</summary>
    internal static DbcMemoryResolution ResolveRememberedDbcsForFolders(
        DbcFolderMemory memory,
        IEnumerable<string> tracePaths,
        Func<string, bool> fileExists)
    {
        var existing = new List<RememberedDbc>();
        var missing = new List<string>();
        var seenFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenExisting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenMissing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in tracePaths)
        {
            var folder = SourceDisplayName.Folder(path);
            if (string.IsNullOrWhiteSpace(folder) || !seenFolders.Add(folder)) continue;
            var resolved = memory.Resolve(folder, fileExists);
            foreach (var dbc in resolved.Existing)
                if (seenExisting.Add(dbc.Path)) existing.Add(dbc);
            foreach (var miss in resolved.Missing)
                if (seenMissing.Add(miss)) missing.Add(miss);
        }

        return new DbcMemoryResolution(existing, missing);
    }

    /// <summary>Remembers the display name of every imported session so the UI never shows its key.</summary>
    private static void RegisterSessionNames(IReadOnlyList<TraceSessionSourceSummary>? sources)
    {
        if (sources is null) return;
        foreach (var source in sources)
            if (source.LogSession is { } session) SourceDisplayName.Register(source.Path, session.DisplayName);
    }

    /// <summary>Warnings of the loaded log sessions as one notice (nothing is shown for ordinary files).</summary>
    public void ShowSessionWarnings()
    {
        if (_traceImportHealth is null) return;
        var warnings = SessionImportNotices.Build(_traceSourceSummaries, _traceImportHealth);
        if (SessionImportNotices.Summarize(warnings) is { } text) Notice.Show(text, important: true);
    }

    private async Task ApplyRememberedDbcAsync()
    {
        if (_databases.Count > 0)
        {
            // Only a folder without an entry adopts the DBCs in use; an existing entry is changed
            // solely by explicit assign / remove / option changes, never by merely opening a trace.
            if (DbcMemory.Lookup(DbcMemoryFolder).Count == 0) RecordDbcMemory();
            return;
        }

        IEnumerable<string> paths = _traceWorkspacePaths.Count > 0 ? _traceWorkspacePaths : [_tracePath];
        var resolution = ResolveRememberedDbcsForFolders(DbcMemory, paths, File.Exists);
        if (resolution.Existing.Count == 0 && resolution.Missing.Count == 0) return;
        if (resolution.Existing.Count > 0)
        {
            var initialOptions = new Dictionary<string, (int ChannelIndex, bool MatchByPgn)>(StringComparer.OrdinalIgnoreCase);
            foreach (var remembered in resolution.Existing)
                initialOptions[remembered.Path] = (remembered.ChannelIndex, remembered.MatchByPgn);
            await LoadDbcAsync(resolution.Existing.Select(d => d.Path).ToArray(), initialOptions);
        }

        var applied = DbcDatabases
            .Where(row => resolution.Existing.Any(d => string.Equals(d.Path, row.Path, StringComparison.OrdinalIgnoreCase)))
            .Select(row => row.FileName).ToArray();
        var text = applied.Length > 0
            ? "Applied remembered DBC for this folder: " + string.Join(", ", applied) + "."
            : "Remembered DBC for this folder was not found.";
        if (resolution.Missing.Count > 0)
            text += " Skipped missing: " + string.Join(", ", resolution.Missing.Select(Path.GetFileName)) + ".";
        Notice.Show(text, "Change…", () => SelectedNavIndex = NavigationProfile.DbcManagerIndex);
    }

    /// <summary>Per-database matching options as chosen in the DBC Manager.</summary>
    private DbcDecoderOptions OptionsFor(DbcDatabase database)
    {
        var state = _dbcOptions.GetValueOrDefault(database.Name, new DbcOptionsState(false, 0));
        return new DbcDecoderOptions(
            state.MatchByPgn,
            state.ChannelIndex > 0 ? state.ChannelIndex - 1 : null);
    }

    /// <summary>Claims the loaded frames for an export (blocks imports/removals so the frame storage cannot be
    /// disposed while it is read in the background). Pair every successful call with <see cref="EndAiExport"/>.</summary>
    public AiTraceContextInput? TryBeginAiExport()
    {
        if (_traceImportRunning || _frames.Count == 0) return null;
        var input = CreateAiTraceContextInput();
        IsAiExporting = true;
        _traceImportRunning = true;
        OnPropertyChanged(nameof(IsAiExporting));
        OnPropertyChanged(nameof(CanExportForAi));
        OnPropertyChanged(nameof(CanCancelAiExport));
        _cancelAiExportCommand?.RaiseCanExecuteChanged();
        return input;
    }

    /// <summary>Claims the loaded frames and captures lightweight UI-thread state for background AI export prep.
    /// Pair every successful call with <see cref="EndAiExport"/>.</summary>
    public (AiExportSnapshot Snapshot, CancellationTokenSource Cancellation)? TryBeginAiExportBackground()
    {
        if (_traceImportRunning || _frames.Count == 0) return null;
        var snapshot = CaptureAiExportSnapshot();
        var cancellation = new CancellationTokenSource();
        _aiExportCancellation = cancellation;
        IsAiExporting = true;
        _traceImportRunning = true;
        BusyText = "Preparing AI context document…";
        BusyProgressPercent = null;
        IsBusy = true;
        OnPropertyChanged(nameof(IsAiExporting));
        OnPropertyChanged(nameof(CanExportForAi));
        OnPropertyChanged(nameof(CanCancelAiExport));
        _cancelAiExportCommand?.RaiseCanExecuteChanged();
        return (snapshot, cancellation);
    }

    public void ReportAiExportProgress(string stage, double? percent)
    {
        if (!IsAiExporting) return;
        BusyText = string.IsNullOrWhiteSpace(stage) ? "Writing AI context document…" : $"Export for AI: {stage}…";
        BusyProgressPercent = percent is { } value ? Math.Clamp(value, 0, 100) : null;
    }

}
