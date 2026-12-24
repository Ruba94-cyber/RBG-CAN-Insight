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
    public AsyncCommand SavePresetCommand => _savePresetCommand ??= new AsyncCommand(async () =>
    {
        var dialog = new RbgCanInsight.App.Common.SeamSaveFileDialog
        {
            Filter = "RBG CAN Insight preset (*.rbgpreset)|*.rbgpreset|JSON (*.json)|*.json",
            DefaultExt = ".rbgpreset",
            FileName = $"rbg-workspace-{DateTime.Now:yyyyMMdd-HHmmss}.rbgpreset",
            Title = UiText.Message("Save workspace preset")
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var preset = new WorkspacePreset(
            SelectedNavIndex,
            ThemeIndex,
            Trace.ViewModeIndex,
            Trace.PlaybackSpeed,
            Signals.PlaybackSpeed,
            Signals.PlotTimeWindowSeconds,
            ByteMatrix.PlaybackSpeed,
            Mapping.StatusFilterIndex,
            WatchSignals.Select(row => row.Series.Timeline.Key).ToArray());
        await File.WriteAllTextAsync(dialog.FileName, JsonSerializer.Serialize(preset, new JsonSerializerOptions { WriteIndented = true }));
        PresetLibraryStore.Remember(Path.GetFileNameWithoutExtension(dialog.FileName), dialog.FileName);
        RefreshPresetLibrary();
        StatusText = $"Preset saved: {Path.GetFileName(dialog.FileName)}.";
    });

    /// <summary>Reloads the named preset library list from disk — called whenever the library
    /// window opens and after any save/load/remove so the list stays current.</summary>
    public void RefreshPresetLibrary()
    {
        PresetLibraryEntries.Clear();
        foreach (var entry in PresetLibraryStore.Load())
        {
            PresetLibraryEntries.Add(new PresetLibraryRowViewModel(entry));
        }

        OnPropertyChanged(nameof(HasPresetLibraryEntries));
    }

    public void RemovePresetLibraryEntry(string path)
    {
        PresetLibraryStore.Remove(path);
        RefreshPresetLibrary();
    }

    /// <summary>Loads a workspace preset by path directly — used by both the classic file dialog
    /// fallback and the named preset library.</summary>
    public async Task LoadPresetFileAsync(string path)
    {
        try
        {
            var preset = JsonSerializer.Deserialize<WorkspacePreset>(await File.ReadAllTextAsync(path));
            if (preset is null)
            {
                StatusText = "Preset file is empty.";
                return;
            }

            Trace.ViewModeIndex = preset.TraceViewModeIndex;
            ThemeIndex = preset.ThemeIndex;
            Trace.PlaybackSpeed = preset.TracePlaybackSpeed;
            Signals.PlaybackSpeed = preset.SignalPlaybackSpeed;
            Signals.PlotTimeWindowSeconds = preset.SignalWindowSeconds;
            ByteMatrix.PlaybackSpeed = preset.ByteMatrixPlaybackSpeed;
            Mapping.StatusFilterIndex = preset.MappingStatusFilterIndex;
            WatchSignals.Clear();
            foreach (var key in preset.WatchKeys)
            {
                var series = FindSeriesBySavedKey(key);
                if (series is null)
                {
                    continue;
                }

                var row = new WatchSignalRow(series);
                row.Update(PlotCursorNanoseconds);
                WatchSignals.Add(row);
            }

            SelectedNavIndex = preset.SelectedNavIndex;
            AnnounceRevealedView();
            PresetLibraryStore.Remember(Path.GetFileNameWithoutExtension(path), path);
            RefreshPresetLibrary();
            StatusText = $"Preset loaded: {Path.GetFileName(path)}.";
        }
        catch (Exception exception)
        {
            StatusText = StatusFormat.Failure("Preset load", exception);
            MessageBox.Show(exception.Message, "Preset not loaded", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// Unlike a workspace preset (UI state only), a session remembers which files were loaded —
    /// trace, DBC/ARXML, CDD/ODX and a reviewed DID map — plus filters, watch list and plotted
    /// signals, so reopening it re-loads everything instead of assuming the same files are
    /// already open.
    /// </summary>
    public AsyncCommand SaveSessionCommand => _saveSessionCommand ??= new AsyncCommand(async () =>
    {
        if (_frames.Count == 0 || _traceImportRunning)
        {
            StatusText = _traceImportRunning
                ? "Finish the current trace import before saving a session."
                : "Load a trace before saving a session.";
            return;
        }

        if (SessionPersistenceMessages.ContainsSession(_traceWorkspacePaths.Append(_tracePath)))
        {
            StatusText = "Saved sessions cannot store log sessions yet.";
            MessageBox.Show(SessionPersistenceMessages.SavedSessionFile, "Session not saved",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new RbgCanInsight.App.Common.SeamSaveFileDialog
        {
            Filter = "RBG CAN Insight session (*.rbgsession)|*.rbgsession|JSON (*.json)|*.json",
            DefaultExt = ".rbgsession",
            FileName = $"rbg-session-{DateTime.Now:yyyyMMdd-HHmmss}.rbgsession",
            Title = UiText.Message("Save analysis session")
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var sessionDir = Path.GetDirectoryName(Path.GetFullPath(dialog.FileName)) ?? string.Empty;
        string? MakeRelative(string? absolutePath) => string.IsNullOrWhiteSpace(absolutePath)
            ? null
            : Path.GetRelativePath(sessionDir, absolutePath);

        var dbcPaths = _databasePaths.Values.ToArray();
        var catalogPaths = Mapping.CatalogPaths.ToArray();
        var savedAnalysisTabs = Notebook.SnapshotForSession();

        var session = new SessionData(
            string.IsNullOrWhiteSpace(_tracePath) ? null : _tracePath,
            dbcPaths,
            catalogPaths,
            Mapping.LastMapPath,
            SelectedNavIndex,
            ThemeIndex,
            Trace.ViewModeIndex,
            Trace.PlaybackSpeed,
            Signals.PlaybackSpeed,
            Signals.PlotTimeWindowSeconds,
            ByteMatrix.PlaybackSpeed,
            Mapping.StatusFilterIndex,
            WatchSignals.Select(row => row.Series.Timeline.Key).ToArray(),
            Signals.AllSeries.Where(series => series.IsPlotted).Select(series => series.Timeline.Key).ToArray(),
            Trace.SearchText,
            Trace.RuleText,
            Signals.SearchText,
            Matrix.SearchText,
            ByteMatrix.FilterText,
            StatisticsSearchText,
            Mapping.SearchText,
            MakeRelative(_tracePath),
            dbcPaths.Select(path => Path.GetRelativePath(sessionDir, path)).ToArray(),
            catalogPaths.Select(path => Path.GetRelativePath(sessionDir, path)).ToArray(),
            MakeRelative(Mapping.LastMapPath),
            TraceWorkspacePaths,
            _traceWorkspacePaths.Select(MakeRelative).Select(p => p ?? string.Empty).ToArray(),
            _traceWorkspaceMode.ToString(),
            savedAnalysisTabs,
            Notebook.ActiveId,
            DataStudio.SectionIndex);

        try
        {
            await File.WriteAllTextAsync(dialog.FileName,
                JsonSerializer.Serialize(session, new JsonSerializerOptions { WriteIndented = true }));
            StatusText = $"Session saved: {Path.GetFileName(dialog.FileName)}.";
        }
        catch (Exception exception)
        {
            StatusText = StatusFormat.Failure("Session save", exception);
            MessageBox.Show(exception.Message, "Session save failed",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    });

    public AsyncCommand LoadSessionCommand => _loadSessionCommand ??= new AsyncCommand(async () =>
    {
        var dialog = new RbgCanInsight.App.Common.SeamOpenFileDialog
        {
            Filter = "RBG CAN Insight session (*.rbgsession)|*.rbgsession|JSON (*.json)|*.json|All files (*.*)|*.*",
            Title = UiText.Message("Load analysis session")
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        SessionData? session;
        try
        {
            session = JsonSerializer.Deserialize<SessionData>(await File.ReadAllTextAsync(dialog.FileName));
        }
        catch (Exception exception)
        {
            StatusText = StatusFormat.Failure("Session load", exception);
            MessageBox.Show(exception.Message, "Session not loaded", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (session is null)
        {
            StatusText = "Session file is empty.";
            return;
        }

        IsBusy = true;
        BusyText = "Restoring session…";
        try
        {
            var sessionDir = Path.GetDirectoryName(Path.GetFullPath(dialog.FileName)) ?? string.Empty;
            var missingFiles = new List<string>();

            string? ResolvePath(string? absolutePath, string? relativePath)
            {
                if (!string.IsNullOrWhiteSpace(absolutePath) && File.Exists(absolutePath))
                {
                    return absolutePath;
                }

                if (!string.IsNullOrWhiteSpace(relativePath))
                {
                    var byRelative = Path.GetFullPath(Path.Combine(sessionDir, relativePath));
                    if (File.Exists(byRelative))
                    {
                        return byRelative;
                    }
                }

                if (!string.IsNullOrWhiteSpace(absolutePath))
                {
                    var byName = Path.Combine(sessionDir, Path.GetFileName(absolutePath));
                    if (File.Exists(byName))
                    {
                        return byName;
                    }
                }

                return null;
            }

            var savedTraces = session.TracePaths is { Count: > 0 }
                ? session.TracePaths
                : string.IsNullOrWhiteSpace(session.TracePath) ? Array.Empty<string>() : new[] { session.TracePath! };
            var tracePaths = new List<string>();
            var resolvedTracePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < savedTraces.Count; i++)
            {
                var relative = session.TraceRelativePaths is { } rels && i < rels.Count
                    ? rels[i] : i == 0 ? session.TraceRelativePath : null;
                var resolved = ResolvePath(savedTraces[i], relative);
                if (resolved is not null)
                {
                    tracePaths.Add(resolved);
                    // The generic session loader may fall back to a file with
                    // the same basename. That is NOT enough to rebind a saved
                    // source-specific notebook. Only an existing exact path or
                    // the session's explicit relative path qualifies.
                    var exactAbsolute = File.Exists(savedTraces[i]) &&
                        string.Equals(Path.GetFullPath(savedTraces[i]), Path.GetFullPath(resolved),
                            StringComparison.OrdinalIgnoreCase);
                    var explicitRelative = !string.IsNullOrWhiteSpace(relative) &&
                        string.Equals(
                            Path.GetFullPath(Path.Combine(sessionDir, relative)), Path.GetFullPath(resolved),
                            StringComparison.OrdinalIgnoreCase);
                    if (exactAbsolute || explicitRelative)
                        resolvedTracePaths[savedTraces[i]] = resolved;
                }
                else missingFiles.Add(Path.GetFileName(savedTraces[i]));
            }
            if (tracePaths.Count > 0)
            {
                var mode = Enum.TryParse<TraceMergeMode>(session.TraceMergeMode, true, out var parsed)
                    ? parsed : TraceMergeMode.ByTime;
                await LoadTraceSessionAsync(tracePaths, mode);
            }

            var dbcRelativePaths = session.DbcRelativePaths;
            var dbcPaths = new List<string>();
            for (var i = 0; i < session.DbcPaths.Count; i++)
            {
                var relative = dbcRelativePaths is not null && i < dbcRelativePaths.Count ? dbcRelativePaths[i] : null;
                var resolved = ResolvePath(session.DbcPaths[i], relative);
                if (resolved is not null)
                {
                    dbcPaths.Add(resolved);
                }
                else
                {
                    missingFiles.Add(Path.GetFileName(session.DbcPaths[i]));
                }
            }

            if (dbcPaths.Count > 0)
            {
                await LoadDbcAsync(dbcPaths);
            }

            var catalogRelativePaths = session.CatalogRelativePaths;
            var catalogPaths = new List<string>();
            for (var i = 0; i < session.CatalogPaths.Count; i++)
            {
                var relative = catalogRelativePaths is not null && i < catalogRelativePaths.Count ? catalogRelativePaths[i] : null;
                var resolved = ResolvePath(session.CatalogPaths[i], relative);
                if (resolved is not null)
                {
                    catalogPaths.Add(resolved);
                }
                else
                {
                    missingFiles.Add(Path.GetFileName(session.CatalogPaths[i]));
                }
            }

            if (catalogPaths.Count > 0)
            {
                await Mapping.LoadCatalogsAsync(catalogPaths);
            }

            var mappingPath = ResolvePath(session.MappingPath, session.MappingRelativePath);
            if (mappingPath is not null)
            {
                await Mapping.LoadMapFileAsync(mappingPath);
            }
            else if (!string.IsNullOrWhiteSpace(session.MappingPath))
            {
                missingFiles.Add(Path.GetFileName(session.MappingPath));
            }

            ThemeIndex = session.ThemeIndex;
            Trace.ViewModeIndex = session.TraceViewModeIndex;
            Trace.PlaybackSpeed = session.TracePlaybackSpeed;
            Signals.PlaybackSpeed = session.SignalPlaybackSpeed;
            Signals.PlotTimeWindowSeconds = session.SignalWindowSeconds;
            ByteMatrix.PlaybackSpeed = session.ByteMatrixPlaybackSpeed;
            Mapping.StatusFilterIndex = session.MappingStatusFilterIndex;

            WatchSignals.Clear();
            foreach (var key in session.WatchKeys)
            {
                var series = FindSeriesBySavedKey(key);
                if (series is null)
                {
                    continue;
                }

                var row = new WatchSignalRow(series);
                row.Update(PlotCursorNanoseconds);
                WatchSignals.Add(row);
            }

            foreach (var key in session.PlottedKeys)
            {
                var series = FindSeriesBySavedKey(key);
                if (series is not null)
                {
                    series.IsPlotted = true;
                }
            }

            Trace.SearchText = session.TraceSearchText ?? string.Empty;
            Trace.ApplyFilterCommand.Execute(null);
            Trace.RuleText = session.TraceRuleText ?? string.Empty;
            // Restore named tabs only after all source paths were resolved and
            // the combined Trace snapshot was fully reconstructed.
            var notebookRestored = Notebook.RestoreFromSession(
                session.TraceNotebooks, session.ActiveTraceNotebookId, resolvedTracePaths);
            Signals.SearchText = session.SignalsSearchText ?? string.Empty;
            Matrix.SearchText = session.MatrixSearchText ?? string.Empty;
            ByteMatrix.FilterText = session.ByteMatrixFilterText ?? string.Empty;
            StatisticsSearchText = session.StatisticsSearchText ?? string.Empty;
            Mapping.SearchText = session.MappingSearchText ?? string.Empty;

            DataStudio.SectionIndex = Math.Clamp(session.DataStudioSectionIndex ?? 0,
                DataStudioViewModel.DataSection, DataStudioViewModel.CompareSection);
            SelectedNavIndex = session.SelectedNavIndex;
            AnnounceRevealedView();
            StatusText = (missingFiles.Count == 0
                ? $"Session restored: {Path.GetFileName(dialog.FileName)}"
                : $"Session restored with {missingFiles.Count} file(s) not found: {string.Join(", ", missingFiles)}") +
                (notebookRestored ? "" :
                    " · Active analysis tab not restored: original source unavailable or incompatible view.");
        }
        catch (Exception exception)
        {
            StatusText = StatusFormat.Failure("Session restore", exception);
            MessageBox.Show(exception.Message, "Session restore failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            IsBusy = false;
        }
    });

    /// <summary>Recipe of the current analysis (filters, tabs, section). Sources are described by the caller, off the UI thread.</summary>
    public StudioSavedAnalysis BuildStudioAnalysis(string name, IReadOnlyList<StudioSourceRef> sources) => new(
        StudioSavedAnalysisStore.CurrentSchemaVersion, Guid.NewGuid().ToString("N"), name, DateTime.UtcNow, sources,
        _traceWorkspaceMode.ToString(), Trace.SearchText, Trace.RuleText, Trace.ViewModeIndex, DataStudio.SectionIndex,
        Notebook.SnapshotForSession(), Notebook.ActiveId);

    public AsyncCommand CompareTraceCommand => _compareTraceCommand ??= new AsyncCommand(async () =>
    {
        if (_frames.Count == 0)
        {
            StatusText = "Load the base trace first.";
            return;
        }

        var dialog = new RbgCanInsight.App.Common.SeamOpenFileDialog
        {
            Filter = TraceImporter.FileDialogFilter,
            Title = UiText.Message("Open comparison CAN trace")
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        await CompareWithAsync(dialog.FileName);
    });

    private static long FirstTimestamp(IReadOnlyList<CanFrame> frames)
    {
        if (frames.Count == 0) return 0;
        var first = frames[0].TimestampNanoseconds;
        for (var i = 1; i < frames.Count; i++) if (frames[i].TimestampNanoseconds < first) first = frames[i].TimestampNanoseconds;
        return first;
    }

    /// <summary>Compares the loaded trace against the remembered reference trace without asking for a file.</summary>
    public AsyncCommand CompareWithReferenceCommand => _compareWithReferenceCommand ??= new AsyncCommand(async () =>
    {
        if (AppSettingsStore.LoadReferenceTracePath() is not { Length: > 0 } reference || !File.Exists(reference))
        {
            StatusText = "No reference trace is set. Use Compare trace… once to choose one.";
            return;
        }

        await CompareWithAsync(reference);
    });

    /// <summary>Compares the loaded (base) trace with another recording: per-identifier counts and
    /// rates, decoded signals, and a regression list of differences in timing, signal status and
    /// recorded diagnostics. The compared file is remembered as the stable reference.</summary>
    public async Task CompareWithAsync(string path, bool rememberAsReference = true)
    {
        if (_frames.Count == 0)
        {
            StatusText = "Load the base trace first.";
            return;
        }

        IsBusy = true;
        BusyText = "Comparing trace…";
        try
        {
            _lastComparePath = path;
            var compareFrames = new List<CanFrame>();
            await foreach (var frame in TraceImporter.ReadAsync(path))
            {
                compareFrames.Add(frame);
            }

            var compareStats = await Task.Run(() => TraceStatistics.Compute(compareFrames));
            BuildCompareRows(_statistics, compareStats);
            IReadOnlyList<SignalChangeReport>? compareReports = null;
            IReadOnlyList<SignalTimeline>? compareTimelinesBuilt = null;
            if (_decoders.Count > 0)
            {
                compareReports = await Task.Run(() =>
                {
                    var compareTimelines = SignalTimelineBuilder.Build(compareFrames, _decoders);
                    compareTimelinesBuilt = compareTimelines;
                    var dataFrames = compareFrames.Where(frame =>
                        !frame.IsError && !frame.Flags.HasFlag(CanFrameFlags.Remote));
                    var seenIdentifiers = dataFrames.Select(frame => frame.Identifier).ToHashSet();
                    var seenFrames = dataFrames
                        .Select(frame => (frame.Channel, frame.Identifier, frame.IsExtended)).ToHashSet();
                    return SignalChangeAnalyzer.Analyze(compareTimelines, _databases, seenIdentifiers,
                        seenFrameIdentities: seenFrames, activeDecoders: _decoders);
                });
                BuildSignalCompareRows(_reports, compareReports);
            }
            else
            {
                CompareSignalRows.Clear();
            }

            var catalogs = Mapping.Catalogs;
            var candidateDiagnostics = await Task.Run(() =>
                DiagnosticInsightAnalyzer.Analyze(UdsTransactionAnalyzer.Analyze(compareFrames, catalogs), catalogs));
            var alignment = ResolveCompareAlignment(path, _diagnosticSnapshot.Transactions, candidateDiagnostics.Transactions);
            var findings = TraceRegressionAnalyzer.Compare(
                _statistics, compareStats,
                compareReports is null ? null : _reports, compareReports,
                _diagnosticSnapshot, candidateDiagnostics,
                baselineTransactions: _diagnosticSnapshot.Transactions, candidateTransactions: candidateDiagnostics.Transactions,
                catalogs: catalogs,
                diagnosticDiffOptions: alignment is null ? null : new DiagnosticDiffOptions(Alignment: alignment));
            RegressionRows.Clear();
            foreach (var finding in findings) RegressionRows.Add(finding);
            var warnings = findings.Count(item => item.Severity == RegressionSeverity.Warning);
            RegressionSummary = findings.Count == 0
                ? $"No differences found against {Path.GetFileName(path)} (identifiers, timing, signals, diagnostics)."
                : $"{findings.Count:N0} difference(s) against {Path.GetFileName(path)} · {warnings:N0} warning(s). " +
                  "Differences describe what changed, not why.";

            _signalOverlayContext = compareTimelinesBuilt is null ? null : new SignalOverlayContext(
                _timelines, compareTimelinesBuilt, FirstTimestamp(_framesSnapshot), FirstTimestamp(compareFrames), Path.GetFileName(path));
            OnPropertyChanged(nameof(HasSignalOverlay));
            if (rememberAsReference) AppSettingsStore.SaveReferenceTracePath(path);
            OnPropertyChanged(nameof(HasReferenceTrace));
            CompareSummary = $"Compared with {Path.GetFileName(path)} · {CompareTraceRows.Count:N0} ID rows" +
                             (_decoders.Count > 0 ? $" · {CompareSignalRows.Count:N0} decoded signal rows" : string.Empty);
            SelectedNavIndex = 6;
        }
        catch (Exception exception)
        {
            StatusText = StatusFormat.Failure("Compare", exception);
            MessageBox.Show(exception.Message, "Compare failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>A changed alignment offset re-runs only the comparison (debounced while the user is typing).</summary>
    private async Task RerunCompareAfterAlignmentChangeAsync()
    {
        _alignmentDebounce?.Cancel();
        var cts = _alignmentDebounce = new System.Threading.CancellationTokenSource();
        try
        {
            await Task.Delay(700, cts.Token);
            await ApplyAnalysisInvalidationAsync(RbgCanInsight.Analysis.Insight.AnalysisSettingsSection.Alignment);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer keystroke.
        }
    }

    private TraceAlignmentResult? ResolveCompareAlignment(
        string path, IReadOnlyList<DiagnosticTransaction> baseline, IReadOnlyList<DiagnosticTransaction> candidate)
    {
        var project = RbgCanInsight.App.Projects.ProjectSession.Current;
        double? manual = null;
        var invalid = false;
        if (!string.IsNullOrWhiteSpace(_compareAlignOffsetText))
        {
            if (double.TryParse(_compareAlignOffsetText.Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsed)) manual = parsed;
            else invalid = true;
        }
        else if (TraceAlignmentStore.RememberedOffset(project, path) is { } remembered)
            manual = remembered / 1_000_000.0;
        var result = TraceAlignmentStore.Estimate(baseline, candidate, manual);
        if (result is null)
        {
            CompareAlignmentText = "Alignment: no shared diagnostic request to align on; times compared as recorded.";
            return null;
        }
        var saved = TraceAlignmentStore.Remember(project, path, result);
        if (saved) RbgCanInsight.App.Projects.ProjectSession.MarkDirty();
        CompareAlignmentText = $"Alignment: {result.OffsetNanoseconds / 1_000_000.0:F1} ms ({result.Method})" +
            (result.LowConfidence ? ", low confidence" : "") + (saved ? ", saved in project" : "") +
            (invalid ? " - the entered offset is not a number, estimate used" : "");
        return result;
    }

    public AsyncCommand ExportReportCommand => _exportReportCommand ??= new AsyncCommand(async () =>
    {
        if (_frames.Count == 0)
        {
            StatusText = "Load a trace before exporting an analysis report.";
            return;
        }

        if (_statisticsScope == "Per logger" && CanShowPerLoggerStatistics &&
            (_sourceStatisticsRows is null || IsSourceStatisticsLoading))
        {
            await LoadSourceStatisticsAsync();
            if (_sourceStatisticsRows is null)
            {
                StatusText = "Wait for per-logger statistics to finish before exporting the report.";
                return;
            }
        }

        var dialog = new RbgCanInsight.App.Common.SeamSaveFileDialog
        {
            Filter = "Analysis report package (*.zip)|*.zip",
            DefaultExt = ".zip",
            FileName = BuildExportBaseName("analysis-report").Replace(".csv", ".zip"),
            Title = UiText.Message("Export analysis report")
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            // Rendering the view to a bitmap touches UI elements, so it must happen on this
            // (UI) thread before handing off to the background thread for zip/file I/O.
            var screenshot = CaptureViewScreenshot?.Invoke();
            // Freeze the optional trigger result and its exact rule on the UI
            // thread. An in-progress evaluation must not mix two different
            // snapshots in the exported source evidence.
            var triggerSnapshot = Triggers.LastReport;
            var triggerRuleSnapshot = Triggers.LastEvaluatedRule;
            var sequenceSnapshot = Sequences.LastReport;
            var rawValueSnapshot = DbcValues.LastReport;
            var statisticsSnapshot = _allStatisticsRows.ToArray();
            var statisticsScopeSnapshot = StatisticsScope;
            var statisticsSummarySnapshot = StatisticsSummary;
            await Task.Run(() => WriteAnalysisReport(dialog.FileName, screenshot,
                triggerSnapshot, triggerRuleSnapshot, sequenceSnapshot, rawValueSnapshot,
                statisticsSnapshot, statisticsScopeSnapshot, statisticsSummarySnapshot));
            StatusText = $"Analysis report exported: {Path.GetFileName(dialog.FileName)}.";
        }
        catch (Exception exception)
        {
            StatusText = StatusFormat.Failure("Report export", exception);
            MessageBox.Show(exception.Message, "Report export failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    });

}
