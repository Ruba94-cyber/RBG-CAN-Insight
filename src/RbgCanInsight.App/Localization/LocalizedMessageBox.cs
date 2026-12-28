global using MessageBox = RbgCanInsight.App.Localization.LocalizedMessageBox;

using System.Windows;

namespace RbgCanInsight.App.Localization;

/// <summary>Message boxes with the title and the text in the chosen language; names and error details inside them
/// stay as they are.</summary>
public static class LocalizedMessageBox
{
    public static MessageBoxResult Show(string text, string caption, MessageBoxButton button, MessageBoxImage icon,
        MessageBoxResult defaultResult = MessageBoxResult.None) =>
        System.Windows.MessageBox.Show(UiText.Message(text), UiText.Message(caption), button, icon, defaultResult);

    public static MessageBoxResult Show(Window? owner, string text, string caption, MessageBoxButton button, MessageBoxImage icon,
        MessageBoxResult defaultResult = MessageBoxResult.None) =>
        System.Windows.MessageBox.Show(owner!, UiText.Message(text), UiText.Message(caption), button, icon, defaultResult);
}
