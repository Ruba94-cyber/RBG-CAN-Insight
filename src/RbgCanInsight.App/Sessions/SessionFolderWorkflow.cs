using RbgCanInsight.App.Localization;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using RbgCanInsight.App.Common;
using RbgCanInsight.App.ViewModels;
using RbgCanInsight.TraceIO;
using RbgCanInsight.TraceIO.Sessions;

namespace RbgCanInsight.App.Sessions;

/// <summary>"Open session folder…": choose a folder (logger SD card, export folder, a device or session folder), pick one or more
/// log sessions found in it and open them as sources of the workspace. Everything runs on the local disk.</summary>
public static class SessionFolderWorkflow
{
    /// <summary>GUI tests set this variable to a folder so no folder dialog has to be driven. It is honoured only together with
    /// the isolated test root of <see cref="AppStorage"/>, never in a normal run.</summary>
    public const string TestFolderVariable = "RBG_CAN_INSIGHT_GUI_TEST_SESSION_FOLDER";

    /// <summary>The folder chosen without a dialog (tests), or null.</summary>
    public static string? TestFolder()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RBG_CAN_INSIGHT_GUI_TEST_ROOT"))) return null;
        var folder = Environment.GetEnvironmentVariable(TestFolderVariable);
        return string.IsNullOrWhiteSpace(folder) ? null : folder;
    }

    public static async Task RunAsync(MainViewModel vm)
    {
        var owner = Application.Current?.MainWindow;
        var folder = TestFolder() ?? AskForFolder(owner);
        if (folder is null) return;

        LogDiscoveryResult found;
        try
        {
            found = await vm.DiscoverSessionsAsync(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException
                                              or DirectoryNotFoundException)
        {
            vm.StatusText = "The folder could not be read: " + exception.Message;
            MessageBox.Show(owner, "The folder could not be read.\n\n" + exception.Message, "Open session folder",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (found.Sessions.Count == 0)
        {
            var message = SessionPickerModel.EmptyFolderMessage(found);
            vm.StatusText = "No log sessions found in the chosen folder.";
            MessageBox.Show(owner, message, "Open session folder", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var keys = SessionPickerDialog.Ask(owner, found.Root, found.Sessions);
        if (keys is null || keys.Count == 0) return;

        var mode = TraceMergeMode.ByTime;
        if (keys.Count > 1)
        {
            if (TraceMergeModeDialog.Ask(owner, keys.Count) is not { } chosen) return;
            mode = chosen;
        }

        await vm.LoadSessionsWithRememberedDbcAsync(keys, mode);
        if (found.Skipped.Count > 0 && vm.IsTraceLoaded)
            vm.StatusText += " · " + found.Skipped.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                             " file(s) in the folder were left out (unsupported format).";
    }

    private static string? AskForFolder(Window? owner)
    {
        var dialog = new RbgCanInsight.App.Common.SeamOpenFolderDialog { Title = UiText.Message("Open session folder (logger SD card, device folder or log folder)") };
        return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
    }
}
