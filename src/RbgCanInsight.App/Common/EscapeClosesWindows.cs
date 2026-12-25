using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace RbgCanInsight.App.Common;

/// <summary>Esc closes every secondary window, as in any Windows program. The main window never closes this way, and
/// Esc typed in a text field does nothing, so typed text is not lost.</summary>
public static class EscapeClosesWindows
{
    public static void Register() => EventManager.RegisterClassHandler(typeof(Window), UIElement.KeyDownEvent,
        new KeyEventHandler((sender, e) =>
        {
            if (e.Handled || e.Key != Key.Escape || sender is MainWindow ||
                e.OriginalSource is TextBoxBase or PasswordBox) return;
            e.Handled = true;
            ((Window)sender).Close();
        }));
}
