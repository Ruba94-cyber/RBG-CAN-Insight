using System.IO;
using Microsoft.Win32;
using RbgCanInsight.Domain;

namespace RbgCanInsight.App.Common;

/// <summary>Test seam for native file dialogs. Every Open/Save/Folder dialog of the app is created through the
/// <c>Seam*Dialog</c> types below. Normally they behave exactly like the framework dialogs. Only when BOTH
/// <c>RBG_CAN_INSIGHT_GUI_TEST_ROOT</c> and <c>RBG_CAN_INSIGHT_GUI_DIALOG_SEAM=1</c> are set (GUI tests on a
/// machine whose native dialog cannot be scripted) no dialog is shown: the answer is read from
/// <c>dialog-answer.txt</c> in the test root, waited for up to ten seconds, and consumed on read.</summary>
public static class FileDialogs
{
    public const string SeamVariable = "RBG_CAN_INSIGHT_GUI_DIALOG_SEAM";
    public const string AnswerFileName = "dialog-answer.txt";
    public static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(10);

    public static bool SeamActive =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RBG_CAN_INSIGHT_GUI_TEST_ROOT")) &&
        Environment.GetEnvironmentVariable(SeamVariable) == "1";

    /// <summary>Waits for and consumes the scripted answer. Null means cancel (also when none arrives in time).</summary>
    public static string? ReadAnswer()
    {
        var path = Path.Combine(Path.GetFullPath(Environment.GetEnvironmentVariable("RBG_CAN_INSIGHT_GUI_TEST_ROOT")!), AnswerFileName);
        var deadline = DateTime.UtcNow + AnswerTimeout;
        do
        {
            try
            {
                if (File.Exists(path))
                {
                    var text = File.ReadAllText(path);
                    File.Delete(path);
                    return text;
                }
            }
            catch (IOException) { /* writer still holds the file */ }
            catch (UnauthorizedAccessException) { }
            Thread.Sleep(50);
        } while (DateTime.UtcNow < deadline);
        return null;
    }
}

public sealed class SeamSaveFileDialog
{
    private readonly SaveFileDialog _inner = new();
    public string Title { get => _inner.Title; set => _inner.Title = value; }
    public string Filter { get => _inner.Filter; set => _inner.Filter = value; }
    public int FilterIndex { get => _inner.FilterIndex; set => _inner.FilterIndex = value; }
    public string FileName { get => _inner.FileName; set => _inner.FileName = value; }
    public string DefaultExt { get => _inner.DefaultExt; set => _inner.DefaultExt = value; }
    public bool AddExtension { get => _inner.AddExtension; set => _inner.AddExtension = value; }
    public bool CheckFileExists { get => _inner.CheckFileExists; set => _inner.CheckFileExists = value; }
    public bool OverwritePrompt { get => _inner.OverwritePrompt; set => _inner.OverwritePrompt = value; }
    public string InitialDirectory { get => _inner.InitialDirectory; set => _inner.InitialDirectory = value; }

    public bool? ShowDialog(System.Windows.Window? owner = null)
    {
        if (!FileDialogs.SeamActive) return owner is null ? _inner.ShowDialog() : _inner.ShowDialog(owner);
        var paths = DialogAnswer.Parse(FileDialogs.ReadAnswer(), DefaultExt, AddExtension || !string.IsNullOrEmpty(DefaultExt));
        if (paths is null) return false;
        FileName = paths[0];
        return true;
    }
}

public sealed class SeamOpenFileDialog
{
    private readonly OpenFileDialog _inner = new();
    private string[]? _seamFiles;
    public string Title { get => _inner.Title; set => _inner.Title = value; }
    public string Filter { get => _inner.Filter; set => _inner.Filter = value; }
    public int FilterIndex { get => _inner.FilterIndex; set => _inner.FilterIndex = value; }
    public string FileName { get => _inner.FileName; set => _inner.FileName = value; }
    public string InitialDirectory { get => _inner.InitialDirectory; set => _inner.InitialDirectory = value; }
    public bool Multiselect { get => _inner.Multiselect; set => _inner.Multiselect = value; }
    public bool CheckFileExists { get => _inner.CheckFileExists; set => _inner.CheckFileExists = value; }
    public string[] FileNames => _seamFiles ?? _inner.FileNames;

    public bool? ShowDialog(System.Windows.Window? owner = null)
    {
        _seamFiles = null;
        if (!FileDialogs.SeamActive) return owner is null ? _inner.ShowDialog() : _inner.ShowDialog(owner);
        var paths = DialogAnswer.Parse(FileDialogs.ReadAnswer());
        if (paths is null) return false;
        if (!Multiselect) paths = paths.Take(1).ToList();
        if (CheckFileExists && paths.Any(p => !File.Exists(p))) return false;
        _seamFiles = paths.ToArray();
        FileName = paths[0];
        return true;
    }
}

public sealed class SeamOpenFolderDialog
{
    private readonly OpenFolderDialog _inner = new();
    public string Title { get => _inner.Title; set => _inner.Title = value; }
    public string FolderName { get => _inner.FolderName; set => _inner.FolderName = value; }
    public string InitialDirectory { get => _inner.InitialDirectory; set => _inner.InitialDirectory = value; }

    public bool? ShowDialog(System.Windows.Window? owner = null)
    {
        if (!FileDialogs.SeamActive) return owner is null ? _inner.ShowDialog() : _inner.ShowDialog(owner);
        var paths = DialogAnswer.Parse(FileDialogs.ReadAnswer());
        if (paths is null || !Directory.Exists(paths[0])) return false;
        FolderName = paths[0];
        return true;
    }
}
