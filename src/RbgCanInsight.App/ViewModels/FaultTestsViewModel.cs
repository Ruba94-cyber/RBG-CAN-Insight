using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using RbgCanInsight.Analysis.FaultTests;
using RbgCanInsight.App.Common;

namespace RbgCanInsight.App.ViewModels;

public sealed class FaultTestRowViewModel(FaultReactionResult result)
{
    private static string Ms(double? value) => value is { } ms ? ms.ToString("0.0", CultureInfo.InvariantCulture) : "—";

    public FaultReactionResult Result { get; } = result;
    public string TestText => $"{Result.Run.Test} / {Result.Run.Loop}";
    public string Requirement => Result.Run.Requirement;
    public string FaultText => $"{Result.Run.FaultText}: {Result.Run.Message}" +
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
    private string _summary = "Open the CSV test report of the RBG CANalyzer Suite, or drag it onto the main window.";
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

    public bool CanSaveForDitm => _report is not null && Rows.Count > 0 && _main.IsTraceLoaded;
    public string ReportFolder => Path.GetDirectoryName(_reportPath) ?? string.Empty;
    public string DitmFileName => _report is null ? string.Empty : FaultVerificationFile.NameFor(_report);

    public string BuildDitmFile(string folder) => FaultVerificationFile.Build(_report!, Rows.Select(row => row.Result).ToArray(),
        _main.TraceWorkspacePaths, folder, typeof(FaultTestsViewModel).Assembly.GetName().Version?.ToString(3) ?? string.Empty);

    public async Task LoadAsync(string path)
    {
        try
        {
            _report = await Task.Run(() => FaultTestReport.Load(path));
            _reportPath = Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _report = null;
            Rows.Clear();
            Summary = "The report could not be read: " + exception.Message;
            return;
        }
        await RefreshAsync();
    }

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
        foreach (var result in results) Rows.Add(new FaultTestRowViewModel(result));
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
