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
    /// <summary>Both decoded results and raw Trace rows must belong to
    /// the same object-identical capture; neither CAN IDs nor frame
    /// numbers establish provenance across a trace reload.</summary>
    internal bool IsDiagnosticSourceCurrent() =>
        Uds.IsAnalysisForFrames(_framesSnapshot) &&
        Trace.IsSessionFrames(_framesSnapshot);

    /// <summary>Switch to the Trace view and select the original source frame (0-based index).</summary>
    public void OpenTraceFrame(int frameIndex)
    {
        SelectedNavIndex = 1;
        Trace.JumpToFrameIndex(frameIndex);
    }

    private NextStepsContext BuildNextStepsContext() => new(
        DecodedSignalCount: _timelines.Count,
        HasDbc: _databases.Count > 0,
        DiagnosticConversationCount: Uds.ConversationRows.Count,
        ErrorFrameCount: (int)Math.Min(int.MaxValue, _traceImportHealth is { } health
            ? health.Channels.Sum(row => row.ErrorFrames)
            : _frames.LongCount(frame => frame.IsError)),
        PlottedSignalCount: Signals.AllSeries.Count(series => series.IsPlotted),
        ConformanceFindingCount: Insight.ConformanceFindingCount,
        DtcStoryCount: Insight.DtcStoryCount,
        VehicleEventCount: Insight.TotalEventCount,
        CanFrameCount: _frames.Count);

    /// <summary>Runs one suggestion of the Next steps panel through existing navigation and commands only.</summary>
    private void RunNextStepAction(string actionId)
    {
        NextSteps.IsCollapsed = true;
        switch (actionId)
        {
            case NextStepActions.LoadDbc:
                LoadDbcCommand.Execute(null);
                break;
            case NextStepActions.Plot:
                SelectedNavIndex = NavigationProfile.SignalsIndex;
                break;
            case NextStepActions.OpenUds:
                Uds.SelectedViewIndex = 0; // Conversations
                SelectedNavIndex = NavigationProfile.UdsIndex;
                AnnounceRevealedView();
                break;
            case NextStepActions.OpenErrors:
                Trace.QuickAnalysisCommand.Execute("errors");
                SelectedNavIndex = NavigationProfile.TraceIndex;
                break;
            case NextStepActions.ExploreTrace:
                SelectedNavIndex = NavigationProfile.TraceIndex;
                break;
            case NextStepActions.OpenConformance:
                OpenInsightSection(DiagnosticInsightViewModel.ConformanceSection);
                break;
            case NextStepActions.OpenDtcStories:
                OpenInsightSection(DiagnosticInsightViewModel.DtcSection);
                break;
            case NextStepActions.OpenEvents:
                OpenInsightSection(DiagnosticInsightViewModel.EventsSection);
                break;
            case NextStepActions.ExportForAi:
                ExportForAiRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    /// <summary>Opens one tab of the Events &amp; Diagnostics workspace (revealing it for this session when advanced views are off).</summary>
    public void OpenInsightSection(int section)
    {
        Insight.SectionIndex = section;
        SelectedNavIndex = NavigationProfile.EventsNavIndex;
        AnnounceRevealedView();
    }

    /// <summary>Applies new vehicle event settings: stores them, marks the project as changed and rebuilds the events
    /// (strip, timeline and conformance) of the open trace without re-reading the file.</summary>
    public async Task ApplyVehicleEventSettingsAsync(RbgCanInsight.Analysis.Events.VehicleEventSettings settings)
    {
        VehicleEventSettings = settings;
        Projects.ProjectSession.Current.VehicleEvents =
            RbgCanInsight.Analysis.Projects.ProjectVehicleEventSettings.FromSettings(settings);
        Projects.ProjectSession.MarkDirty();
        StatusText = "Vehicle event settings applied. Save the project to keep them.";
        // While a full analysis runs, the light rebuild would cancel it and work from the previous (possibly empty)
        // conversations. A full refresh reads the new settings itself and supersedes the running analysis cleanly.
        await ApplyAnalysisInvalidationAsync(RbgCanInsight.Analysis.Insight.AnalysisSettingsSection.VehicleEvents);
        NotifyNextStepsAfterAnalysis(_framesSnapshot);
    }

    /// <summary>The one place that re-runs analyses after a settings change: exactly the stages
    /// <see cref="RbgCanInsight.Analysis.Insight.AnalysisInvalidation"/> lists for the section, nothing more.
    /// Reports and the AI export are built on demand from the current state, so there is no cached copy to drop.</summary>
    private async Task ApplyAnalysisInvalidationAsync(RbgCanInsight.Analysis.Insight.AnalysisSettingsSection section)
    {
        var plan = RbgCanInsight.Analysis.Insight.AnalysisInvalidation.PlanFor(
            section, IsBusy, _fullAnalysis is not null);
        // Both lighter runs would cancel a running full analysis, and the trace, signal and statistics results of
        // that trace would then never be published. Restart it instead: it reads the new settings itself.
        if (_fullAnalysis is not null && (plan.FullRefresh || plan.RebuildEvents)) await RebuildAnalysisAsync();
        else if (plan.FullRefresh) await RefreshUdsAnalysisAsync();
        else if (plan.RebuildEvents) await RebuildInsightAsync();
        if (plan.RerunCompare && _lastComparePath is { } path && !IsBusy) await CompareWithAsync(path, rememberAsReference: false);
    }

    /// <summary>Re-runs only the vehicle-event pipeline and the diagnostic insight analysers on the open trace.</summary>
    private async Task RebuildInsightAsync()
    {
        var frames = _framesSnapshot;
        if (frames.Count == 0) return;
        var conversations = _insightConversations;
        var transactions = _insightTransactions;
        var catalogs = Mapping.Catalogs;
        var databases = _databases.ToArray();
        var timelines = _timelines;
        var settings = VehicleEventSettings;
        var sourceAt = _analysisSourceAt ?? BuildAnalysisSourceAt(frames, _traceSourceIndex, CurrentTracePhysicalPath);

        _analysisCancellation?.Cancel();
        var cancellation = new System.Threading.CancellationTokenSource();
        _analysisCancellation = cancellation;
        var token = cancellation.Token;

        BusyText = "Rebuilding vehicle events…";
        BusyProgressPercent = null;
        IsBusy = true;
        try
        {
            var (report, spec) = await Task.Run(() =>
            {
                var built = DiagnosticInsightBuilder.Build(frames, conversations, transactions,
                    RbgCanInsight.Analysis.Events.VehicleEventServicesComposer.Compose(settings, databases, catalogs, timelines)
                        .With(SharedPrescan(frames, catalogs, sourceAt)), token, sourceAt: sourceAt);
                return (built, DiagnosticInsightBuilder.SpecRows(transactions, catalogs, token, built.Catalog));
            }, token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(frames, _framesSnapshot)) return;
            PlotEvents = PlotEventBuilder.ToPlotEvents(report.Events);
            Insight.SetReport(report, catalogs, spec);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer analysis.
        }
        catch (Exception exception)
        {
            StatusText = StatusFormat.Failure("Rebuilding the events", exception);
            FileLog.Error("RebuildInsight", exception);
        }
        finally
        {
            if (ReferenceEquals(_analysisCancellation, cancellation))
            {
                _analysisCancellation = null;
                IsBusy = false;
                BusyProgressPercent = null;
            }
            cancellation.Dispose();
        }
    }

    /// <summary>First analysis of a trace shows the panel; later re-analyses (DBC loaded) only refresh a visible one.</summary>
    private void NotifyNextStepsAfterAnalysis(IReadOnlyList<CanFrame> frames)
    {
        if (!ReferenceEquals(_nextStepsFramesRef, frames))
        {
            _nextStepsFramesRef = frames;
            NextSteps.OnTraceOpened();
        }
        else
        {
            NextSteps.OnContextChanged();
        }
    }

    public bool ShowSelectedDiagnosticDidSamples()
    {
        if (CatalogExplorer.SelectedDefinition?.Did is not { } did)
        {
            StatusText = "Select a diagnostic DID definition to locate recorded samples.";
            return false;
        }
        if (!Uds.FocusDidSamples(did))
        {
            StatusText = $"No complete positive UDS response samples for DID 0x{did:X4} " +
                "were recovered from the loaded trace. This does not prove the ECU lacks the DID.";
            return false;
        }
        SelectedNavIndex = 8;
        StatusText = $"Showing recorded DID 0x{did:X4} across all observed " +
            "UDS endpoint groups. Verify endpoint and source frames before assigning an ECU.";
        return true;
    }

    private static string DbcIdentifierText(RbgCanInsight.Dbc.DbcMessage message) =>
        message.Identifier.ToString(message.IsExtended ? "X8" : "X3", System.Globalization.CultureInfo.InvariantCulture) +
        (message.IsExtended ? "x" : string.Empty);

    /// <summary>Only source-backed DID/CAN pairs from the *exact*
    /// DBC name, message ID, frame format and signal declaration are
    /// considered related. A selected physical CAN channel further scopes
    /// the results. A statistical fit alone is never a verified mapping.</summary>
    public IReadOnlyList<UdsCanCorrelationResult> RelatedDidCorrelations(DbcSignalCatalogRow signal)
    {
        var text = signal.Identifier.TrimEnd('x', 'X');
        if (!uint.TryParse(text, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out var identifier))
            return [];

        var extended = signal.Identifier.EndsWith("x", StringComparison.OrdinalIgnoreCase);
        return Uds.CorrelationRows.Where(row =>
                CorrelationSourceIdentity.MatchesDefinition(
                    row, signal.Database, identifier, extended,
                    signal.Message, signal.Signal) &&
                CorrelationSourceIdentity.MatchesObservedChannel(
                    row, DbcInspector.SelectedPhysicalChannel))
            .OrderByDescending(row => row.Confidence).ToArray();
    }

    private void RefreshDbcInspector()
    {
        var selected = _selectedDbcSignal;
        var database = _databases.FirstOrDefault(item => selected is not null &&
            string.Equals(item.Name, selected.Database, StringComparison.OrdinalIgnoreCase));
        var message = database?.AllMessageDefinitions.FirstOrDefault(item =>
            selected is not null &&
            string.Equals(item.Identifier.ToString(item.IsExtended ? "X8" : "X3",
                System.Globalization.CultureInfo.InvariantCulture) + (item.IsExtended ? "x" : string.Empty),
                selected.Identifier, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(item.Name, selected.Message, StringComparison.Ordinal));
        var signal = message?.Signals.FirstOrDefault(item =>
            string.Equals(item.Name, selected?.Signal, StringComparison.Ordinal));
        DbcInspector.Inspect(database, message, signal, _timelines, _decoders, _framesSnapshot);
        DbcValues.SetSource(database, message, signal, _timelines, _framesSnapshot);
        DbcEditor.Select(database, message, signal,
            database is not null && _databasePaths.TryGetValue(database.Name, out var sourcePath)
                ? sourcePath : null);
    }

    public RelayCommand<object> NavigateCommand => _navigateCommand ??= new RelayCommand<object>(parameter =>
    {
        if (parameter is int index)
        {
            SelectedNavIndex = index;
        }
        else if (parameter is string text && int.TryParse(text, out var parsed))
        {
            SelectedNavIndex = parsed;
        }
    });

    /// <summary>Cross-navigation used by context menus in Change Matrix, Byte Matrix, Statistics,
    /// Mapping and the DBC Manager: filter the Trace view by a hex CAN identifier and switch to it,
    /// without the user having to re-type or re-search for the ID by hand.</summary>
    public RelayCommand<string> FilterTraceByIdentifierCommand => _filterTraceByIdentifierCommand ??= new RelayCommand<string>(identifier =>
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            return;
        }

        Trace.SearchText = identifier.TrimEnd('x', 'X');
        Trace.ApplyFilterCommand.Execute(null);
        SelectedNavIndex = 1;
    });

    /// <summary>
    /// Universal search (Ctrl+K) across every catalog the app already builds — decoded signals,
    /// DBC messages, trace identifiers and DIDs — so the user does not have to know in advance
    /// which of the eight workspaces holds what they are looking for.
    /// </summary>
    public IReadOnlyList<GlobalSearchResult> SearchGlobal(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var term = query.Trim();
        var results = new List<GlobalSearchResult>();

        static bool Matches(string term, params string?[] fields) =>
            fields.Any(field => !string.IsNullOrEmpty(field) && field.Contains(term, StringComparison.OrdinalIgnoreCase));

        // Find ALL recorded series, including values that never change. The
        // Change Matrix is not a complete observed-signal catalog, and
        // identical signal names on distinct CAN channels must remain separate
        // hits with explicit physical source identity.
        // One linear scan with bounded result buckets, not OrderBy() of
        // every matching signal. A large DBC can expose tens of thousands
        // of series and this query runs on every typed character.
        // Rank exact name, prefix and other match; prefer already plotted
        // signals within each category. Preserve source catalog order
        // (including CAN channel) for ties.
        var buckets = Enumerable.Range(0, 6)
            .Select(_ => new List<PlotSeriesViewModel>(35)).ToArray();
        foreach (var series in Signals.AllSeries)
        {
            if (!Matches(term, series.SignalName, series.MessageName,
                    series.Transmitter, series.DatabaseName, series.ChannelText,
                    series.IdentifierHex, "0x" + series.IdentifierHex))
                continue;

            var exact = string.Equals(series.SignalName, term, StringComparison.OrdinalIgnoreCase);
            var prefix = !exact && series.SignalName.StartsWith(
                term, StringComparison.OrdinalIgnoreCase);
            var bucket = (exact ? 0 : prefix ? 2 : 4) + (series.IsPlotted ? 0 : 1);
            if (buckets[bucket].Count < 35)
                buckets[bucket].Add(series);
        }
        var observedMatches = buckets.SelectMany(items => items).Take(35);
        foreach (var series in observedMatches)
        {
            results.Add(new GlobalSearchResult(
                "Recorded signal",
                series.SignalName,
                $"{series.DatabaseName} · {series.ChannelText} · {series.MessageName} · " +
                $"0x{series.IdentifierHex} · {series.SampleCount:N0} sample(s)",
                () =>
                {
                    // A result is already tied to one immutable timeline.
                    // Do not guess a network/message identity by display name
                    // or alter the user's other plotted curves.
                    Signals.ChangingOnly = false;
                    Signals.PlottedOnly = false;
                    Signals.SearchText = series.SignalName;
                    Signals.SelectedSeries = series;
                    series.IsPlotted = true;
                    SelectedNavIndex = 3;
                    if (series.Samples.Count > 0)
                        Signals.SeekToTimestamp(series.Samples[^1].TimestampNanoseconds);
                    StatusText = $"Showing {series.DatabaseName}/{series.ChannelText} " +
                        $"{series.MessageName}.{series.SignalName} from recorded CAN evidence.";
                }));
        }

        // Matrix transitions are a separate navigation result, not another
        // anonymous copy of a recorded signal. The matrix is useful when the
        // analyst wants the change history rather than the time plot.
        foreach (var row in Matrix.Rows.Where(row => Matches(term,
            row.SignalName, row.MessageName, row.Ecu, row.IdentifierHex)).Take(12))
        {
            results.Add(new GlobalSearchResult(
                "Change history",
                row.SignalName,
                $"{row.Ecu} · {row.MessageName} · ID {row.IdentifierHex}",
                () =>
                {
                    Matrix.SelectedRow = row;
                    SelectedNavIndex = 4;
                }));
        }

        foreach (var row in DbcMessages.Where(row => Matches(term, row.Name, row.Identifier, row.Database)).Take(15))
        {
            results.Add(new GlobalSearchResult(
                "DBC Message",
                row.Name,
                $"{row.Database} · ID {row.Identifier}",
                () =>
                {
                    SelectedDbcMessage = row;
                    SelectedNavIndex = 2;
                }));
        }

        foreach (var row in StatisticsRows.Where(row => Matches(term, row.MessageName, row.Identifier, row.Ecu)).Take(15))
        {
            results.Add(new GlobalSearchResult(
                "Trace ID",
                string.IsNullOrEmpty(row.MessageName) ? $"ID {row.Identifier}" : row.MessageName,
                $"{row.Ecu} · ID {row.Identifier} · {row.FrameCount:N0} frame(s)",
                () =>
                {
                    SelectedStatisticsRow = row;
                    SelectedNavIndex = 6;
                }));
        }

        foreach (var row in Mapping.Rows.Where(row => Matches(term, row.Name, row.DidHex, row.Description, row.Ecu)).Take(15))
        {
            results.Add(new GlobalSearchResult(
                "DID",
                row.Name,
                $"{row.Ecu} · DID {row.DidHex}",
                () =>
                {
                    Mapping.SelectedRow = row;
                    SelectedNavIndex = 7;
                }));
        }

        return results;
    }

    public RelayCommand<string> OpenStatisticsRowCommand => _openStatisticsRowCommand ??= new RelayCommand<string>(target =>
    {
        if (SelectedStatisticsRow is null)
        {
            StatusText = "Select a statistics row first.";
            return;
        }

        var matchIndex = -1;
        if (string.Equals(target, "last", StringComparison.OrdinalIgnoreCase))
        {
            for (var index = _frames.Count - 1; index >= 0; index--)
            {
                if (MatchesStatisticsRow(_frames[index], SelectedStatisticsRow) &&
                    MatchesStatisticsSource(index, SelectedStatisticsRow))
                {
                    matchIndex = index;
                    break;
                }
            }
        }
        else
        {
            for (var index = 0; index < _frames.Count; index++)
            {
                if (MatchesStatisticsRow(_frames[index], SelectedStatisticsRow) &&
                    MatchesStatisticsSource(index, SelectedStatisticsRow))
                {
                    matchIndex = index;
                    break;
                }
            }
        }

        if (matchIndex < 0)
        {
            StatusText = "No frame found for the selected statistics row.";
            return;
        }

        SelectedNavIndex = 1;
        Trace.JumpToFrameIndex(matchIndex);
        StatusText = $"Opened {SelectedStatisticsRow.SourceName} frame #{matchIndex + 1:N0}.";
    });

    public void OpenTraceHealthRow(TraceHealthRowViewModel? row)
    {
        if (row is null)
        {
            StatusText = "Select a trace health row first.";
            return;
        }

        if (row.FrameIndex < 0 || row.FrameIndex >= _frames.Count)
        {
            StatusText = "No frame found for the selected timing incident.";
            return;
        }

        SelectedNavIndex = 1;
        Trace.JumpToFrameIndex(row.FrameIndex);
        StatusText = $"Opened timing incident for {row.Identifier} at t={row.TimeText}s.";
    }

    private static bool MatchesStatisticsRow(CanFrame frame, StatisticsRowViewModel row) =>
        frame.Channel == row.RawChannel &&
        frame.Identifier == row.RawIdentifier &&
        frame.IsExtended == row.IsExtended;

    private bool MatchesStatisticsSource(int frameIndex, StatisticsRowViewModel row) =>
        row.SourceIndex is not { } source || CurrentFrameSourceAt(frameIndex) == source;

    /// <summary>Applies the stored profile at startup without persisting or announcing anything.</summary>
    public void InitializeNavProfile(bool showAdvanced)
    {
        _showAdvancedViews = showAdvanced;
        _revealedViews.Clear();
        OnPropertyChanged(nameof(ShowAdvancedViews));
        NavAvailabilityVersion++;
    }

    /// <summary>True when the workspace is advanced and not currently available in the nav rail.</summary>
    public bool IsNavHidden(int navIndex) =>
        NavigationProfile.IsHidden(navIndex, _showAdvancedViews) && !_revealedViews.Contains(navIndex);

    private void ApplyNavProfileChange()
    {
        _revealedViews.Clear();
        if (NavigationProfile.IsHidden(_selectedNavIndex, _showAdvancedViews))
            SelectedNavIndex = InvestigationNavIndex;
        NavAvailabilityVersion++;
    }

    /// <summary>After a session, preset, saved analysis or layout opened a view the Essential profile hides,
    /// tell the user once, without blocking, and offer to keep advanced views visible.</summary>
    public void AnnounceRevealedView()
    {
        if (_showAdvancedViews || !_revealedViews.Contains(_selectedNavIndex)) return;
        Notice.Show(
            $"{NavigationProfile.ViewName(_selectedNavIndex)} is an advanced view. It is shown for this session only.",
            "Show advanced views", () => ShowAdvancedViews = true);
    }

    /// <summary>Tells an existing install, once, that advanced views were moved behind a toggle.</summary>
    public void AnnounceEssentialUpgrade() =>
        Notice.Show(
            "The navigation now shows the essential views. Advanced views (Data Studio, UDS Analysis, matrices, statistics, mapping) are one click away.",
            "Show advanced views", () => ShowAdvancedViews = true);

    /// <summary>Replaces a status message that no longer describes the current action (an old failure,
    /// "select two files..." and so on) with the neutral summary. Messages younger than
    /// <paramref name="minimumAge"/> are kept so the status written by the action that is still
    /// completing is never wiped.</summary>
    public void ClearStaleStatus(TimeSpan? minimumAge = null)
    {
        if (IsBusy || string.Equals(_statusText, BaselineStatusText, StringComparison.Ordinal))
            return;
        if (DateTime.UtcNow - _statusSetUtc < (minimumAge ?? TimeSpan.Zero))
            return;
        StatusText = BaselineStatusText;
    }

    private void RestartStatusExpiry()
    {
        var timer = _statusExpiryTimer;
        if (timer is null || _disposed)
            return;
        // StatusText can be set from background work; DispatcherTimer must only be touched on its own dispatcher.
        if (!timer.Dispatcher.CheckAccess())
        {
            timer.Dispatcher.BeginInvoke(new Action(RestartStatusExpiry));
            return;
        }

        timer.Stop();
        timer.Start();
    }

    private void OnStatusExpiryTick(object? sender, EventArgs e)
    {
        _statusExpiryTimer?.Stop();
        if (!_disposed)
            ClearStaleStatus();
    }

}
