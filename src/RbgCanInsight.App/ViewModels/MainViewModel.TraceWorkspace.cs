using RbgCanInsight.App.Localization;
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
    /// <summary>Stops the status-expiry timer so it cannot tick after the window is closed.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _sourceStatisticsBlocked = true;
        _sourceStatisticsGeneration++;
        _sourceStatisticsJobs.CancelAll();
        if (_statusExpiryTimer is { } timer)
        {
            _statusExpiryTimer = null;
            timer.Tick -= OnStatusExpiryTick;
            if (timer.Dispatcher.CheckAccess())
                timer.Stop();
            else
                timer.Dispatcher.BeginInvoke(new Action(timer.Stop));
        }
    }

    /// <summary>Physical identity of a frame from the current immutable import.
    /// A validated single-file import is Logger 1 even without a merged-session
    /// source index. Invalid frame indices never become valid source evidence.</summary>
    public int CurrentFrameSourceAt(int frameIndex)
    {
        if ((uint)frameIndex >= (uint)_framesSnapshot.Count) return -1;
        return _traceSourceIndex is { } index
            ? index.SourceAt(frameIndex)
            : !string.IsNullOrWhiteSpace(CurrentTracePhysicalPath) ? 0 : -1;
    }

    private static Func<int, int>? BuildAnalysisSourceAt(
        IReadOnlyList<CanFrame> frames,
        TraceSessionSourceIndex? sourceIndex,
        string singleSourcePath)
    {
        if (sourceIndex is not null) return sourceIndex.SourceAt;
        if (frames.Count == 0 || string.IsNullOrWhiteSpace(singleSourcePath)) return null;
        var count = frames.Count;
        return frameIndex => (uint)frameIndex < (uint)count ? 0 : -1;
    }

    private static bool HasTimingWarning(MessageStatisticsRow row) =>
        row.FrameCount >= 3 &&
        row.AveragePeriodMilliseconds > 0 &&
        row.MaxPeriodMilliseconds > row.AveragePeriodMilliseconds * 2.5;

    /// <summary>Source files (trace(s), DBC(s), catalogs, mapping) currently loaded, for a configuration's file references.
    /// Reads and hashes files: call off the UI thread.</summary>
    /// <summary>The root folder, id and split files (relative to the root) of an imported log session, for project and
    /// configuration references. Null for a key that is not part of the loaded workspace.</summary>
    public Analysis.Projects.ProjectSessionSource? ResolveProjectSession(string sessionKey)
    {
        if (!SessionReferenceKey.TryParse(sessionKey, out var root, out var id)) return null;
        var session = _traceSourceSummaries
            .FirstOrDefault(info => string.Equals(info.Path, sessionKey, StringComparison.Ordinal))?.LogSession;
        if (session is null) return null;
        return new Analysis.Projects.ProjectSessionSource(root, id, [.. session.Files.Select(file => file.Entry.RelativePath)]);
    }

    public IReadOnlyList<NativeFileReference> CaptureConfigurationSources(string configurationDirectory,
        ICollection<string>? unreadable = null)
    {
        var references = new List<NativeFileReference>();
        void Add(string kind, string? path)
        {
            if (SessionReferenceKey.IsSessionKey(path))
            {
                try
                {
                    if (ResolveProjectSession(path!) is { } source)
                        references.Add(NativeSourceReferenceChecker.DescribeSession(
                            source.RootFolder, source.SessionId, source.RelativeFiles, configurationDirectory));
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
                {
                    unreadable?.Add(path!); // no reference can be recorded; the caller says so
                }

                return;
            }

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
            try { references.Add(NativeSourceReferenceChecker.Describe(kind, path, configurationDirectory)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                unreadable?.Add(path); // no reference can be recorded; the caller says so
            }
        }
        var traces = _traceWorkspacePaths.Count > 0 ? _traceWorkspacePaths.ToArray() : [_tracePath];
        foreach (var path in traces.Distinct(StringComparer.OrdinalIgnoreCase)) Add(NativeSourceReferenceChecker.KindTrace, path);
        foreach (var path in _databasePaths.Values.Distinct(StringComparer.OrdinalIgnoreCase)) Add(NativeSourceReferenceChecker.KindDbc, path);
        foreach (var path in Mapping.CatalogPaths.Distinct(StringComparer.OrdinalIgnoreCase)) Add(NativeSourceReferenceChecker.KindCatalog, path);
        Add(NativeSourceReferenceChecker.KindMapping, Mapping.LastMapPath);
        return references;
    }

    /// <summary>Filters, frame markers, shared cursor and active view as they are now (UI-thread state, cheap).</summary>
    public NativeAnalysisExtras CaptureConfigurationState(IReadOnlyList<NativeFileReference> sources, out int markersOmitted)
    {
        var markers = Trace.MarkedFrames
            .Select(marker => new NativeMarker(marker.TimestampNanoseconds, marker.Category.ToString()))
            .ToArray();
        markersOmitted = Math.Max(0, markers.Length - 5000);
        return new NativeAnalysisExtras(
            Sources: sources,
            Filters: new NativeTraceFilters(
                string.IsNullOrEmpty(Trace.SearchText) ? null : Trace.SearchText,
                string.IsNullOrEmpty(Trace.RuleText) ? null : Trace.RuleText,
                string.IsNullOrEmpty(Signals.SearchText) ? null : Signals.SearchText),
            Markers: markers.Take(5000).ToArray(),
            Cursors: PlotCursorNanoseconds > 0 ? new NativeCursors(PlotCursorNanoseconds) : null,
            View: new NativeViewState(null, SelectedNavIndex, null));
    }

    /// <summary>Checks the saved source files against the files on disk / already open and returns one line per problem.
    /// Reads and hashes files: call off the UI thread. A modified or missing file is reported, never silently ignored.</summary>
    public IReadOnlyList<NativeFileCheck> CheckConfigurationSources(NativeAnalysisExtras extras, string configurationDirectory)
    {
        var open = new List<string>(_databasePaths.Values);
        open.AddRange(_traceWorkspacePaths);
        if (!string.IsNullOrWhiteSpace(_tracePath)) open.Add(_tracePath);
        open.AddRange(Mapping.CatalogPaths);
        return NativeSourceReferenceChecker.Check(extras.SourceList, [configurationDirectory], open);
    }

    /// <summary>Applies the saved filters, markers and shared cursor to the loaded recording. Filters are applied as saved;
    /// markers only where a frame with exactly that timestamp exists. Returns a short summary for the status line.</summary>
    public string ApplyConfigurationState(NativeAnalysisExtras extras)
    {
        var parts = new List<string>();
        if (extras.Filters is { } filters)
        {
            if (filters.TraceSearchText is not null) Trace.SearchText = filters.TraceSearchText;
            if (filters.TraceRuleText is not null) Trace.RuleText = filters.TraceRuleText;
            if (filters.SignalsSearchText is not null) Signals.SearchText = filters.SignalsSearchText;
            parts.Add("filters restored");
        }
        if (extras.MarkerList.Count > 0)
        {
            var wanted = extras.MarkerList
                .Select(marker => Enum.TryParse<MarkerCategory>(marker.Category, out var category)
                    ? (marker.TimestampNanoseconds, category)
                    : ((long, MarkerCategory)?)null)
                .Where(item => item is not null).Select(item => item!.Value).ToArray();
            var applied = Trace.RestoreMarkers(wanted);
            parts.Add($"{applied:N0} of {extras.MarkerList.Count:N0} marker(s) restored" +
                (applied < extras.MarkerList.Count ? " (the rest have no frame at that exact time in this recording)" : string.Empty));
        }
        if (extras.Cursors?.CursorANanoseconds is { } cursor && cursor > 0)
        {
            PlotCursorNanoseconds = cursor;
            parts.Add("cursor restored");
        }
        return string.Join("; ", parts);
    }

    /// <summary>Opens a folder of logger files and lets the user pick log sessions (see <c>SessionFolderWorkflow</c>).</summary>
    public AsyncCommand OpenSessionFolderCommand => _openSessionFolderCommand ??=
        new AsyncCommand(async () =>
        {
            ClearStaleStatus();
            if (_traceImportRunning) return;
            await Sessions.SessionFolderWorkflow.RunAsync(this);
        }, () => !_traceImportRunning);

    /// <summary>Scans a folder for log sessions while showing the busy indicator.</summary>
    public async Task<LogDiscoveryResult> DiscoverSessionsAsync(string folder)
    {
        IsBusy = true;
        BusyText = "Looking for log sessions…";
        try { return await Task.Run(() => LogSessionDiscovery.DiscoverAsync(folder)); }
        finally { IsBusy = false; }
    }

    /// <summary>Opens the synthetic demo capture, its DBC and its CDD that ship next to the application.</summary>
    public AsyncCommand OpenDemoCommand => _openDemoCommand ??= new AsyncCommand(OpenDemoAsync);

    public async Task OpenDemoAsync()
    {
        ClearStaleStatus();
        var navToken = _autoNavigation.Begin();
        var demo = DemoLocator.Find();
        if (demo is null)
        {
            Notice.Show(DemoLocator.MissingMessage);
            return;
        }

        await LoadTraceAsync(demo.TracePath);
        if (_loadedFrames is null || !string.Equals(_tracePath, demo.TracePath, StringComparison.OrdinalIgnoreCase)) return;
        await LoadDbcAsync([demo.DbcPath]);
        // The synthetic CDD names the DIDs, routine, DTC and sessions the demo's UDS conversations use.
        if (demo.CddPath is not null)
            await Mapping.LoadCatalogsAsync([demo.CddPath]);
        // Only jump to Trace if nobody navigated while the demo was loading.
        if (_autoNavigation.CanSwitch(navToken))
            SelectedNavIndex = NavigationProfile.TraceIndex;
    }

    public AsyncCommand OpenTraceCommand => _openTraceCommand ??= new AsyncCommand(async () =>
    {
        ClearStaleStatus();
        var dialog = new RbgCanInsight.App.Common.SeamOpenFileDialog
        {
            Filter = TraceImporter.FileDialogFilter,
            Title = UiText.Message("Open CAN trace (select several files to open them as one session)"),
            Multiselect = true
        };
        if (dialog.ShowDialog() == true)
        {
            if (dialog.FileNames.Length > 1)
            {
                if (TraceMergeModeDialog.Ask(System.Windows.Application.Current?.MainWindow, dialog.FileNames.Length) is { } mode)
                    await LoadTraceSessionWithRememberedDbcAsync(dialog.FileNames, mode);
                return;
            }

            await LoadTraceWithRememberedDbcAsync(dialog.FileName);
        }
    });

    /// <summary>Opens one trace but keeps only the frames inside a time window the user types; the banner says it is partial.</summary>
    public AsyncCommand OpenTraceWindowCommand => _openTraceWindowCommand ??= new AsyncCommand(async () =>
    {
        if (_traceImportRunning) return;
        var dialog = new RbgCanInsight.App.Common.SeamOpenFileDialog
        {
            Filter = TraceImporter.FileDialogFilter,
            Title = UiText.Message("Open CAN trace (time window only)")
        };
        if (dialog.ShowDialog() != true) return;
        if (TraceWindowDialog.Ask(System.Windows.Application.Current?.MainWindow) is not { } window) return;
        _pendingLoadWindow = window;
        await LoadTraceWithRememberedDbcAsync(dialog.FileName);
    });

    /// <summary>Add more logs to the existing workspace without losing its current source list.
    /// The collection is reimported as one session; huge source logs may take time.</summary>
    public AsyncCommand AddTraceFilesCommand => _addTraceFilesCommand ??= new AsyncCommand(async () =>
    {
        if (_traceImportRunning) return;
        var dialog = new RbgCanInsight.App.Common.SeamOpenFileDialog
        {
            Title = UiText.Message("Add CAN traces to the current workspace"),
            Filter = TraceImporter.FileDialogFilter,
            Multiselect = true
        };
        if (dialog.ShowDialog() != true) return;
        var paths = _traceWorkspacePaths.Concat(dialog.FileNames)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (paths.Length == _traceWorkspacePaths.Count)
        {
            StatusText = "All selected trace files are already in this workspace.";
            return;
        }
        var mode = _traceWorkspacePaths.Count > 1 ? _traceWorkspaceMode
            : paths.Length > 1
                ? TraceMergeModeDialog.Ask(System.Windows.Application.Current?.MainWindow, paths.Length)
                : TraceMergeMode.ByTime;
        if (mode is not { } chosen) return;
        await LoadTraceSessionWithRememberedDbcAsync(paths, chosen);
    });

    /// <summary>Prevent stale pages referencing a removed physical logger
    /// from being silently overwritten by the currently displayed recording.</summary>
    public bool IsNotebookSourceAvailable(string sourcePath) =>
        _traceWorkspacePaths.Contains(sourcePath, StringComparer.OrdinalIgnoreCase);

    /// <summary>Snapshot the current Trace-grid recipe, never the CAN frame
    /// payloads. A source is identified by its exact imported path, not its
    /// display name or channel ID.</summary>
    public TraceNotebookPage? CaptureCurrentTraceNotebook(string title, string notes,
        string? id = null)
    {
        if (_frames.Count == 0 || _traceImportRunning)
        {
            StatusText = "Load and finish importing a trace before creating an analysis tab.";
            return null;
        }
        string? sourcePath = _activeTraceWorkspacePath;
        if (_traceSourceIndex is { } index &&
            Trace.FocusedSourceToken is var focus && focus >= 0 && focus < index.SourceCount)
            sourcePath = index.Paths[focus];
        return TraceNotebookPages.Normalize(new TraceNotebookPage(
            id ?? Guid.NewGuid().ToString("N"), title, Trace.AppliedQuery,
            Trace.ViewModeIndex, Trace.TimeDisplayModeIndex, sourcePath, notes));
    }

    /// <summary>Apply one saved Trace recipe. A stale or missing physical
    /// source is rejected, never silently replaced by similarly named logs.
    /// This is a Trace-only view, not an independent UDS/DBC dataset.</summary>
    public bool TryActivateTraceNotebook(TraceNotebookPage page)
    {
        if (_frames.Count == 0 || _traceImportRunning)
        {
            StatusText = "Load a complete trace before opening saved analysis tabs.";
            return false;
        }
        if (page.SourcePath is null)
        {
            if (_activeTraceWorkspacePath is not null && _traceWorkspacePaths.Count > 1)
            {
                StatusText = "Select All traces in the source explorer before opening a combined analysis tab.";
                return false;
            }
            Trace.ApplyNotebookView(page.Query, page.ViewModeIndex, page.TimeDisplayModeIndex);
        }
        else if (_traceSourceIndex is { } index)
        {
            var source = TraceNotebookPages.FindSource(page.SourcePath, index.Paths);
            if (source < 0)
            {
                StatusText = $"Analysis '{page.Title}' references a missing recording. Select a valid source; no other file was substituted.";
                return false;
            }
            Trace.ApplyNotebookView(page.Query, page.ViewModeIndex, page.TimeDisplayModeIndex,
                source, i => index.SourceAt(i) == source, SourceDisplayName.Label(index.Paths[source]));
        }
        else if (string.Equals(page.SourcePath, _tracePath, StringComparison.OrdinalIgnoreCase))
        {
            // The exact physical recording is already open independently.
            Trace.ApplyNotebookView(page.Query, page.ViewModeIndex, page.TimeDisplayModeIndex);
        }
        else
        {
            StatusText = $"Analysis '{page.Title}' requires its original recording. Return to All traces to restore it.";
            return false;
        }
        // A notebook opened inside Data Studio should not force the user back
        // to the technical Trace view, which breaks the guided workflow.
        if (SelectedNavIndex != DataStudioNavIndex)
            SelectedNavIndex = 1;
        StatusText = $"Analysis tab '{page.Title}' restored (Trace only; other workspaces unchanged).";
        return true;
    }

    /// <summary>Workspace source a Trace row (by its combined frame index) was recorded in; null when unknown.</summary>
    public string? SourcePathOfFrame(int frameIndex) =>
        TraceSourceListing.ResolveSource(_traceWorkspacePaths, FramePathAt(frameIndex));

    /// <summary>Workspace source a decoded signal was recorded in; null for derived or unknown signals.</summary>
    public string? SourcePathOfSignal(SignalTimeline timeline) =>
        TraceSourceListing.ResolveSource(_traceWorkspacePaths, Signals.SourceRefOf(timeline).SourcePath);

    public AsyncCommand UndoSourceRemovalCommand => _undoSourceRemovalCommand ??=
        new AsyncCommand(UndoSourceRemovalAsync, () => CanUndoSourceRemoval);

    private void RaiseUndoStateChanged()
    {
        OnPropertyChanged(nameof(CanUndoSourceRemoval));
        _undoSourceRemovalCommand?.RaiseCanExecuteChanged();
    }

    private void ReleaseUndoSnapshot(bool dismissNotice)
    {
        var undo = _undo;
        _undo = null;
        if (undo is null) return;
        if (undo.Loaded is { } frames && !ReferenceEquals(frames, _loadedFrames))
            frames.Dispose();
        undo.Loaded = null;
        RaiseUndoStateChanged();
        if (dismissNotice && undo.NoticeShown) Notice.Dismiss();
    }

    private string? FramePathAt(int frameIndex) =>
        _traceSourceIndex?.TryLocate(frameIndex, out var location) == true ? location.Path : CurrentTracePhysicalPath;

    /// <summary>Removes one or more source files (a whole session counts as one source) from the workspace and
    /// everything that depended on them, then offers Undo in a notice. Removing the last file clears the
    /// workspace. Returns false when nothing was removed.</summary>
    public async Task<bool> RemoveTraceSourcesAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return false;
        if (_traceImportRunning)
        {
            StatusText = "Finish the current trace import first.";
            return false;
        }

        try
        {
            return await RemoveTraceSourcesCoreAsync(paths);
        }
        catch (Exception exception)
        {
            FileLog.Error("RemoveTraceSources", exception);
            _internalReload = false;
            StatusText = $"Removing files failed: {exception.Message}";
            return false;
        }
    }

    private async Task<bool> RemoveTraceSourcesCoreAsync(IReadOnlyList<string> paths)
    {
        var removed = TraceSourceRemoval.Removable(_traceWorkspacePaths, paths);
        if (removed.Count == 0) return false;
        var remaining = TraceSourceRemoval.Remaining(_traceWorkspacePaths, removed);

        // A previous removal's notice (with its Undo button) must not outlive its snapshot, even if this one fails.
        ReleaseUndoSnapshot(dismissNotice: true);
        var undo = new SourceRemovalUndo
        {
            Loaded = _loadedFrames,
            Frames = _frames,
            Health = _traceImportHealth,
            Bus = BusFrames,
            Fingerprint = _traceSourceFingerprint,
            SourceIndex = _traceSourceIndex,
            Summaries = _traceSourceSummaries,
            TraceName = TraceName,
            TracePath = _tracePath,
            WorkspacePaths = _traceWorkspacePaths.ToArray(),
            Mode = _traceWorkspaceMode,
            ActivePath = _activeTraceWorkspacePath,
            Removed = removed.ToArray(),
            RemovedNames = removed.Select(path => _traceSourceLabels.GetValueOrDefault(path) ?? SourceDisplayName.Label(path)).ToArray(),
            Plots = Signals.SnapshotPlotted(),
            Selected = Signals.SnapshotSelected(),
            Watches = WatchSignals.Select(row => Signals.SourceRefOf(row.Series.Timeline)).ToArray(),
            Derived = Signals.SnapshotDerived(),
            Markers = Trace.CaptureExactMarkers(),
            Pages = Notebook.SnapshotForSession(),
            ActiveNotebookId = Notebook.ActiveId
        };
        undo.SurvivingMarkers = undo.Markers
            .Where(marker => !TraceSourceRemoval.IsRemoved(FramePathAt(marker.FrameIndex), removed))
            .Select(marker => (marker.Frame, marker.Category)).ToArray();

        var generationBefore = _importGeneration;
        if (remaining.Count == 0)
            await ClearLoadedTraceAsync();
        else
        {
            _internalReload = true;
            try
            {
                await LoadTraceSessionAsync(remaining, _traceWorkspaceMode);
            }
            finally
            {
                _internalReload = false;
            }
        }

        if (_importGeneration == generationBefore)
        {
            // The reload failed and the previous data is still loaded; nothing was removed.
            _retainedFrames?.Dispose();
            _retainedFrames = null;
            return false;
        }

        undo.Loaded = remaining.Count == 0 ? undo.Loaded : _retainedFrames;
        _retainedFrames = null;
        // Captured AFTER the reload this removal caused, so Undo never invalidates itself.
        undo.Generation = _importGeneration;

        var plotsApplied = Signals.SetPlottedSeries(undo.Plots, undo.Selected);
        // Derived values are plain computed samples: re-add them only when every input signal survived and the
        // merge mode cannot have shifted any clock (a single remaining file never shifts).
        var clocksStable = remaining.Count <= 1 || _traceWorkspaceMode == TraceMergeMode.ByTime;
        var derivedKept = undo.Derived.Where(item => clocksStable && item.Inputs.Count > 0 &&
            Signals.ResolveSeries(item.Inputs).All(series => series is not null)).ToArray();
        Signals.RestoreDerivedSignals(derivedKept);
        var watchSeries = Signals.ResolveSeries(undo.Watches);
        RestoreWatchRows(watchSeries);
        var markersApplied = Trace.RestoreMarkersByFrame(undo.SurvivingMarkers);
        var tabsDropped = remaining.Count == 0 ? undo.Pages.Count : Notebook.RemoveForSources(removed);
        if (remaining.Count == 0) Notebook.ClearForNewDataset();

        var impact = new SourceRemovalImpact(
            Sources: removed.Count,
            Plots: TraceSourceRemoval.Lost(undo.Plots.Count, plotsApplied),
            Watches: TraceSourceRemoval.Lost(undo.Watches.Count, watchSeries.Count(series => series is not null)),
            DerivedSignals: TraceSourceRemoval.Lost(undo.Derived.Count, derivedKept.Length),
            Markers: TraceSourceRemoval.Lost(undo.Markers.Count, markersApplied),
            AnalysisTabs: tabsDropped);

        _undo = undo;
        undo.NoticeShown = true;
        var text = impact.Describe(undo.RemovedNames);
        StatusText = text;
        Notice.Show(text, "Undo", () => _ = UndoSourceRemovalAsync(),
            onClosed: () => { if (ReferenceEquals(_undo, undo)) ReleaseUndoSnapshot(dismissNotice: false); });
        RaiseUndoStateChanged();
        return true;
    }

    /// <summary>Closes every open file. Same service as removing sources (and likewise undoable).</summary>
    public Task<bool> ClearTraceWorkspaceAsync() => RemoveTraceSourcesAsync(_traceWorkspacePaths.ToArray());

    /// <summary>Empties the loaded trace in place (no disk access). The previous frame storage stays with the
    /// undo snapshot; the generation counter advances like any other commit of loaded data.</summary>
    private async Task ClearLoadedTraceAsync()
    {
        _traceImportRunning = true;
        _sourceStatisticsBlocked = true;
        IsBusy = true;
        BusyText = "Closing files…";
        try
        {
            await CancelAndDrainSourceStatisticsAsync();
            await DataStudio.CancelAndInvalidateAggregatesAsync();
            _loadedFrames = null;
            _frames = [];
            Common.KeepSelectedRow.NewRecording();
            _framesSnapshot = [];
            _analysisSourceAt = null;
            lock (_sharedPrescanLock) { _sharedPrescan = null; } // drops the reference to the previous frames
            _traceImportHealth = null;
            BusFrames = new BusFrameCollection();
            _traceSourceFingerprint = null;
            _traceSourceIndex = null;
            _traceSourceSummaries = [];
            _traceWorkspacePaths.Clear();
            _activeTraceWorkspacePath = null;
            _tracePath = string.Empty;
            TraceName = string.Empty;
            _importGeneration++;
            RaiseTraceStateChanged();
            RefreshTraceWorkspaceEntries();
            await RebuildAnalysisAsync();
            StatusText = "All files closed.";
        }
        finally
        {
            _traceImportRunning = false;
            IsBusy = false;
            _sourceStatisticsBlocked = _disposed;
        }
    }

    private void RestoreWatchRows(IReadOnlyList<PlotSeriesViewModel?> series)
    {
        WatchSignals.Clear();
        foreach (var item in series.Where(item => item is not null))
        {
            var row = new WatchSignalRow(item!);
            row.Update(PlotCursorNanoseconds);
            WatchSignals.Add(row);
        }
    }

    private void RaiseTraceStateChanged()
    {
        OnPropertyChanged(nameof(CanShowPerLoggerStatistics));
        OnPropertyChanged(nameof(ImportHealth));
        OnPropertyChanged(nameof(ImportHealthSummary));
        OnPropertyChanged(nameof(ImportChannelRows));
        OnPropertyChanged(nameof(ImportIssueRows));
        OnPropertyChanged(nameof(Frames));
    }

    /// <summary>Takes the last removal back from the retained in-memory data (no re-import). Refused once a newer
    /// import changed the loaded data or the notice has gone away.</summary>
    private async Task UndoSourceRemovalAsync()
    {
        var undo = _undo;
        if (undo is null || _traceImportRunning) return;
        if (undo.Generation != _importGeneration || undo.Loaded is null)
        {
            ReleaseUndoSnapshot(dismissNotice: true);
            StatusText = "Undo is no longer possible: a newer trace replaced the data.";
            return;
        }

        _undo = null; // claimed: closing the notice must not release what is being restored
        RaiseUndoStateChanged();
        _traceImportRunning = true;
        _sourceStatisticsBlocked = true;
        IsBusy = true;
        BusyText = "Restoring removed files…";
        var replaced = _loadedFrames;
        var swapped = false;
        try
        {
            await CancelAndDrainSourceStatisticsAsync();
            await DataStudio.CancelAndInvalidateAggregatesAsync();
            _loadedFrames = undo.Loaded;
            swapped = true;
            _frames = undo.Frames;
            Common.KeepSelectedRow.NewRecording();
            _framesSnapshot = undo.Frames;
            _analysisSourceAt = BuildAnalysisSourceAt(undo.Frames, undo.SourceIndex, undo.TracePath);
            lock (_sharedPrescanLock) { _sharedPrescan = null; } // drops the reference to the previous frames
            _traceImportHealth = undo.Health;
            BusFrames = undo.Bus;
            _traceSourceFingerprint = undo.Fingerprint;
            _traceSourceIndex = undo.SourceIndex;
            _traceSourceSummaries = undo.Summaries;
            _traceWorkspacePaths.Clear();
            _traceWorkspacePaths.AddRange(undo.WorkspacePaths);
            _traceWorkspaceMode = undo.Mode;
            _activeTraceWorkspacePath = undo.ActivePath;
            _tracePath = undo.TracePath;
            TraceName = undo.TraceName;
            _importGeneration++;
            RaiseTraceStateChanged();
            RefreshTraceWorkspaceEntries();
            await RebuildAnalysisAsync();

            Signals.SetPlottedSeries(undo.Plots, undo.Selected);
            Signals.RestoreDerivedSignals(undo.Derived);
            RestoreWatchRows(Signals.ResolveSeries(undo.Watches));
            Trace.RestoreExactMarkers(undo.Markers);
            var identity = undo.WorkspacePaths.ToDictionary(path => path, path => path, StringComparer.OrdinalIgnoreCase);
            Notebook.RestoreFromSession(undo.Pages, undo.ActiveNotebookId, identity);
            StatusText = $"Restored {StatusFormat.Count(undo.RemovedNames.Length, "removed file", "removed files")} with their plots, watches and markers.";
            Notice.Show(StatusText);
        }
        catch (Exception exception)
        {
            StatusText = "Could not restore the removed files: " + exception.Message;
            FileLog.Error("UndoSourceRemoval", exception);
        }
        finally
        {
            if (swapped && !ReferenceEquals(replaced, undo.Loaded)) replaced?.Dispose();
            _traceImportRunning = false;
            IsBusy = false;
            _sourceStatisticsBlocked = _disposed;
            RaiseUndoStateChanged();
            if (!_disposed && _statisticsScope == "Per logger")
                _ = LoadSourceStatisticsAsync();
        }
    }

    /// <summary>Switch between all sources and a single source without discarding the other
    /// source references, filters, DBC catalogs or annotations. Frames are reloaded on demand.</summary>
    public async Task ActivateTraceWorkspaceEntryAsync(TraceWorkspaceEntry entry)
    {
        if (_traceImportRunning || _traceWorkspacePaths.Count == 0 || entry.IsCurrent) return;
        if (entry.Path is { } selected)
        {
            if (!_traceWorkspacePaths.Contains(selected, StringComparer.OrdinalIgnoreCase)) return;
            await LoadTraceCoreAsync(selected, null, _traceWorkspaceMode, preserveWorkspace: true,
                activeSourcePath: selected);
        }
        else
        {
            var sources = _traceWorkspacePaths.ToArray();
            await LoadTraceCoreAsync(sources[0], sources.Length > 1 ? sources : null,
                _traceWorkspaceMode, preserveWorkspace: true);
        }
    }

    private string? TraceSourceNameAt(int frameIndex)
    {
        var path = _traceSourceIndex?.TryLocate(frameIndex, out var location) == true
            ? location.Path : _tracePath;
        return _traceSourceLabels.GetValueOrDefault(path) ?? SourceDisplayName.Label(path);
    }

    /// <summary>Source frame positions are chronological after each source's
    /// stable timestamp sort, not raw file line numbers or BLF byte offsets.
    /// The merge may shift clocks or CAN channels; expose those transforms.</summary>
    private string? TraceSourceEvidenceAt(int frameIndex)
    {
        if (_traceSourceIndex?.TryLocate(frameIndex, out var source) == true)
            return SourceDisplayName.Location(source.Path) + Environment.NewLine +
                   $"Original sorted frame #{source.SourceFrameIndex + 1:N0}" + Environment.NewLine +
                   $"Applied timestamp shift {source.TimeShiftNanoseconds:+0;-0;0} ns · " +
                   $"channel offset {source.ChannelOffset:+0;-0;0}" + Environment.NewLine +
                   "Frame position is chronological, not a physical file byte offset.";
        return string.IsNullOrWhiteSpace(_tracePath) ? null :
            _tracePath + Environment.NewLine +
            $"Sorted imported frame #{frameIndex + 1:N0}";
    }

    private void RefreshTraceWorkspaceEntries()
    {
        TraceWorkspaceEntries.Clear();
        DashboardSources.Clear();
        _traceSourceLabels.Clear();
        if (_traceWorkspacePaths.Count > 1)
            TraceWorkspaceEntries.Add(new TraceWorkspaceEntry(null,
                $"All {_traceWorkspacePaths.Count} traces ({_traceWorkspaceMode})",
                _activeTraceWorkspacePath is null, false));
        var duplicateNames = _traceWorkspacePaths
            .GroupBy(SourceDisplayName.Label, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in _traceWorkspacePaths)
        {
            var name = SourceDisplayName.Label(path);
            var displayName = duplicateNames.Contains(name)
                ? $"{name} — {Path.GetFileName(SourceDisplayName.Folder(path))}" : name;
            _traceSourceLabels[path] = displayName;
            var isCurrent = (_traceWorkspacePaths.Count == 1 && _activeTraceWorkspacePath is null) ||
                string.Equals(path, _activeTraceWorkspacePath, StringComparison.OrdinalIgnoreCase);
            var summary = _traceSourceSummaries.FirstOrDefault(info =>
                string.Equals(info.Path, path, StringComparison.OrdinalIgnoreCase));
            var details = summary is null ? null :
                (summary.LogSession is { } logSession ? $"{logSession.FileCount} file(s) · " : "") +
                $"{summary.Frames:N0} frames · {summary.Channels} channels · {summary.Format}" +
                (summary.DurationSeconds is { } seconds ? $" · {seconds:N3} s" : "") +
                (summary.RequiresReview ? " · review import warnings" : "");
            TraceWorkspaceEntries.Add(new TraceWorkspaceEntry(path, displayName, isCurrent,
                true, details));
            // A single recording has no per-source summary: the loaded frames are that recording.
            var single = summary is null && _traceWorkspacePaths.Count == 1 && _frames.Count > 0;
            DashboardSources.Add(TraceSourceListing.Format(path, displayName,
                summary?.Format ?? (single ? Path.GetExtension(path).TrimStart('.').ToUpperInvariant() : null),
                summary?.Frames ?? (single ? _frames.Count : null),
                summary?.DurationSeconds ?? (single ? (_frames[^1].TimestampNanoseconds - _frames[0].TimestampNanoseconds) / 1e9 : null),
                summary?.Channels ?? (single ? _traceImportHealth?.Channels.Count : null)));
        }
        OnPropertyChanged(nameof(HasDashboardSources));
        OnPropertyChanged(nameof(HasMultipleTraceSources));
        OnPropertyChanged(nameof(CanCompareTraceSources));
        OnPropertyChanged(nameof(CanFocusTraceSource));
        OnPropertyChanged(nameof(CanOpenOriginalSource));
        OnPropertyChanged(nameof(HasTraceWorkspace));
        _removeAllTraceSourcesCommand?.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(TraceWorkspaceSummary));
        OnPropertyChanged(nameof(TraceWorkspacePaths));
        OnPropertyChanged(nameof(TraceWorkspaceMergeMode));
    }

    /// <summary>Navigate back to the exact sorted row of its original file.
    /// Re-checks frame bytes after reimport; a modified file cannot silently substitute evidence.</summary>
    public AsyncCommand OpenOriginalTraceSourceCommand => _openOriginalTraceSourceCommand ??=
        new AsyncCommand(async () =>
        {
            if (_traceImportRunning || _traceSourceIndex is null ||
                Trace.SelectedRow is not { } selected ||
                !_traceSourceIndex.TryLocate(selected.FrameIndex, out var original)) return;

            var combined = selected.Frame;
            var sourceTimestamp = checked(combined.TimestampNanoseconds - original.TimeShiftNanoseconds);
            var sourceChannel = checked(combined.Channel - original.ChannelOffset);
            await LoadTraceCoreAsync(original.Path, null, _traceWorkspaceMode,
                preserveWorkspace: true, activeSourcePath: original.Path);
            if (!string.Equals(_activeTraceWorkspacePath, original.Path, StringComparison.OrdinalIgnoreCase) ||
                (_traceSourceIndex is not null && !SourceDisplayName.IsSession(original.Path)))
            {
                StatusText = "Original source could not be reopened; previous snapshot was retained.";
                return;
            }
            if (_frames.Count <= original.SourceFrameIndex)
            {
                StatusText = "Original source changed: the expected frame no longer exists.";
                return;
            }
            var frame = _frames[original.SourceFrameIndex];
            bool matches = frame.TimestampNanoseconds == sourceTimestamp &&
                           frame.Channel == sourceChannel &&
                           frame.Identifier == combined.Identifier &&
                           frame.Flags == combined.Flags &&
                           frame.DataLength == combined.DataLength &&
                           frame.DeclaredDataLength == combined.DeclaredDataLength;
            if (matches)
            {
                for (var i = 0; i < frame.DataLength; i++)
                    if (frame.GetByte(i) != combined.GetByte(i)) { matches = false; break; }
            }
            if (!matches)
            {
                StatusText = "Original source differs from the merged snapshot. Frame navigation refused.";
                return;
            }
            Trace.SearchText = string.Empty;
            Trace.ClearFilterCommand.Execute(null);
            SelectedNavIndex = 1;
            Trace.JumpToFrameIndex(original.SourceFrameIndex);
            StatusText = $"Original frame {original.SourceFrameIndex + 1:N0} verified in {SourceDisplayName.Label(original.Path)}.";
        });

    /// <summary>Build a cross-file coverage matrix from the actual merged snapshot.
    /// Imports cannot replace/dispose that snapshot while the analysis is running.</summary>
    public async Task<TraceSourceCoverageReport?> BuildSourceCoverageAsync()
    {
        if (_traceImportRunning || _traceSourceIndex is not { SourceCount: > 1 } index)
        {
            StatusText = "Open the combined view of two or more traces before comparing source coverage.";
            return null;
        }
        _traceImportRunning = true;
        IsBusy = true;
        BusyText = "Comparing CAN identifiers across sources…";
        try
        {
            var snapshot = _frames;
            var mode = _traceWorkspaceMode;
            var report = await Task.Run(() => TraceSourceCoverage.Analyze(snapshot, index, mode));
            StatusText = $"Source comparison: {report.TotalIdentifiers:N0} bus/ID identities across {index.SourceCount} traces.";
            return report;
        }
        catch (Exception ex)
        {
            StatusText = StatusFormat.Failure("Source comparison", ex);
            return null;
        }
        finally
        {
            _traceImportRunning = false;
            IsBusy = false;
        }
    }

    public AsyncCommand LoadDbcCommand => _loadDbcCommand ??= new AsyncCommand(async () =>
    {
        ClearStaleStatus();
        var dialog = new RbgCanInsight.App.Common.SeamOpenFileDialog
        {
            Filter = "CAN databases (*.dbc;*.arxml)|*.dbc;*.arxml|DBC (*.dbc)|*.dbc|AUTOSAR ARXML (*.arxml)|*.arxml|All files (*.*)|*.*",
            Multiselect = true,
            Title = UiText.Message("Load CAN database")
        };
        if (dialog.ShowDialog() == true)
        {
            await LoadDbcAsync(dialog.FileNames);
        }
    });

}
