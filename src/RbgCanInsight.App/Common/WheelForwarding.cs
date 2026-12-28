using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace RbgCanInsight.App.Common;

/// <summary>A table or text box inside a scrolling page keeps the mouse wheel even when it has nothing more to scroll,
/// so the page seems stuck. In that case the wheel is passed on to the page around it.</summary>
public static class WheelForwarding
{
    public static void Register() => EventManager.RegisterClassHandler(typeof(ScrollViewer),
        UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnPreviewMouseWheel));

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var viewer = (ScrollViewer)sender;
        // Only the innermost viewer under the pointer decides; the ones around it see the event first and do nothing.
        if (e.Handled || e.Delta == 0 || !PassesOn(Keyboard.Modifiers) || !ReferenceEquals(Nearest(e.OriginalSource as DependencyObject), viewer)) return;
        if (CanScroll(viewer, e.Delta)) return;
        for (var outer = Nearest(Parent(viewer)); outer is not null; outer = Nearest(Parent(outer)))
        {
            if (!CanScroll(outer, e.Delta)) continue;
            e.Handled = true;
            outer.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = outer
            });
            return;
        }
    }

    /// <summary>With Ctrl or Shift the wheel means something else (zoom or pan of a plot): it stays where it is.</summary>
    public static bool PassesOn(ModifierKeys modifiers) => (modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == 0;

    private static bool CanScroll(ScrollViewer viewer, int delta) =>
        delta > 0 ? viewer.VerticalOffset > 0 : viewer.VerticalOffset < viewer.ScrollableHeight - 0.5;

    private static ScrollViewer? Nearest(DependencyObject? from)
    {
        while (from is not null and not ScrollViewer) from = Parent(from);
        return from as ScrollViewer;
    }

    private static DependencyObject? Parent(DependencyObject child) =>
        child is Visual ? VisualTreeHelper.GetParent(child) : LogicalTreeHelper.GetParent(child);
}
