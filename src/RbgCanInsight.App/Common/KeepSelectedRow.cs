using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace RbgCanInsight.App.Common;

/// <summary>Filtering or sorting a table rebuilds its rows and drops the picked one, or picks another. This keeps the
/// row the user picked: it is selected and brought into view again as soon as it is listed again.</summary>
public static class KeepSelectedRow
{
    private const int LargestTable = 100_000; // above this, looking the row up would slow the window down
    private const int LargestRebuiltTable = 20_000;

    // Set by the table style (a class handler for Loaded does not reach every table).
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(KeepSelectedRow), new PropertyMetadata(false, (element, e) =>
        {
            if (element is DataGrid grid && e.NewValue is true && !(bool)grid.GetValue(WatchedProperty))
            {
                grid.SetValue(WatchedProperty, true);
                Watch(grid);
            }
        }));

    private static readonly DependencyProperty WatchedProperty =
        DependencyProperty.RegisterAttached("Watched", typeof(bool), typeof(KeepSelectedRow));

    public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);

    public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);

    private static void Watch(DataGrid grid)
    {
        object? wanted = grid.SelectedItem;
        var pending = false;
        grid.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, grid) || grid.SelectedItem is not { } selected ||
                grid.Items.Count > LargestTable) return;
            // While the rows are being rebuilt the program may select the first one: that does not replace the choice.
            if (!pending || grid.IsKeyboardFocusWithin || (grid.IsMouseOver && Mouse.LeftButton == MouseButtonState.Pressed))
                wanted = selected;
        };
        // A sorted table may move the picked row far away: follow it.
        grid.Sorting += (_, _) => grid.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (grid.SelectedItem is { } selected) grid.ScrollIntoView(selected);
        }));
        ((INotifyCollectionChanged)grid.Items).CollectionChanged += (_, e) =>
        {
            // A filtered table is emptied and then filled row by row.
            if (e.Action is not (NotifyCollectionChangedAction.Reset or NotifyCollectionChangedAction.Add) ||
                pending || wanted is null) return;
            pending = true;
            grid.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                pending = false;
                if (wanted is null || grid.Items.Count > LargestTable || grid.SelectedItems.Count > 1 ||
                    grid.SelectedIndex > 0 || Equals(grid.SelectedItem, wanted)) return; // another row: chosen on purpose
                var index = Find(grid, wanted);
                if (index < 0 || Equals(grid.SelectedItem, grid.Items[index])) return;
                grid.SetCurrentValue(Selector.SelectedItemProperty, grid.Items[index]);
                grid.ScrollIntoView(grid.Items[index]);
            }));
        };
    }

    /// <summary>The wanted row, or the row rebuilt from the same data: same texts and numbers in every property.</summary>
    private static int Find(DataGrid grid, object wanted)
    {
        var index = grid.Items.IndexOf(wanted);
        if (index >= 0 || grid.Items.Count > LargestRebuiltTable) return index;
        var key = Key(wanted);
        for (var i = 0; i < grid.Items.Count; i++)
            if (grid.Items[i].GetType() == wanted.GetType() && Key(grid.Items[i]) == key) return i;
        return -1;
    }

    private static string Key(object row) => string.Join('\u001f', row.GetType().GetProperties()
        .Where(p => p.GetIndexParameters().Length == 0 &&
                    (p.PropertyType.IsPrimitive || p.PropertyType.IsEnum || p.PropertyType == typeof(string)))
        .Select(p => Convert.ToString(p.GetValue(row), CultureInfo.InvariantCulture)));
}
