using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using RbgCanInsight.App.Localization;

namespace RbgCanInsight.App.Common;

/// <summary>Esc closes every secondary window, as in any Windows program. The main window never closes this way, Esc
/// typed in a text field does nothing, and a window where something was typed or changed asks before closing.</summary>
public static class EscapeClosesWindows
{
    private static readonly DependencyProperty ChangedProperty =
        DependencyProperty.RegisterAttached("Changed", typeof(bool), typeof(EscapeClosesWindows));

    public static void Register()
    {
        // Only what the user does counts: a field filled by the program has no keyboard focus.
        EventManager.RegisterClassHandler(typeof(Window), TextBoxBase.TextChangedEvent, new TextChangedEventHandler((sender, e) =>
        {
            if (e.OriginalSource is TextBoxBase { IsKeyboardFocusWithin: true, IsReadOnly: false })
                MarkChanged((Window)sender);
        }));
        EventManager.RegisterClassHandler(typeof(Window), ButtonBase.ClickEvent, new RoutedEventHandler((sender, e) =>
        {
            if (e.OriginalSource is CheckBox or RadioButton) MarkChanged((Window)sender);
        }));
        EventManager.RegisterClassHandler(typeof(Window), Selector.SelectionChangedEvent, new SelectionChangedEventHandler((sender, e) =>
        {
            if (e.OriginalSource is ComboBox { IsKeyboardFocusWithin: true }) MarkChanged((Window)sender);
        }));
        EventManager.RegisterClassHandler(typeof(Window), UIElement.KeyDownEvent, new KeyEventHandler((sender, e) =>
        {
            if (e.Handled || e.Key != Key.Escape || sender is MainWindow ||
                e.OriginalSource is TextBoxBase or PasswordBox) return;
            e.Handled = true;
            var window = (Window)sender;
            // The search window holds nothing to lose.
            if (window is not GlobalSearchWindow && (bool)window.GetValue(ChangedProperty) &&
                LocalizedMessageBox.Show(window, "Close this window? Changes not saved will be lost.", "Close",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            window.Close();
        }));
    }

    private static void MarkChanged(Window window) => window.SetValue(ChangedProperty, true);

    /// <summary>What was typed has been saved or applied: Esc in the window in use closes it without asking.</summary>
    public static void Saved() => Application.Current?.Windows.OfType<Window>()
        .FirstOrDefault(window => window.IsActive)?.ClearValue(ChangedProperty);

    public static void Saved(Window window) => window.ClearValue(ChangedProperty);
}
