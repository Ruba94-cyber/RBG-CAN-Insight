using RbgCanInsight.App.Localization;
using System.IO;
using System.Windows;
using RbgCanInsight.Analysis;

namespace RbgCanInsight.App;

public partial class MainWindow
{
    /// <summary>Largest size of one exported AI context file (UTF-8 bytes); a bigger document is split into parts.</summary>
    private const long MaxAiExportPartBytes = 600_000;

    /// <summary>Writes a self-contained Markdown description of the loaded trace, already interpreted
    /// with the loaded DBC files, so the user can ask an AI assistant questions about the recording.</summary>
    private async void OnExportForAiClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Frames.Count == 0)
        {
            _viewModel.StatusText = "Load a trace before exporting for AI.";
            return;
        }

        var baseName = RbgCanInsight.Analysis.SourceDisplayName.SafeFileStem(_viewModel.CurrentTracePhysicalPath);
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "trace";
        var dialog = new RbgCanInsight.App.Common.SeamSaveFileDialog
        {
            Title = UiText.Message("Export for AI"),
            Filter = "Markdown (*.md)|*.md",
            DefaultExt = ".md",
            FileName = baseName + "-ai-context.md"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        var started = _viewModel.TryBeginAiExportBackground();
        if (started is not { } export)
        {
            _viewModel.StatusText = "Finish the current trace import before exporting for AI.";
            return;
        }

        var (snapshot, cancellation) = export;
        var token = cancellation.Token;
        var progress = new Progress<(string Stage, double? Percent)>(update =>
            _viewModel.ReportAiExportProgress(update.Stage, update.Percent));

        var target = dialog.FileName;
        try
        {
            _viewModel.StatusText = "Preparing AI context document…";
            // Build the whole document off the UI thread and stage every file under a temporary name before moving it
            // into place, so a failure or cancellation never leaves a partial export at the chosen path. A document
            // that fits one part is written to the chosen file; a larger one is split into <name>-part1.md, ...
            var written = await Task.Run(() =>
            {
                var input = _viewModel.BuildAiTraceContextInput(snapshot, token, progress);
                return AiTraceContextExport.WriteParts(target, input,
                    new AiTraceContextOptions(IncludeRawFrameExcerpt: true, MaxBytesPerPart: MaxAiExportPartBytes,
                        Redactor: new RbgCanInsight.Analysis.Reports.DefaultRedactor(6)),
                    token,
                    progress);
            }, token);
            _viewModel.StatusText = written.Count == 1
                ? $"AI context written to {Path.GetFileName(target)}. It contains decoded trace data: review it before sharing with an external AI service."
                : $"AI context written as {written.Count} parts ({Path.GetFileName(written[0])} ... {Path.GetFileName(written[^1])}). It contains decoded trace data: review it before sharing with an external AI service.";
        }
        catch (OperationCanceledException)
        {
            _viewModel.StatusText = "Export for AI cancelled.";
        }
        catch (Exception ex)
        {
            _viewModel.StatusText = $"Export for AI failed: {ex.Message}";
        }
        finally
        {
            _viewModel.EndAiExport();
        }
    }
}
