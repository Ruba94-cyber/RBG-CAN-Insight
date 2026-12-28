using System.IO;
using System.Windows;
using RbgCanInsight.App.Common;

namespace RbgCanInsight.App;

public partial class App : Application
{
    /// <summary>Existing files named on the command line; the main window opens them.</summary>
    internal static IReadOnlyList<string> StartupFiles { get; private set; } = [];

    protected override void OnStartup(StartupEventArgs e)
    {
        StartupFiles = e.Args.Where(File.Exists).Select(Path.GetFullPath).ToArray();
        // One number format everywhere (0.5 s, 50.0 %): the UI mixed culture-formatted and invariant text.
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        Localization.UiText.Use(AppSettingsStore.LoadLanguageIndex());
        // Apply the saved color palette before the main window is constructed so it never
        // flashes with an unthemed/default look.
        ThemeManager.Apply(AppSettingsStore.LoadThemeIndex());
        Common.WheelForwarding.Register();
        Common.EscapeClosesWindows.Register();
        Common.FitWindowsToScreen.Register();
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            FileLog.Error("DispatcherUnhandledException", args.Exception);
            MessageBox.Show(
                args.Exception.Message,
                "RBG CAN Insight — unexpected error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception)
            {
                FileLog.Error("UnhandledException", exception);
            }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            FileLog.Error("UnobservedTaskException", args.Exception);
            args.SetObserved();
        };
    }
}
