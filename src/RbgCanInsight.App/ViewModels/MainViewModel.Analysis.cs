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
    public sealed record AiExportSnapshot(
        IReadOnlyList<CanFrame> Frames,
        TraceImportHealthSnapshot? Health,
        IReadOnlyList<string> Paths,
        IReadOnlyList<TraceSessionSourceSummary> SourceSummaries,
        IReadOnlyList<AiDbcInfo> Databases,
        DbcDatabase[] RawDatabases,
        IReadOnlyList<DidCatalog> Catalogs,
        RbgCanInsight.Analysis.Events.VehicleEventSettings VehicleEventSettings,
        IReadOnlyList<SignalTimeline> Timelines,
        Func<int, int>? SourceAt,
        string Version,
        DateTime GeneratedUtc);

    public void EndAiExport()
    {
        if (!IsAiExporting) return;
        var cts = _aiExportCancellation;
        _aiExportCancellation = null;
        cts?.Dispose();
        IsAiExporting = false;
        _traceImportRunning = false;
        IsBusy = false;
        BusyProgressPercent = null;
        OnPropertyChanged(nameof(IsAiExporting));
        OnPropertyChanged(nameof(CanExportForAi));
        OnPropertyChanged(nameof(CanCancelAiExport));
        _cancelAiExportCommand?.RaiseCanExecuteChanged();
    }

    /// <summary>Captures lightweight UI-thread state for background AI context preparation so no frame scan,
    /// prescan or event composition runs on the UI thread.</summary>
    public AiExportSnapshot CaptureAiExportSnapshot()
    {
        var frames = _framesSnapshot;
        var health = _traceImportHealth;
        var paths = _traceSourceIndex?.Paths ??
            (_traceWorkspacePaths.Count > 0 ? _traceWorkspacePaths.ToArray() : [CurrentTracePhysicalPath]);
        var summaries = _traceSourceSummaries.ToArray();
        var rawDatabases = _databases.ToArray();
        var dbcs = rawDatabases.Select(database => new AiDbcInfo(
            System.IO.Path.GetFileName(DbcDatabases.FirstOrDefault(r => r.Name == database.Name)?.Path ?? database.Name),
            database, OptionsFor(database))).ToList();
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "";
        var sourceAt = _analysisSourceAt ?? BuildAnalysisSourceAt(frames, _traceSourceIndex, CurrentTracePhysicalPath);
        return new AiExportSnapshot(
            frames, health, paths, summaries, dbcs, rawDatabases,
            Mapping.Catalogs, VehicleEventSettings, _timelines, sourceAt, version, DateTime.UtcNow);
    }

    /// <summary>Builds the full AI export input from a captured snapshot. Call off the UI thread.</summary>
    public AiTraceContextInput BuildAiTraceContextInput(
        AiExportSnapshot snapshot,
        CancellationToken cancellationToken = default,
        IProgress<(string Stage, double? Percent)>? progress = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(("Scanning trace bounds", 2));
        var frames = snapshot.Frames;
        var health = snapshot.Health;
        var channels = health?.Channels.Select(c => $"CAN {c.Channel + 1}").ToArray() ?? [];
        var problems = health?.IssueExamples.Select(i => $"{i.Code}: {i.Explanation}").ToArray() ?? [];
        var multi = snapshot.Paths.Count > 1;
        double? singleDurationSeconds = null;
        if (!multi && frames.Count > 0)
        {
            var minTs = long.MaxValue;
            var maxTs = long.MinValue;
            for (var i = 0; i < frames.Count; i++)
            {
                if ((i & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                var ts = frames[i].TimestampNanoseconds;
                if (ts < minTs) minTs = ts;
                if (ts > maxTs) maxTs = ts;
            }
            singleDurationSeconds = (maxTs - minTs) / 1e9;
        }
        var sources = snapshot.Paths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(path =>
        {
            var summary = multi
                ? snapshot.SourceSummaries.FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase))
                : null;
            if (multi)
                return new AiTraceSourceInfo(
                    SourceDisplayName.Label(path),
                    summary?.Format ?? System.IO.Path.GetExtension(path).TrimStart('.').ToUpperInvariant(),
                    summary?.Frames ?? -1, summary?.DurationSeconds, null,
                    summary is { Channels: > 0 } ? [$"{summary.Channels} channel(s)"] : null, 0, null);
            return new AiTraceSourceInfo(
                SourceDisplayName.Label(path), health?.Format ?? "unknown", frames.Count,
                singleDurationSeconds, null, channels, health?.RejectedRecords ?? 0, problems);
        }).ToList();

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(("Preparing diagnostic prescan", 5));
        var seedPrescan = SharedPrescan(frames, snapshot.Catalogs, snapshot.SourceAt);
        var seed = new AiDiagnosticsSeed(
            snapshot.Catalogs,
            RbgCanInsight.Analysis.Events.VehicleEventServicesComposer.Compose(
                snapshot.VehicleEventSettings, snapshot.RawDatabases, snapshot.Catalogs, snapshot.Timelines).With(seedPrescan),
            seedPrescan);
        return new AiTraceContextInput(frames, sources, snapshot.Databases, "RBG CAN Insight", snapshot.Version,
            snapshot.GeneratedUtc, DiagnosticsSeed: seed);
    }

    /// <summary>Snapshot of the loaded trace and databases for the "Export for AI" document.
    /// File names only are passed on; the builder never receives full paths into its output.</summary>
    public AiTraceContextInput CreateAiTraceContextInput() =>
        BuildAiTraceContextInput(CaptureAiExportSnapshot());

    /// <summary>Stores the confirmed J1939 UDS PGNs and re-runs the diagnostic analysis when they changed.</summary>
    public async Task ApplyJ1939UdsPgnsAsync(IReadOnlyList<uint> pgns)
    {
        var before = J1939UdsPgnList.Format(J1939UdsPgns);
        var after = J1939UdsPgnList.Format(pgns);
        if (before == after) return;
        RbgCanInsight.App.Common.AppSettingsStore.SaveJ1939UdsPgns(after);
        StatusText = pgns.Count == 0 ? "J1939 UDS PGNs cleared." : "J1939 UDS PGNs applied: " + after;
        if (_framesSnapshot.Count > 0) await ApplyAnalysisInvalidationAsync(RbgCanInsight.Analysis.Insight.AnalysisSettingsSection.J1939UdsPgns);
    }

    /// <summary>One prescan per frame list, catalog set and source map, so the UDS, OBD and identity passes run
    /// once for the analysis, the event services and the AI export.</summary>
    private DiagnosticPrescan SharedPrescan(
        IReadOnlyList<CanFrame> frames,
        IReadOnlyList<DidCatalog> catalogs,
        Func<int, int>? sourceAt = null)
    {
        lock (_sharedPrescanLock)
        {
            var current = _sharedPrescan;
            if (current is not null && current.IsFor(frames, catalogs, sourceAt)) return current;
            current = new DiagnosticPrescan(frames, catalogs, sourceAt);
            _sharedPrescan = current;
            return current;
        }
    }

    private DbcDecoder[] BuildDecoders() =>
        _databases.Select(database => new DbcDecoder(database, OptionsFor(database))).ToArray();

    /// <summary>Channel index 0 means "All channels"; two databases can only decode the same frames when either
    /// applies to every channel or both are pinned to the same one.</summary>
    private bool DbcsCanShareChannel(string first, string second)
    {
        var a = _dbcOptions.GetValueOrDefault(first, new DbcOptionsState(false, 0)).ChannelIndex;
        var b = _dbcOptions.GetValueOrDefault(second, new DbcOptionsState(false, 0)).ChannelIndex;
        return a == 0 || b == 0 || a == b;
    }

    private IReadOnlyList<string> BuildChannelChoices()
    {
        var choices = new List<string> { "All channels" };
        choices.AddRange(_frames
            .Select(frame => frame.Channel)
            .Distinct()
            .OrderBy(channel => channel)
            .Select(channel => $"Ch {channel + 1} only"));
        if (choices.Count == 1)
        {
            choices.Add("Ch 1 only");
        }

        return choices;
    }

    private async Task RebuildAnalysisAsync()
    {
        var frames = _frames;
        // Capture the exact source mapping belonging to this frame snapshot
        // before dispatch. A newer import must not change the function used
        // by an older background UDS run.
        var sourceIndex = _traceSourceIndex;
        var singleSourcePath = CurrentTracePhysicalPath;
        var physicalSourceAt = _analysisSourceAt ?? BuildAnalysisSourceAt(frames, sourceIndex, singleSourcePath);
        IReadOnlyList<string> physicalSourcePaths = sourceIndex?.Paths ??
            (string.IsNullOrWhiteSpace(singleSourcePath) ? [] : [singleSourcePath]);
        var databases = _databases.ToArray();
        var diagnosticCatalogs = Mapping.Catalogs;
        var vehicleEventSettings = VehicleEventSettings;
        var j1939UdsPgns = J1939UdsPgns;

        _analysisCancellation?.Cancel();
        var cancellation = new System.Threading.CancellationTokenSource();
        _analysisCancellation = cancellation;
        _fullAnalysis = cancellation;
        var token = cancellation.Token;

        BusyText = "Decoding signals…";
        BusyProgressPercent = null;
        IsBusy = true;
        try
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            // IProgress<T> captures this thread's SynchronizationContext at construction time, so
            // reports below marshal back to the UI thread automatically.
            var udsProgress = new Progress<UdsAnalysisProgress>(report => ReportAnalysisProgress(report, stopwatch));

            IReadOnlyList<DiagnosticConversation> builtConversations = [];
            IReadOnlyList<PlotEvent> builtPlotEvents = [];
            DiagnosticInsightReport builtInsight = DiagnosticInsightReport.Empty;
            IReadOnlyList<ConformanceRow> builtSpec = [];
            var (timelines, reports, statistics, coverage, decoders, autoResolved, udsInsight, udsCorrelations, offlineAnalysis, cycleAnalysis, stateTransitions, networkMatrix) = await Task.Run(() =>
            {
                IReadOnlyList<MessageStatisticsRow> builtStatistics =
                    frames.Count > 0 ? TraceStatistics.Compute(frames) : [];

                var initialDecoders = BuildDecoders();
                var resolved = frames.Count > 0
                    ? AutoResolveUnmatchedIdentifiers(builtStatistics, databases, initialDecoders)
                    : 0;
                var finalDecoders = resolved > 0 ? BuildDecoders() : initialDecoders;

                var builtCoverage = ComputeCoverage(builtStatistics, databases, finalDecoders);
                // Link DBC-declared GenMsgCycleTime to independent actual raw
                // frames; no inference from other buses, PGN sources or IDs.
                var builtCycleAnalysis = DbcCycleTimingAnalyzer.Analyze(
                    frames, builtStatistics, finalDecoders,
                    cancellationToken: token);

                IReadOnlyList<SignalTimeline> builtTimelines = [];
                IReadOnlyList<SignalChangeReport> builtReports = [];
                if (frames.Count > 0 && databases.Length > 0)
                {
                    builtTimelines = SignalTimelineBuilder.Build(frames, finalDecoders, token,
                        physicalSourceAt, physicalSourcePaths);
                    // One frame walk creates both the legacy bus/ID index and
                    // its original-file-scoped counterpart. Missing-signal
                    // classification must never infer Logger 2's behavior
                    // from a CAN identifier observed only in Logger 1.
                    var seenFrames = new HashSet<(int Channel, uint Identifier, bool Extended)>();
                    HashSet<(int Source, int Channel, uint Identifier, bool Extended)>? seenByLogger =
                        physicalSourceAt is null ? null : [];
                    for (var i = 0; i < frames.Count; i++)
                    {
                        if ((i & 0xFFFF) == 0) token.ThrowIfCancellationRequested();
                        var frame = frames[i];
                        if (frame.IsError || frame.Flags.HasFlag(CanFrameFlags.Remote))
                            continue;
                        seenFrames.Add((frame.Channel, frame.Identifier, frame.IsExtended));
                        if (seenByLogger is not null)
                            seenByLogger.Add((physicalSourceAt!(i), frame.Channel,
                                frame.Identifier, frame.IsExtended));
                    }
                    builtReports = SignalChangeAnalyzer.Analyze(
                        builtTimelines, databases, builtCoverage.SeenMessageIdentifiers, token,
                        seenFrameIdentities: seenFrames, activeDecoders: finalDecoders,
                        seenSourceFrameIdentities: seenByLogger,
                        sourcePaths: physicalSourcePaths);
                }

                // One shared prescan: UDS transactions, OBD decoding and ECU identities are computed once
                // for the analysis, conversations, insight report, event services and AI export.
                var prescan = SharedPrescan(frames, diagnosticCatalogs, physicalSourceAt);
                var builtUdsTransactions = frames.Count > 0
                    ? prescan.UdsTransactions(token, udsProgress)
                    : [];
                var builtUdsInsight = DiagnosticInsightAnalyzer.Analyze(builtUdsTransactions, diagnosticCatalogs, frames,
                        sourceAt: physicalSourceAt);
                var prescanObd = frames.Count > 0 ? prescan.ObdTransactions(token) : [];
                builtConversations = frames.Count > 0
                    ? DiagnosticConversationBuilder.Build(frames, builtUdsTransactions, physicalSourceAt, token, prescanObd, diagnosticCatalogs)
                    : [];
                builtConversations = DoipDiagnostics.Merge(builtConversations, _doipDiagnostics);
                builtConversations = J1939UdsDiagnostics.Merge(builtConversations,
                    J1939UdsDiagnostics.Analyze(frames, j1939UdsPgns, diagnosticCatalogs, physicalSourceAt, token));
                if (frames.Count > 0)
                {
                    builtInsight = DiagnosticInsightBuilder.Build(frames, builtConversations, builtUdsTransactions,
                        RbgCanInsight.Analysis.Events.VehicleEventServicesComposer.Compose(
                            vehicleEventSettings, databases, diagnosticCatalogs, builtTimelines).With(prescan),
                        token, prescanObd, prescan.Identities(token), diagnosticCatalogs, physicalSourceAt);
                    builtSpec = DiagnosticInsightBuilder.SpecRows(builtUdsTransactions, diagnosticCatalogs, token, builtInsight.Catalog);
                    builtPlotEvents = PlotEventBuilder.ToPlotEvents(builtInsight.Events);
                }
                var builtUdsCorrelations = BuildUdsCanCorrelations(
                    builtUdsInsight, diagnosticCatalogs, databases, builtTimelines,
                    physicalSourceAt);
                var builtOfflineAnalysis = OfflineAnalysisAnalyzer.Analyze(
                    builtReports,
                    TraceStatistics.FindTimingIncidents(frames, builtStatistics),
                    builtUdsInsight,
                    diagnosticCatalogs,
                    builtCycleAnalysis);

                var builtStateTransitions = SignalStateTransitionAnalyzer.Analyze(builtTimelines, cancellationToken: token);
                var builtNetworkMatrix = DbcNetworkMatrixAnalyzer.Analyze(finalDecoders, builtStatistics);
                return (builtTimelines, builtReports, builtStatistics, builtCoverage, finalDecoders, resolved,
                    builtUdsInsight, builtUdsCorrelations, builtOfflineAnalysis, builtCycleAnalysis,
                    builtStateTransitions, builtNetworkMatrix);
            }, token);

            // A newly loaded trace can replace the capture while a costly
            // offline analysis is still computing. Do not publish stale
            // source-frame indices, charts or DID evidence after that.
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(frames, _framesSnapshot))
                return;

            _decoders = decoders;
            _timelines = timelines;
            _reports = reports;
            _statistics = statistics;
            _cycleTimingResult = cycleAnalysis;
            _stateTransitionReport = stateTransitions;
            _networkMatrixReport = networkMatrix;
            _coverageByDb = coverage.ByDatabase;
            _unmatchedRows = coverage.Unmatched;
            _decodedFrameCount = coverage.DecodedFrames;
            _decodedIdentifierCount = coverage.DecodedIdentifiers;
            _decodedSampleCount = _timelines.Sum(timeline => (long)timeline.Samples.Count);
            _lastAutoResolvedUnmatchedCount = autoResolved;

            Func<int, int>? sourceAt = physicalSourceAt;
            Trace.SetSession(frames, decoders, TraceSourceNameAt, sourceAt,
                TraceSourceEvidenceAt);
            OnPropertyChanged(nameof(CanOpenOriginalSource));
            ByteMatrix.SetSession(frames, decoders);
            Signals.SetTimelines(_timelines, physicalSourcePaths: physicalSourcePaths);
            RefreshWatchSignals(removeMissing: true);
            Matrix.SetDataState(_frames.Count > 0, _databases.Count > 0);
            Matrix.SetReports(_reports, physicalSourcePaths: physicalSourcePaths);
            // Grouped (not ToDictionary) on an identifier-based key: homonymous message/signal
            // names across databases or channels must never crash the analysis pipeline.
            Mapping.SetContext(
                databases,
                frames,
                _reports.Count == 0
                    ? null
                    : _reports
                        .GroupBy(report => DidSignalCorrelator.TraceReportKey(
                            report.Timeline.DatabaseName, report.Timeline.Message, report.Timeline.Signal))
                        // One DBC signal received on multiple CAN channels has no
                        // unique physical trace evidence without an explicit bus assignment.
                        .Where(group => group.Count() == 1)
                        .ToDictionary(group => group.Key, group => group.Single()),
                sourceAt: physicalSourceAt,
                multipleTraceSources: physicalSourcePaths.Count > 1 ||
                    (physicalSourceAt is null && HasMultipleTraceSources));
            Uds.SetAnalysis(udsInsight, udsCorrelations, offlineAnalysis,
                sourceFrames: frames,
                physicalSourcePaths: physicalSourcePaths,
                physicalSourceAt: physicalSourceAt,
                sourceNameAt: TraceSourceNameAt,
                sourceEvidenceAt: TraceSourceEvidenceAt,
                conversations: builtConversations);
            PlotEvents = builtPlotEvents;
            _insightConversations = builtConversations;
            _insightTransactions = builtInsight.Transactions;
            Insight.SetReport(builtInsight, diagnosticCatalogs, builtSpec);
            _diagnosticSnapshot = udsInsight;
            DataStudio.RefreshDiagnosticWorkbench();
            CycleTiming.SetResult(cycleAnalysis);
            StateTransitions.SetReport(stateTransitions);
            NetworkMatrix.SetReport(networkMatrix);
            Triggers.SetTimelines(timelines);
            Sequences.SetSource(timelines, frames);

            OnPropertyChanged(nameof(IsTraceLoaded));
            OnPropertyChanged(nameof(CanExportForAi));
            OnPropertyChanged(nameof(FrameCount));
            OnPropertyChanged(nameof(TraceSummary));
            OnPropertyChanged(nameof(DbcSummary));
            OnPropertyChanged(nameof(DecodeCoverageSummary));
            OnPropertyChanged(nameof(TopMovers));
            OnPropertyChanged(nameof(Statistics));
            OnPropertyChanged(nameof(StatisticsSummary));
            RebuildDbcManagerRows();
            RebuildStatisticsRows();
            RebuildBusLoadRows();
            OnPropertyChanged(nameof(TraceHealthSummary));
            NotifyNextStepsAfterAnalysis(frames);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer trace/database load; the newer request's result wins.
        }
        catch (Exception exception)
        {
            StatusText = StatusFormat.Failure("Analysis", exception);
            FileLog.Error("RebuildAnalysis", exception);
        }
        finally
        {
            if (ReferenceEquals(_fullAnalysis, cancellation)) _fullAnalysis = null;
            // A canceled run must not hide the progress indicator of the run that replaced it.
            if (ReferenceEquals(_analysisCancellation, cancellation))
            {
                _analysisCancellation = null;
                IsBusy = false;
                BusyProgressPercent = null;
            }
            cancellation.Dispose();
        }
    }

    /// <summary>Shared by every UDS-analysis entry point so a newer request's progress/cancellation
    /// always wins over a stale one, whether triggered by a trace/database reload or by loading a
    /// diagnostic catalog while a trace is already loaded.</summary>
    private void ReportAnalysisProgress(UdsAnalysisProgress report, System.Diagnostics.Stopwatch stopwatch)
    {
        var percent = report.Total <= 0 ? 0 : Math.Clamp(report.Completed * 100d / report.Total, 0, 100);
        BusyProgressPercent = percent;
        var elapsed = stopwatch.Elapsed;
        if (report.Completed <= 0)
        {
            BusyText = $"{report.Phase}… 0/{report.Total:N0}";
            return;
        }

        var estimatedTotalSeconds = elapsed.TotalSeconds * report.Total / report.Completed;
        var remainingSeconds = Math.Max(0, estimatedTotalSeconds - elapsed.TotalSeconds);
        BusyText = report.Completed >= report.Total
            ? $"{report.Phase}… {report.Completed:N0}/{report.Total:N0} · {elapsed.TotalSeconds:F1}s elapsed"
            : $"{report.Phase}… {report.Completed:N0}/{report.Total:N0} · {elapsed.TotalSeconds:F1}s elapsed · ~{remainingSeconds:F1}s remaining";
    }

    private async Task RefreshUdsAnalysisAsync()
    {
        var frames = _framesSnapshot;
        var sourceIndex = _traceSourceIndex;
        var singleSourcePath = CurrentTracePhysicalPath;
        var physicalSourceAt = _analysisSourceAt ?? BuildAnalysisSourceAt(frames, sourceIndex, singleSourcePath);
        IReadOnlyList<string> physicalSourcePaths = sourceIndex?.Paths ??
            (string.IsNullOrWhiteSpace(singleSourcePath) ? [] : [singleSourcePath]);
        var catalogs = Mapping.Catalogs;
        var refreshDatabases = _databases.ToArray();
        var refreshTimelines = _timelines;
        var refreshSettings = VehicleEventSettings;
        var refreshJ1939UdsPgns = J1939UdsPgns;

        _analysisCancellation?.Cancel();
        var cancellation = new System.Threading.CancellationTokenSource();
        _analysisCancellation = cancellation;
        var token = cancellation.Token;

        var refreshPlan = DoipDiagnostics.PlanRefresh(frames.Count, _doipMessages.Count);
        if (refreshPlan == DoipDiagnostics.RefreshPlan.DoipOnly)
        {
            try
            {
                // A DoIP-only capture has no CAN frames; keep and re-analyze its messages with the new catalogs.
                var doipMessages = _doipMessages;
                var doipWindow = _doipWindow;
                var (doip, doipConversations) = await Task.Run(() =>
                    DoipDiagnostics.Refresh([], doipMessages, catalogs, doipWindow, token), token);
                if (token.IsCancellationRequested || !ReferenceEquals(_analysisCancellation, cancellation)) return;
                _doipDiagnostics = doip;
                Uds.SetAnalysis(DiagnosticInsightSnapshot.Empty, [], OfflineAnalysisSnapshot.Empty,
                    conversations: doipConversations);
                PlotEvents = [];
                _insightConversations = doipConversations;
                _insightTransactions = [];
                Insight.Clear();
                DataStudio.RefreshDiagnosticWorkbench();
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer request.
            }
            finally
            {
                if (ReferenceEquals(_analysisCancellation, cancellation))
                    _analysisCancellation = null;
                cancellation.Dispose();
            }
            return;
        }
        if (refreshPlan == DoipDiagnostics.RefreshPlan.Clear)
        {
            try
            {
                Uds.SetAnalysis(DiagnosticInsightSnapshot.Empty, [], OfflineAnalysisSnapshot.Empty);
                PlotEvents = [];
                _insightConversations = [];
                _insightTransactions = [];
                Insight.Clear();
                DataStudio.RefreshDiagnosticWorkbench();
                _nextStepsFramesRef = null;
                NextSteps.OnTraceClosed();
            }
            finally
            {
                if (ReferenceEquals(_analysisCancellation, cancellation))
                    _analysisCancellation = null;
                cancellation.Dispose();
            }
            return;
        }

        BusyText = "Refreshing UDS analysis…";
        BusyProgressPercent = null;
        IsBusy = true;
        try
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var progress = new Progress<UdsAnalysisProgress>(report => ReportAnalysisProgress(report, stopwatch));
            IReadOnlyList<DiagnosticConversation> refreshedConversations = [];
            IReadOnlyList<PlotEvent> refreshedPlotEvents = [];
            DiagnosticInsightReport refreshedInsight = DiagnosticInsightReport.Empty;
            IReadOnlyList<ConformanceRow> refreshedSpec = [];
            var analysis = await Task.Run(() =>
            {
                var prescan = SharedPrescan(frames, catalogs, physicalSourceAt);
                var transactions = prescan.UdsTransactions(token, progress);
                var insight = DiagnosticInsightAnalyzer.Analyze(transactions, catalogs, frames,
                    sourceAt: physicalSourceAt);
                var prescanObd = prescan.ObdTransactions(token);
                refreshedConversations = DiagnosticConversationBuilder.Build(
                    frames, transactions, physicalSourceAt, token, prescanObd, catalogs);
                if (_doipMessages.Count > 0)
                {
                    _doipDiagnostics = DoipDiagnostics.Analyze(_doipMessages, catalogs, _doipWindow, token);
                    refreshedConversations = DoipDiagnostics.Merge(refreshedConversations, _doipDiagnostics);
                }
                refreshedConversations = J1939UdsDiagnostics.Merge(refreshedConversations,
                    J1939UdsDiagnostics.Analyze(frames, refreshJ1939UdsPgns, catalogs, physicalSourceAt, token));
                refreshedInsight = DiagnosticInsightBuilder.Build(frames, refreshedConversations, transactions,
                    RbgCanInsight.Analysis.Events.VehicleEventServicesComposer.Compose(
                        refreshSettings, refreshDatabases, catalogs, refreshTimelines).With(prescan),
                    token, prescanObd, prescan.Identities(token), catalogs: catalogs, sourceAt: physicalSourceAt);
                refreshedSpec = DiagnosticInsightBuilder.SpecRows(transactions, catalogs, token, refreshedInsight.Catalog);
                refreshedPlotEvents = PlotEventBuilder.ToPlotEvents(refreshedInsight.Events);
                var offline = OfflineAnalysisAnalyzer.Analyze(
                    _reports, TraceStatistics.FindTimingIncidents(frames, _statistics), insight, catalogs,
                    _cycleTimingResult);
                return (insight, BuildUdsCanCorrelations(insight, catalogs, _databases,
                    _timelines, physicalSourceAt), offline);
            }, token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(frames, _framesSnapshot) ||
                !ReferenceEquals(_analysisCancellation, cancellation))
                return;
            Uds.SetAnalysis(analysis.Item1, analysis.Item2, analysis.offline,
                sourceFrames: frames,
                physicalSourcePaths: physicalSourcePaths,
                physicalSourceAt: physicalSourceAt,
                sourceNameAt: TraceSourceNameAt,
                sourceEvidenceAt: TraceSourceEvidenceAt,
                conversations: refreshedConversations);
            PlotEvents = refreshedPlotEvents;
            _insightConversations = refreshedConversations;
            _insightTransactions = refreshedInsight.Transactions;
            Insight.SetReport(refreshedInsight, catalogs, refreshedSpec);
            _diagnosticSnapshot = analysis.Item1;
            DataStudio.RefreshDiagnosticWorkbench();
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer request.
        }
        finally
        {
            // An older canceled refresh must not hide the newer refresh's
            // progress indicator when both continuations return on the UI.
            if (ReferenceEquals(_analysisCancellation, cancellation))
            {
                _analysisCancellation = null;
                IsBusy = false;
                BusyProgressPercent = null;
            }
            cancellation.Dispose();
        }
    }

    private static IReadOnlyList<UdsCanCorrelationResult> BuildUdsCanCorrelations(
        DiagnosticInsightSnapshot insight,
        IReadOnlyList<DidCatalog> catalogs,
        IReadOnlyList<DbcDatabase> databases,
        IReadOnlyList<SignalTimeline> timelines,
        Func<int, int>? sourceAt = null)
    {
        if (insight.DidSamples.Count == 0 || databases.Count == 0 || timelines.Count == 0) return [];
        var definitions = catalogs.SelectMany(catalog => catalog.Parameters)
            .GroupBy(did => did.Did).ToDictionary(group => group.Key, group => group.ToArray());
        var results = new List<UdsCanCorrelationResult>();
        // A DID is not one scalar observation: OEM records may contain
        // multiple independently decoded fields, even within the same ECU.
        // Each candidate fit must keep its DID, ECU, physical channel and
        // named source-field path distinct.
        foreach (var group in insight.DidSamples.Where(sample =>
                         sample.NumericValue is { } value && double.IsFinite(value))
                     .GroupBy(sample => (sample.Did, sample.Ecu, sample.Channel, sample.Field,
                         Logger: sourceAt is null || sample.FrameIndex < 0
                             ? -1 : sourceAt(sample.FrameIndex))))
        {
            if (!definitions.TryGetValue(group.Key.Did, out var possibilities)) continue;
            var exact = possibilities.Where(did =>
                string.Equals(did.Ecu, group.Key.Ecu, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            // When the ECU is unknown, a DID repeated across multiple catalogs
            // must not silently inherit the first definition in enumeration order.
            var definition = exact.Length == 1 ? exact[0] :
                exact.Length == 0 && possibilities.Length == 1 ? possibilities[0] : null;
            if (definition is null) continue;
            var scoped = DidSignalCorrelator.ScopeToRecordedField(
                definition, group.Key.Field);
            if (scoped is null)
            {
                // A decoded field path does not map uniquely to this OEM
                // definition. Never recycle another field's unit/scale/name
                // to rank CAN candidates for an unrelated response value.
                continue;
            }
            var candidates = DidSignalCorrelator.Correlate(
                scoped, databases, options: new CorrelationOptions(8, 0.10, false));
            results.AddRange(UdsCanTimeCorrelation.Correlate(
                group.ToArray(), candidates, timelines, sourceAt: sourceAt));
        }

        return results.OrderByDescending(result => result.Confidence).ToArray();
    }

    /// <summary>
    /// Single background pass over the per-ID statistics computing, per database and overall,
    /// which trace identifiers are matched (channel- and PGN-aware) plus the unmatched rows
    /// with an actionable hint about why they did not match.
    /// </summary>
    private static CoverageSnapshot ComputeCoverage(
        IReadOnlyList<MessageStatisticsRow> statistics,
        IReadOnlyList<DbcDatabase> databases,
        IReadOnlyList<DbcDecoder> decoders)
    {
        var byDatabase = new Dictionary<string, (int MatchedIds, long MatchedFrames)>(StringComparer.OrdinalIgnoreCase);
        foreach (var database in databases)
        {
            byDatabase[database.Name] = (0, 0);
        }

        var decodedFrames = 0L;
        var matchedIdentifiers = new HashSet<uint>();
        var seenMessageIdentifiers = new HashSet<uint>();
        var unmatched = new List<(MessageStatisticsRow Row, string Hint)>();

        var pgnsByDatabase = databases.ToDictionary(
            database => database.Name,
            database => database.AllMessageDefinitions
                .Where(message => message.IsExtended)
                .Select(message => J1939.ExtractPgn(message.Identifier))
                .ToHashSet());

        foreach (var row in statistics)
        {
            var matchedAny = false;
            foreach (var decoder in decoders)
            {
                if (decoder.TryGetMessage(row.Channel, row.Identifier, row.IsExtended, out var message))
                {
                    matchedAny = true;
                    seenMessageIdentifiers.Add(message.Identifier);
                    var (ids, frameCount) = byDatabase[decoder.Database.Name];
                    byDatabase[decoder.Database.Name] = (ids + 1, frameCount + row.FrameCount);
                }
            }

            if (matchedAny)
            {
                decodedFrames += row.FrameCount;
                matchedIdentifiers.Add(row.Identifier);
            }
            else
            {
                unmatched.Add((row, BuildUnmatchedHint(row, databases, pgnsByDatabase)));
            }
        }

        var unmatchedRows = unmatched
            .OrderByDescending(item => item.Row.FrameCount)
            .ThenBy(item => item.Row.Channel)
            .ThenBy(item => item.Row.Identifier)
            .Take(200)
            .Select(item => new UnmatchedIdentifierRow(
                item.Row.Channel + 1,
                item.Row.Identifier.ToString(item.Row.IsExtended ? "X8" : "X3", System.Globalization.CultureInfo.InvariantCulture) +
                (item.Row.IsExtended ? "x" : string.Empty),
                item.Row.FrameCount,
                (item.Row.FirstTimestampNanoseconds / 1_000_000_000d).ToString("F3", System.Globalization.CultureInfo.InvariantCulture),
                (item.Row.LastTimestampNanoseconds / 1_000_000_000d).ToString("F3", System.Globalization.CultureInfo.InvariantCulture),
                item.Hint))
            .ToList();

        return new CoverageSnapshot(
            byDatabase, decodedFrames, matchedIdentifiers.Count, seenMessageIdentifiers, unmatchedRows);
    }

    /// <summary>
    /// Applies unambiguous fixes for unmatched trace identifiers automatically: widening a
    /// DBC's channel restriction, or enabling J1939 PGN matching, whenever exactly one loaded
    /// database explains the identifier. Each (database, fix) pair is only ever auto-applied
    /// once per session, so a user who deliberately reverts the option afterwards is not
    /// fought by the next re-analysis.
    /// </summary>
    private int AutoResolveUnmatchedIdentifiers(
        IReadOnlyList<MessageStatisticsRow> statistics,
        IReadOnlyList<DbcDatabase> databases,
        IReadOnlyList<DbcDecoder> decoders)
    {
        if (databases.Count == 0 || statistics.Count == 0)
        {
            return 0;
        }

        var pgnsByDatabase = databases.ToDictionary(
            database => database.Name,
            database => database.AllMessageDefinitions
                .Where(message => message.IsExtended)
                .Select(message => J1939.ExtractPgn(message.Identifier))
                .ToHashSet());

        var applied = 0;
        foreach (var row in statistics)
        {
            var matchedAny = decoders.Any(decoder => decoder.TryGetMessage(row.Channel, row.Identifier, row.IsExtended, out _));
            if (matchedAny)
            {
                continue;
            }

            var channelCandidates = databases.Where(database => database.TryGetMessage(row.Identifier, row.IsExtended, out _)).ToArray();
            if (channelCandidates.Length == 1)
            {
                applied += ApplyAutoFix(channelCandidates[0].Name, "channel", state => state with { ChannelIndex = 0 });
                continue;
            }

            if (!row.IsExtended)
            {
                continue;
            }

            var pgn = J1939.ExtractPgn(row.Identifier);
            var pgnCandidates = databases
                .Where(database => pgnsByDatabase.TryGetValue(database.Name, out var pgns) && pgns.Contains(pgn))
                .ToArray();
            if (pgnCandidates.Length == 1)
            {
                applied += ApplyAutoFix(pgnCandidates[0].Name, "pgn", state => state with { MatchByPgn = true });
            }
        }

        return applied;
    }

    /// <summary>Applies one auto-fix to a database's stored options, once per session at most.</summary>
    private int ApplyAutoFix(string databaseName, string fixKind, Func<DbcOptionsState, DbcOptionsState> apply)
    {
        if (!_autoResolvedDbcFixKeys.Add($"{databaseName}|{fixKind}"))
        {
            return 0;
        }

        var current = _dbcOptions.GetValueOrDefault(databaseName, new DbcOptionsState(false, 0));
        var updated = apply(current);
        if (updated == current)
        {
            return 0;
        }

        _dbcOptions[databaseName] = updated;
        return 1;
    }

    private static string BuildUnmatchedHint(
        MessageStatisticsRow row,
        IReadOnlyList<DbcDatabase> databases,
        IReadOnlyDictionary<string, HashSet<uint>> pgnsByDatabase)
    {
        var channelCandidates = databases.Where(database => database.TryGetMessage(row.Identifier, row.IsExtended, out _)).ToArray();
        if (channelCandidates.Length == 1)
        {
            return $"Defined in {channelCandidates[0].Name} but excluded by its channel assignment " +
                   "— switching it to \"All channels\" resolves this automatically the first time it is seen";
        }

        if (channelCandidates.Length > 1)
        {
            return "Defined (but channel-excluded) in " + string.Join(", ", channelCandidates.Select(database => database.Name)) +
                   " — ambiguous, pick the right one manually in DBC Manager options";
        }

        if (row.IsExtended)
        {
            var pgn = J1939.ExtractPgn(row.Identifier);
            var pgnCandidates = databases
                .Where(database => pgnsByDatabase.TryGetValue(database.Name, out var pgns) && pgns.Contains(pgn))
                .ToArray();
            if (pgnCandidates.Length == 1)
            {
                return $"Same J1939 PGN as a message in {pgnCandidates[0].Name} " +
                       "— enabling \"Match by PGN\" resolves this automatically the first time it is seen";
            }

            if (pgnCandidates.Length > 1)
            {
                return "Same J1939 PGN as messages in " + string.Join(", ", pgnCandidates.Select(database => database.Name)) +
                       " — ambiguous, enable \"Match by PGN\" on the correct one manually";
            }
        }

        if (databases.Count > 0 && UdsFrameInterpreter.LooksLikeDiagnosticId(row.Identifier, row.IsExtended))
            return "Diagnostic (ISO-TP / UDS) traffic - normally has no signal definition in a DBC";
        return databases.Count == 0 ? "No DBC loaded" : "No candidate in the loaded DBCs";
    }

    private void RebuildDbcManagerRows()
    {
        var selectedDatabaseName = _selectedDbcDatabase?.Name;
        DatabaseSummaries.Clear();
        DbcDatabases.Clear();
        UnmatchedIdentifiers.Clear();

        var channelChoices = BuildChannelChoices();
        DbcDatabaseRowViewModel? toSelect = null;
        foreach (var database in _databases.OrderBy(database => database.Name, StringComparer.OrdinalIgnoreCase))
        {
            var signalCount = database.AllSignals.Count();
            var (matchedIds, matchedFrames) = _coverageByDb.GetValueOrDefault(database.Name, (0, 0L));
            var options = _dbcOptions.GetValueOrDefault(database.Name, new DbcOptionsState(false, 0));
            var path = _databasePaths.GetValueOrDefault(database.Name, database.Name + ".dbc");
            var name = database.Name;
            var row = new DbcDatabaseRowViewModel(
                name,
                path,
                database.MessageDefinitionCount,
                signalCount,
                matchedIds,
                matchedFrames,
                database.ParseWarnings,
                channelChoices,
                options.MatchByPgn,
                options.ChannelIndex,
                optionsChanged: null);
            DbcDatabases.Add(row);
            DatabaseSummaries.Add(
                $"{database.Name} — {database.MessageDefinitionCount:N0} messages, {signalCount:N0} signals");
            if (string.Equals(name, selectedDatabaseName, StringComparison.OrdinalIgnoreCase))
            {
                toSelect = row;
            }
        }

        // Option callbacks are wired after construction so restoring saved values cannot
        // re-trigger a full analysis rebuild.
        foreach (var row in DbcDatabases)
        {
            WireDbcRowOptions(row);
        }

        foreach (var row in _unmatchedRows)
        {
            UnmatchedIdentifiers.Add(row);
        }

        _selectedDbcDatabase = toSelect;
        OnPropertyChanged(nameof(SelectedDbcDatabase));
        RebuildDbcMessageRows();
        RebuildDbcSignalRows();
        OnPropertyChanged(nameof(DbcDetailScopeText));
    }

    private void WireDbcRowOptions(DbcDatabaseRowViewModel row)
    {
        row.PropertyChanged += async (_, args) =>
        {
            if (args.PropertyName is not (nameof(DbcDatabaseRowViewModel.MatchByPgn) or nameof(DbcDatabaseRowViewModel.ChannelIndex)))
            {
                return;
            }

            _dbcOptions[row.Name] = new DbcOptionsState(row.MatchByPgn, row.ChannelIndex);
            await RebuildAnalysisAsync();
            RecordDbcMemory();
        };
    }

    private void RebuildDbcMessageRows()
    {
        var selectedMessageKey = _selectedDbcMessage is { } selected ? (selected.Database, selected.Identifier) : default;
        DbcMessages.Clear();

        // Match coverage using the active source DBC decoder profile. A raw ID
        // count is misleading when the same numeric ID appears on several CAN
        // buses, in 11/29-bit formats, or via J1939 PGN source addresses.
        var frameCounts = new Dictionary<(string Database, uint Id, bool Extended), long>();
        foreach (var observed in _statistics)
        {
            DbcDecoder? onlyDecoder = null;
            DbcMessage? onlyMessage = null;
            var claimants = 0;
            foreach (var decoder in _decoders)
            {
                if (!decoder.TryGetMessage(observed.Channel, observed.Identifier,
                        observed.IsExtended, out var matched))
                    continue;
                claimants++;
                onlyDecoder = decoder;
                onlyMessage = matched;
            }
            // Do not call these "covered" in the DBC manager if another
            // active profile claims the same channel/11-/29-bit CAN identity.
            if (claimants != 1 || onlyDecoder is null || onlyMessage is null)
                continue;
            var key = (onlyDecoder.Database.Name, onlyMessage.Identifier, onlyMessage.IsExtended);
            frameCounts[key] = frameCounts.GetValueOrDefault(key) + observed.FrameCount;
        }

        DbcMessageCatalogRow? toSelect = null;
        foreach (var database in ScopedDatabases())
        {
            foreach (var message in database.AllMessageDefinitions.OrderBy(message => message.Identifier))
            {
                var identifier = message.Identifier.ToString(message.IsExtended ? "X8" : "X3", System.Globalization.CultureInfo.InvariantCulture) +
                                 (message.IsExtended ? "x" : string.Empty);
                var coverage = frameCounts.TryGetValue(
                    (database.Name, message.Identifier, message.IsExtended), out var count)
                    ? $"{count:N0} frames"
                    : "No trace match";
                if (_dbcObservedOnly && !frameCounts.ContainsKey(
                        (database.Name, message.Identifier, message.IsExtended)))
                    continue;
                if (!MatchesDbcSearch(
                        database.Name,
                        _databasePaths.GetValueOrDefault(database.Name, database.Name + ".dbc"),
                        identifier,
                        message.Name,
                        message.Transmitter,
                        coverage,
                        message.Comment))
                {
                    continue;
                }

                var row = new DbcMessageCatalogRow(
                    database.Name,
                    _databasePaths.GetValueOrDefault(database.Name, database.Name + ".dbc"),
                    identifier,
                    message.Name,
                    message.Transmitter,
                    message.Length,
                    message.Signals.Count,
                    coverage,
                    message.Comment,
                    message.NominalCycleTimeMilliseconds is { } ms ? ms.ToString(System.Globalization.CultureInfo.InvariantCulture) : "—");
                DbcMessages.Add(row);
                if ((row.Database, row.Identifier) == selectedMessageKey)
                {
                    toSelect = row;
                }
            }
        }

        _selectedDbcMessage = toSelect;
        OnPropertyChanged(nameof(SelectedDbcMessage));
    }

    // The picked signal, remembered while a filter hides it.
    private (string, string, string, string) _keptDbcSignal;

    private void RebuildDbcSignalRows()
    {
        var previouslySelected = _selectedDbcSignal is { } item
            ? (item.Database, item.Identifier, item.Message, item.Signal) : _keptDbcSignal;
        _keptDbcSignal = previouslySelected;
        DbcSignals.Clear();
        // Exact database / 11-29-bit CAN identity / signal. An observed sample
        // never makes a DBC definition on a different physical bus proven.
        var observed = _timelines
            .GroupBy(t => (t.DatabaseName, t.Message.Identifier, t.Message.IsExtended, t.Signal.Name))
            .ToDictionary(group => group.Key, group => (
                Samples: group.Sum(t => (long)t.Samples.Count),
                Channels: group.Select(t => t.Channel).Distinct().Count()));
        foreach (var database in ScopedDatabases())
        {
            if (_selectedDbcMessage is { } selectedMessage &&
                !string.Equals(database.Name, selectedMessage.Database, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var message in database.AllMessageDefinitions.OrderBy(message => message.Identifier))
            {
                var identifier = message.Identifier.ToString(message.IsExtended ? "X8" : "X3", System.Globalization.CultureInfo.InvariantCulture) +
                                 (message.IsExtended ? "x" : string.Empty);
                if (_selectedDbcMessage is { } scoped && identifier != scoped.Identifier)
                {
                    continue;
                }

                foreach (var signal in message.Signals)
                {
                    observed.TryGetValue(
                        (database.Name, message.Identifier, message.IsExtended, signal.Name),
                        out var evidence);
                    if (_dbcObservedOnly && evidence.Samples == 0)
                        continue;
                    var range = $"{signal.Minimum:G6} .. {signal.Maximum:G6}";
                    var scaling = signal.PhysicalConversionUnsupported
                        ? "RAW ONLY (conversion unsupported)"
                        : signal.UsesRangeDependentScale
                            ? $"Segmented source scaling ({signal.ScaleSegments!.Count} intervals)"
                            : $"x{signal.Factor:G6} + {signal.Offset:G6}";
                    if (!MatchesDbcSearch(
                            database.Name,
                            identifier,
                            message.Name,
                            signal.Name,
                            signal.Unit,
                            range,
                            scaling,
                            signal.Comment,
                            signal.Receiver,
                            signal.ByteOrder.ToString(),
                            signal.IsSigned ? "signed" : "unsigned",
                            signal.IsMultiplexor ? "multiplexor" :
                                signal.MultiplexValue is { } value ? $"mux {value}" : "always",
                            signal.ValueDescriptions is { } values
                                ? string.Join(" ", values.Select(pair => $"{pair.Key} {pair.Value}"))
                                : string.Empty))
                    {
                        continue;
                    }

                    DbcSignals.Add(new DbcSignalCatalogRow(
                        database.Name,
                        message.Transmitter,
                        message.Name,
                        identifier,
                        signal.Name,
                        signal.Unit,
                        signal.StartBit.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        signal.BitLength,
                        range,
                        scaling,
                        signal.Comment,
                        signal.ByteOrder == DbcByteOrder.Intel ? "Intel (@1)" : "Motorola (@0)",
                        signal.ValueType != DbcSignalValueType.Integer ? signal.ValueType.ToString() :
                            signal.IsSigned ? "Signed" : "Unsigned",
                        signal.IsMultiplexor ? "MUX" :
                            signal.MultiplexValue is { } selector ? $"m{selector}" : "Always",
                        signal.ValueDescriptions?.Count ?? 0,
                        evidence.Samples, evidence.Channels));
                }
            }
        }

        _selectedDbcSignal = DbcSignals.FirstOrDefault(row =>
            (row.Database, row.Identifier, row.Message, row.Signal) == previouslySelected)
            ?? DbcSignals.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedDbcSignal));
        RefreshDbcInspector();
    }

    private IEnumerable<DbcDatabase> ScopedDatabases()
    {
        var databases = _databases.OrderBy(database => database.Name, StringComparer.OrdinalIgnoreCase);
        return _selectedDbcDatabase is { } selected
            ? databases.Where(database => string.Equals(database.Name, selected.Name, StringComparison.OrdinalIgnoreCase))
            : databases;
    }

    private void RebuildStatisticsRows()
    {
        CancelSourceStatistics();
        _sourceStatisticsGeneration++;
        _sourceStatisticsSnapshot = null;
        _sourceStatisticsIndex = null;
        _sourceStatisticsRows = null;
        _sourceStatisticsTask = null;
        _sourceStatisticsTaskSnapshot = null;
        _sourceStatisticsTaskIndex = null;
        IsSourceStatisticsLoading = false;
        if (!CanShowPerLoggerStatistics && _statisticsScope == "Per logger")
            StatisticsScope = "Combined";

        var spans = _statistics.GroupBy(row => row.Channel).ToDictionary(g => g.Key,
            g => (Start: g.Min(row => row.FirstTimestampNanoseconds), End: g.Max(row => row.LastTimestampNanoseconds)));
        _combinedStatisticsRows = _statistics
            .Select(row =>
            {
                var (messageName, ecu) = ResolveStatisticsMessage(row);
                return new StatisticsRowViewModel(row, messageName, ecu)
                {
                    PresenceText = TraceStatistics.Presence(row, spans[row.Channel].Start, spans[row.Channel].End)
                };
            })
            .ToList();
        RebuildTraceHealthRows();
        RefreshStatisticsRows();
        OnPropertyChanged(nameof(StatisticsSummary));
        if (_statisticsScope == "Per logger")
            _ = LoadSourceStatisticsAsync();
    }

    private async Task LoadSourceStatisticsAsync()
    {
        if (_sourceStatisticsBlocked || _disposed)
            return;

        if (_traceSourceIndex is not { SourceCount: > 1 } sourceIndex || _framesSnapshot.Count == 0)
        {
            _sourceStatisticsRows = null;
            IsSourceStatisticsLoading = false;
            RefreshStatisticsRows();
            return;
        }

        var frames = _framesSnapshot;
        var generation = ++_sourceStatisticsGeneration;
        if (ReferenceEquals(_sourceStatisticsSnapshot, frames) &&
            ReferenceEquals(_sourceStatisticsIndex, sourceIndex) && _sourceStatisticsRows is not null)
        {
            IsSourceStatisticsLoading = false;
            RefreshStatisticsRows();
            return;
        }

        IsSourceStatisticsLoading = true;
        RefreshStatisticsRows();
        try
        {
            if (!ReferenceEquals(_sourceStatisticsTaskSnapshot, frames) ||
                !ReferenceEquals(_sourceStatisticsTaskIndex, sourceIndex) || _sourceStatisticsTask is null ||
                _sourceStatisticsTask.IsCanceled || _sourceStatisticsTask.IsFaulted)
            {
                CancelSourceStatistics();
                _sourceStatisticsTaskSnapshot = frames;
                _sourceStatisticsTaskIndex = sourceIndex;
                _sourceStatisticsTask = _sourceStatisticsJobs.Run(
                    token => TraceStatistics.ComputeBySource(frames, sourceIndex.SourceAt, token));
            }

            var results = await _sourceStatisticsTask;
            if (generation != _sourceStatisticsGeneration || !ReferenceEquals(frames, _framesSnapshot) ||
                !ReferenceEquals(sourceIndex, _traceSourceIndex) || _statisticsScope != "Per logger")
                return;

            var loggerSpans = results.GroupBy(item => (item.SourceIndex, item.Row.Channel)).ToDictionary(g => g.Key,
                g => (Start: g.Min(item => item.Row.FirstTimestampNanoseconds), End: g.Max(item => item.Row.LastTimestampNanoseconds)));
            _sourceStatisticsRows = results.Select(item =>
            {
                var (messageName, ecu) = ResolveStatisticsMessage(item.Row);
                var fileName = SourceDisplayName.Label(sourceIndex.Paths[item.SourceIndex]);
                return new StatisticsRowViewModel(item.Row, messageName, ecu, item.SourceIndex,
                    $"Logger {item.SourceIndex + 1} · {fileName}")
                {
                    PresenceText = TraceStatistics.Presence(item.Row, loggerSpans[(item.SourceIndex, item.Row.Channel)].Start,
                        loggerSpans[(item.SourceIndex, item.Row.Channel)].End)
                };
            }).ToList();
            _sourceStatisticsSnapshot = frames;
            _sourceStatisticsIndex = sourceIndex;
            IsSourceStatisticsLoading = false;
            RefreshStatisticsRows();
            OnPropertyChanged(nameof(StatisticsSummary));
        }
        catch (Exception exception)
        {
            if (generation != _sourceStatisticsGeneration) return;
            CancelSourceStatistics();
            IsSourceStatisticsLoading = false;
            _sourceStatisticsRows = null;
            RefreshStatisticsRows();
            StatusText = StatusFormat.Failure("Per-logger statistics", exception);
        }
    }

    private void CancelSourceStatistics()
    {
        _sourceStatisticsJobs.Cancel(_sourceStatisticsTask);
        _sourceStatisticsTask = null;
        _sourceStatisticsTaskSnapshot = null;
        _sourceStatisticsTaskIndex = null;
    }

    private async Task CancelAndDrainSourceStatisticsAsync()
    {
        _sourceStatisticsGeneration++;
        IsSourceStatisticsLoading = false;
        CancelSourceStatistics();
        await _sourceStatisticsJobs.CancelAndDrainAsync();
    }

    /// <summary>One row per channel present in the trace, each with its own editable assumed
    /// bitrate (default 500 kbit/s) driving an estimated bus-load percent. The bitrate is never
    /// auto-detected from the file: BLF/MF4 do not reliably carry it, and guessing wrong would
    /// produce a bus-load number that looks precise but is not.</summary>
    private void RebuildBusLoadRows()
    {
        BusLoadRows.Clear();
        if (_frames.Count == 0)
        {
            return;
        }

        var span = Math.Max(1, _frames[^1].TimestampNanoseconds - _frames[0].TimestampNanoseconds);
        // One streaming pass accumulating only counts and bit totals per channel.
        var perChannel = new SortedDictionary<int, (long Frames, long Bits)>();
        foreach (var frame in _frames)
        {
            perChannel.TryGetValue(frame.Channel, out var totals);
            perChannel[frame.Channel] = (totals.Frames + 1, totals.Bits + BusLoadCalculator.EstimateFrameBits(frame));
        }

        foreach (var (channel, totals) in perChannel)
        {
            var row = new ChannelBusLoadRowViewModel(channel, totals.Frames, totals.Bits, span,
                LoggedBusMetadata.LoggedMeanLoad(_traceImportHealth?.LoggedBusStatistics, channel));
            if (_channelBitrateKbps.TryGetValue(channel, out var savedBitrate))
            {
                row.BitrateKbps = savedBitrate;
            }

            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ChannelBusLoadRowViewModel.BitrateKbps))
                {
                    _channelBitrateKbps[row.Channel] = row.BitrateKbps;
                }
            };
            BusLoadRows.Add(row);
        }
    }

    private void RebuildTraceHealthRows()
    {
        TraceHealthRows.Clear();
        var incidents = TraceStatistics.FindTimingIncidents(_frames, _statistics);
        foreach (var incident in incidents)
        {
            var (messageName, ecu) = ResolveStatisticsMessage(incident.Channel, incident.Identifier, incident.IsExtended);
            var estimatedMissing = Math.Max(0, (int)Math.Round(incident.RatioVsAverage) - 1);
            var severity = incident.RatioVsAverage switch
            {
                >= 10 => "Crit",
                >= 5 => "High",
                _ => "Warn"
            };
            TraceHealthRows.Add(new TraceHealthRowViewModel(incident, ecu, messageName, severity, estimatedMissing));
        }

        OnPropertyChanged(nameof(TraceHealthSummary));
    }

}
