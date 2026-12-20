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

        var baseName = RbgCanInsight.Analysis.SourceDisplayName.SafeFileStem(_viewModel.CurrentTracePhysicalPath);
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "trace";
        var dialog = new RbgCanInsight.App.Common.SeamSaveFileDialog
        {
            Title = "Export for AI",
            Filter = "Markdown (*.md)|*.md",
            DefaultExt = ".md",
            FileName = baseName + "-ai-context.md"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        var input = _viewModel.TryBeginAiExport();
        if (input is null)
        {
            _viewModel.StatusText = "Finish the current trace import before exporting for AI.";
            return;
        }

        var target = dialog.FileName;
        var temp = target + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            _viewModel.StatusText = "Writing AI context document…";
            // Build the whole document first, write it to a temporary file and move it into place, so a failure
            // never leaves a partial export at the chosen path.
            await Task.Run(() =>
            {
                var text = AiTraceContextExport.Build(input, new AiTraceContextOptions(IncludeRawFrameExcerpt: true));
                File.WriteAllText(temp, text, new System.Text.UTF8Encoding(false));
                File.Move(temp, target, overwrite: true);
            });
            _viewModel.StatusText = $"AI context written to {Path.GetFileName(target)}. It contains decoded trace data: review it before sharing with an external AI service.";
        }
        catch (Exception ex)
        {
            _viewModel.StatusText = $"Export for AI failed: {ex.Message}";
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            _viewModel.EndAiExport();
        }
    }
}
