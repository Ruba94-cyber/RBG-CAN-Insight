using RbgCanInsight.App.Localization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using RbgCanInsight.App.Common;
using RbgCanInsight.TraceIO;

namespace RbgCanInsight.App;

/// <summary>Small modal dialog asking for the time window of a partial trace load (seconds as shown in the Trace view).</summary>
public sealed class TraceWindowDialog : Window
{
    private readonly TextBox _from = new() { Text = "0", MinWidth = 90, Margin = new Thickness(0, 0, 16, 0) };
    private readonly TextBox _to = new() { Text = "60", MinWidth = 90 };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private TraceLoadWindow _result;

    private TraceWindowDialog()
    {
        Title = UiText.Message("Open time window");
        SizeToContent = SizeToContent.Height;
        Width = 460;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "BackgroundBrush");
        TitleBarTheme.Hook(this);
        AutomationProperties.SetAutomationId(this, "window.dialog");
        AutomationProperties.SetAutomationId(_from, "window.from");
        AutomationProperties.SetName(_from, "Window start in seconds");
        AutomationProperties.SetAutomationId(_to, "window.to");
        AutomationProperties.SetName(_to, "Window end in seconds");
        AutomationProperties.SetAutomationId(_error, "window.error");
        _error.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");

        var ok = new Button { Content = UiText.Message("Open"), IsDefault = true, Width = 80, Margin = new Thickness(0, 12, 8, 0) };
        var cancel = new Button { Content = UiText.Message("Cancel"), IsCancel = true, Width = 80, Margin = new Thickness(0, 12, 0, 0) };
        AutomationProperties.SetAutomationId(ok, "window.ok");
        AutomationProperties.SetAutomationId(cancel, "window.cancel");
        ok.Click += (_, _) =>
        {
            if (TraceWindowText.TryParse(_from.Text, _to.Text, out _result, out var error)) DialogResult = true;
            else _error.Text = error;
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var fields = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        fields.Children.Add(new TextBlock { Text = UiText.Message("From (s)"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        fields.Children.Add(_from);
        fields.Children.Add(new TextBlock { Text = UiText.Message("To (s)"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        fields.Children.Add(_to);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock
        {
            Text = UiText.Message("Load only the frames inside this time window. Statistics and analyses then cover the window only, and a banner says so."),
            TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(fields);
        panel.Children.Add(_error);
        panel.Children.Add(buttons);
        Content = panel;
    }

    /// <summary>The chosen window, or null when cancelled.</summary>
    public static TraceLoadWindow? Ask(Window? owner)
    {
        var dialog = new TraceWindowDialog { Owner = owner };
        return dialog.ShowDialog() == true ? dialog._result : null;
    }
}
