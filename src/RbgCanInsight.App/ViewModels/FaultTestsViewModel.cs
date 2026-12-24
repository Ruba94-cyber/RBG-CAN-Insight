using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using RbgCanInsight.Analysis.FaultTests;
using RbgCanInsight.App.Common;
using RbgCanInsight.App.Localization;

namespace RbgCanInsight.App.ViewModels;

public sealed class FaultTestRowViewModel(FaultReactionResult result, BaselineTest? baseline = null)
{
    private static string Ms(double? value) => value is { } ms ? ms.ToString("0.0", CultureInfo.InvariantCulture) : "—";

    public FaultReactionResult Result { get; } = result;
    public string TestText => $"{Result.Run.Test} / {Result.Run.Loop}";
    public string Requirement => Result.Run.Requirement;
    public string FaultText => $"{UiText.Get(Result.Run.FaultText)}: {Result.Run.Message}" +
        (Result.Run.Signal.Length > 0 ? "." + Result.Run.Signal : string.Empty);
    public string Expected => Result.Run.Expected;
    public string BenchVerdict => Result.Run.BenchVerdict;
    public string BenchMs => Result.Run.BenchVerdict == "PASS" ? Ms(Result.Run.BenchReactionMs) : "—";
    public string TraceVerdict => VerdictText(Result.Verdict);
    public string TraceMs => Ms(Result.ReactionMs);
    public string RecoveryMs => Ms(Result.RecoveryMs);
    public long LimitMs => Result.Run.LimitMs;
    public string ComparisonText => Result.Comparison switch
    {
        VerdictComparison.Same => "Confirmed",
        VerdictComparison.Different => "DIFFERENT",
        _ => "—"
    };
    public string Remark => Result.Remark;
    public BaselineTest? Baseline { get; } = baseline;
    public string PreviousText => Baseline?.PreviousVerdict is not { } verdict ? "—"
        : Baseline.PreviousMs is { } ms ? $"{verdict} {ms} ms" : verdict;
    public string ChangeMs => Baseline?.DeltaMs is { } ms ? ms.ToString("+0;-0;0", CultureInfo.InvariantCulture) : "—";
    public string ChangeText => Baseline?.Change switch
    {
        BaselineChange.Worse => "WORSE",
        BaselineChange.Slower => "SLOWER",
        BaselineChange.Unchanged => "Unchanged",
        BaselineChange.Faster => "Faster",
        BaselineChange.Fixed => "Fixed",
        BaselineChange.New => "New",
        BaselineChange.LimitChanged => "Limit changed",
        _ => "—"
    };

    public static string VerdictText(TraceVerdict verdict) => verdict switch
    {
        Analysis.FaultTests.TraceVerdict.Pass => "PASS",
        Analysis.FaultTests.TraceVerdict.Fail => "FAIL",
        Analysis.FaultTests.TraceVerdict.Inconclusive => "INCONCLUSIVE",
        _ => "Not verifiable"
    };
}

/// <summary>Test bench report against the recording: every fault reaction measured again from the recorded frames.</summary>
public sealed class FaultTestsViewModel : ObservableObject, IDisposable
{
    private readonly MainViewModel _main;
    private FaultTestReport? _report;
    private string _reportPath = string.Empty;
    private FaultTestReport? _previous;
    private string _baselineSummary = string.Empty;
    private string _summary = "Open the CSV fault test report, or drag it onto the main window.";
    private string _offsetText = "0";
    private FaultTestRowViewModel? _selected;
    private RelayCommand? _openFault;
    private RelayCommand? _openReaction;
    private AsyncCommand? _refresh;
    private int _generation;

    public FaultTestsViewModel(MainViewModel main)
    {
        _main = main;
        _main.PropertyChanged += OnMainChanged;
    }

    public ObservableCollection<FaultTestRowViewModel> Rows { get; } = [];
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    /// <summary>One line on what changed since the earlier report; empty without one.</summary>
    public string BaselineSummary
    {
        get => _baselineSummary;
        private set { if (SetProperty(ref _baselineSummary, value)) OnPropertyChanged(nameof(HasBaseline)); }
    }
    public bool HasBaseline => BaselineSummary.Length > 0;
    public bool HasReport => _report is not null;
    /// <summary>Seconds added to the times of the report. Only needed when the recording was cut or shifted.</summary>
    public string OffsetText { get => _offsetText; set => SetProperty(ref _offsetText, value); }

    public FaultTestRowViewModel? SelectedRow
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value)) return;
            _openFault?.RaiseCanExecuteChanged();
            _openReaction?.RaiseCanExecuteChanged();
        }
    }

    public RelayCommand OpenFaultCommand => _openFault ??= new RelayCommand(
        () => Open(SelectedRow?.Result.FaultFrame), () => SelectedRow?.Result.FaultFrame is not null);
    public RelayCommand OpenReactionCommand => _openReaction ??= new RelayCommand(
        () => Open(SelectedRow?.Result.ReactionFrame), () => SelectedRow?.Result.ReactionFrame is not null);
    public AsyncCommand RefreshCommand => _refresh ??= new AsyncCommand(RefreshAsync);

    public void OpenBestFrame() => Open(SelectedRow?.Result.ReactionFrame ?? SelectedRow?.Result.FaultFrame);

    private void Open(int? frame)
    {
        if (frame is { } index) _main.OpenTraceFrame(index);
    }

    public bool CanSaveResult => _report is not null && Rows.Count > 0 && _main.IsTraceLoaded;
    public string ReportFolder => Path.GetDirectoryName(_reportPath) ?? string.Empty;
    public string ResultFileName => _report is null ? string.Empty : FaultVerificationFile.NameFor(_report);

    public string BuildResultFile(string folder) => FaultVerificationFile.Build(_report!, Rows.Select(row => row.Result).ToArray(),
        _main.TraceWorkspacePaths, folder, typeof(FaultTestsViewModel).Assembly.GetName().Version?.ToString(3) ?? string.Empty);

    public async Task LoadAsync(string path)
    {
        try
        {
            _report = await Task.Run(() => FaultTestReport.Load(path));
            _reportPath = Path.GetFullPath(path);
            ClearBaseline();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _report = null;
            ClearBaseline();
            Rows.Clear();
            Summary = "The report could not be read: " + exception.Message;
            return;
        }
        await RefreshAsync();
    }

    /// <summary>Compares the open report with an earlier one, for example of the previous software of the ECU.</summary>
    public async Task CompareAsync(string path)
    {
        try
        {
            if (string.Equals(Path.GetFullPath(path), _reportPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("This is the open report. Choose an earlier one.");
            _previous = await Task.Run(() => FaultTestReport.Load(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ClearBaseline();
            // The rows still carry the columns of the earlier comparison until they are rebuilt.
            await RefreshAsync();
            BaselineSummary = "The report could not be read: " + exception.Message;
            return;
        }
        await RefreshAsync();
    }

    private void ClearBaseline()
    {
        _previous = null;
        BaselineSummary = string.Empty;
    }

    private static string Name(FaultTestRun run) =>
        $"{(run.Requirement.Length > 0 ? run.Requirement : "Test " + run.Test)} ({UiText.Get(run.FaultText)}: {run.Message})";

    private static string Describe(BaselineComparison c) =>
        $"Compared with {c.Name}: {c.Count(BaselineChange.Worse):N0} worse · {c.Count(BaselineChange.Slower):N0} slower · " +
        $"{c.Count(BaselineChange.Fixed):N0} fixed · {c.Count(BaselineChange.Faster):N0} faster · {c.Count(BaselineChange.Unchanged):N0} unchanged · " +
        $"{c.Count(BaselineChange.NotComparable):N0} not comparable · {c.Count(BaselineChange.New):N0} new" +
        (c.Count(BaselineChange.LimitChanged) is var changed and > 0 ? $" · {changed:N0} limit changed" : string.Empty) +
        (c.NotRun.Count > 0 ? $" · Not run now: {string.Join(", ", c.NotRun.Take(5).Select(Name))}{(c.NotRun.Count > 5 ? ", …" : string.Empty)}" : string.Empty);

    public async Task RefreshAsync()
    {
        if (_report is not { } report) return;
        var generation = ++_generation;
        if (!double.TryParse(OffsetText.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var offset) ||
            !double.IsFinite(offset) || Math.Abs(offset) > 1e7)
        {
            Summary = "The time offset must be a number of seconds, for example 0 or -12.5.";
            return;
        }
        IReadOnlyList<FaultReactionResult>? results;
        try
        {
            results = await _main.VerifyFaultTestsAsync(report, offset * 1000);
        }
        catch (Exception exception)
        {
            FileLog.Error("VerifyFaultTests", exception);
            Summary = "The check failed: " + exception.Message;
            return;
        }
        if (results is null || generation != _generation) return;
        Rows.Clear();
        var baseline = _previous is { } previous ? FaultBaselineComparer.Compare(report, previous) : null;
        foreach (var result in results) Rows.Add(new FaultTestRowViewModel(result, baseline?.Tests.GetValueOrDefault(result.Run.Test)));
        BaselineSummary = baseline is null ? string.Empty : Describe(baseline);
        SelectedRow = null;
        int Count(VerdictComparison c) => results.Count(r => r.Comparison == c);
        Summary = $"{report.Name}: {results.Count:N0} test runs · {Count(VerdictComparison.Same):N0} confirmed by the recording · " +
                  $"{Count(VerdictComparison.Different):N0} different · {Count(VerdictComparison.NotComparable):N0} not comparable" +
                  (report.SkippedLines > 0 ? $" · {report.SkippedLines:N0} unreadable lines" : string.Empty) +
                  (_main.IsTraceLoaded ? string.Empty : " · Open the recording of this run to check it.");
    }

    // The analysis of a trace or a DBC ends with this notification; until then nothing is decoded.
    private void OnMainChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.TraceHealthSummary)) _ = RefreshAsync();
    }

    public void Dispose() => _main.PropertyChanged -= OnMainChanged;
}
