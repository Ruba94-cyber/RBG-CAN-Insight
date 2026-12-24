using RbgCanInsight.App.Localization;
using System.Windows;
using System.Windows.Input;
using RbgCanInsight.App.Common;
using RbgCanInsight.App.ViewModels;
using RbgCanInsight.TraceIO;

namespace RbgCanInsight.App;

public partial class FaultTestsWindow : Window
{
    private readonly FaultTestsViewModel _viewModel;

    public FaultTestsWindow(MainViewModel main)
    {
        _viewModel = new FaultTestsViewModel(main);
        InitializeComponent();
        TitleBarTheme.Hook(this);
        DataContext = _viewModel;
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(FaultTestsViewModel.HasBaseline)) return;
            PreviousColumn.Visibility = ChangeMsColumn.Visibility = ChangeColumn.Visibility = _viewModel.HasBaseline ? Visibility.Visible : Visibility.Collapsed;
        };
        Closed += (_, _) => _viewModel.Dispose();
    }

    public Task LoadAsync(string path) => _viewModel.LoadAsync(path);

    private async void OnOpenReportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SeamOpenFileDialog { Title = UiText.Message("Open fault test report"), Filter = "Fault test report (RBG_Report_*.csv)|*.csv" };
        if (dialog.ShowDialog(this) == true) await _viewModel.LoadAsync(dialog.FileName);
    }

    private async void OnCompareClick(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.HasReport)
        {
            MessageBox.Show(this, UiText.Get("Open the report of today's run first."), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dialog = new SeamOpenFileDialog { Title = UiText.Message("Open the earlier report"), Filter = "Fault test report (RBG_Report_*.csv)|*.csv" };
        if (dialog.ShowDialog(this) == true) await _viewModel.CompareAsync(dialog.FileName);
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Rows.Count == 0) return;
        var dialog = new SeamSaveFileDialog
        {
            Title = UiText.Message("Export fault reaction check"), Filter = "Excel workbook (*.xlsx)|*.xlsx|CSV (*.csv)|*.csv", FileName = "fault-reaction-check.xlsx"
        };
        if (dialog.ShowDialog(this) != true) return;
        ExportColumn Column(string header, Func<FaultTestRowViewModel, string> value) => new(header, _viewModel.Rows.Select(value).ToArray());
        ExportColumn[] columns =
        [
            Column("Test / loop", r => r.TestText), Column("Requirement", r => r.Requirement), Column("Fault", r => r.FaultText),
            Column("Expected reaction", r => r.Expected), Column("Limit ms", r => r.LimitMs.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Column("Bench verdict", r => r.BenchVerdict), Column("Bench ms", r => r.BenchMs), Column("Recording verdict", r => r.TraceVerdict),
            Column("Recording ms", r => r.TraceMs), Column("Recovery ms", r => r.RecoveryMs), Column("Comparison", r => r.ComparisonText),
            .. _viewModel.HasBaseline
                ? new[] { Column("Earlier report", r => r.PreviousText), Column("Change ms", r => r.ChangeMs), Column("Versus earlier", r => r.ChangeText) }
                : [],
            Column("Remark", r => r.Remark)
        ];
        try
        {
            if (dialog.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) TabularExport.WriteCsv(dialog.FileName, columns);
            else TabularExport.WriteXlsx(dialog.FileName, "Fault reactions", columns);
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, exception.Message, "Export failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnSaveResultClick(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanSaveResult)
        {
            MessageBox.Show(this, Localization.UiText.Get("Open the report and the recording of this run first."), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dialog = new SeamSaveFileDialog
        {
            Title = Localization.UiText.Get("Save check result…"), Filter = "CSV (*.csv)|*.csv", FileName = _viewModel.ResultFileName, InitialDirectory = _viewModel.ReportFolder
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            System.IO.File.WriteAllText(dialog.FileName, _viewModel.BuildResultFile(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(dialog.FileName))!),
                new System.Text.UTF8Encoding(true));
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, exception.Message, "Export failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnSaveExampleClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SeamSaveFileDialog
        {
            Title = Localization.UiText.Get("Save example report…"), Filter = "CSV (*.csv)|*.csv", FileName = "Fault_test_report_example.csv"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            System.IO.File.WriteAllText(dialog.FileName, Analysis.FaultTests.FaultTestReport.Example, new System.Text.UTF8Encoding(false));
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, exception.Message, "Export failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e) => _viewModel.OpenBestFrame();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
