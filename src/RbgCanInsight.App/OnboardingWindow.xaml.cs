using System.Windows;
using System.Windows.Input;
using RbgCanInsight.App.Common;

namespace RbgCanInsight.App;

/// <summary>What the user picked on the welcome window.</summary>
public enum WelcomeChoice { OpenDemo, OpenFile, Skip }

/// <summary>
/// Short first-launch welcome: one screen with "Open demo", "Open my file…" and "Skip". Closing it any way
/// (including Esc) counts as Skip and records that the welcome was shown, so it never comes back on its own;
/// it can be reopened with F1 or the Welcome button.
/// </summary>
public partial class OnboardingWindow : Window
{
    public OnboardingWindow()
    {
        InitializeComponent();
        TitleBarTheme.Hook(this);
        Closed += (_, _) => AppSettingsStore.SaveOnboardingShown();
    }

    /// <summary>The picked action. Skip unless a button was used.</summary>
    public WelcomeChoice Choice { get; private set; } = WelcomeChoice.Skip;

    private void Choose(WelcomeChoice choice)
    {
        Choice = choice;
        Close();
    }

    private void OnOpenDemoClick(object sender, RoutedEventArgs e) => Choose(WelcomeChoice.OpenDemo);

    private void OnOpenFileClick(object sender, RoutedEventArgs e) => Choose(WelcomeChoice.OpenFile);

    private void OnSkipClick(object sender, RoutedEventArgs e) => Choose(WelcomeChoice.Skip);

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Choose(WelcomeChoice.Skip);
    }
}
