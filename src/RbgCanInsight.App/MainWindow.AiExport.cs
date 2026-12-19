using System.IO;
using System.Windows;
using RbgCanInsight.Analysis;

namespace RbgCanInsight.App;

public partial class MainWindow
{
    /// <summary>Writes a self-contained Markdown description of the loaded trace, already interpreted
    /// with the loaded DBC files, so the user can ask an AI assistant questions about the recording.</summary>
    private async void OnExportForAiClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Frames.Count == 0)
        {
            _viewModel.StatusText = "Load a trace before exporting for AI.";
            return;
        }

        var baseName = Path.GetFileNameWithoutExtension(_viewModel.CurrentTracePhysicalPath);
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "trace";
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export for AI",
            Filter = "Markdown (*.md)|*.md",
            DefaultExt = ".md",
            FileName = baseName + "-ai-context.md"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            _viewModel.StatusText = "Writing AI context document…";
            var input = _viewModel.CreateAiTraceContextInput();
            var target = dialog.FileName;
            await Task.Run(() =>
            {
                using var stream = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
                AiTraceContextExport.Write(stream, input, new AiTraceContextOptions(IncludeRawFrameExcerpt: true));
            });
            _viewModel.StatusText = $"AI context written to {Path.GetFileName(target)}. It contains decoded trace data: review it before sharing with an external AI service.";
        }
        catch (Exception ex)
        {
            _viewModel.StatusText = $"Export for AI failed: {ex.Message}";
        }
    }
}
