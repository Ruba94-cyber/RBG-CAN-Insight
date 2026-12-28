using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace RbgCanInsight.App.Common;

/// <summary>A row that is built again for every filter or sort says here which data it stands for. Never a position.</summary>
public interface IRowIdentity
{
    object RowKey { get; }
}

/// <summary>Filtering or sorting a table rebuilds its rows and drops the picked one. This keeps the row the user picked:
/// it is selected and brought into view again as soon as it is listed again. Any selection made while the old one is
/// still listed (by the user or by the program, also an empty one) is the new choice. Not for tables whose view model
/// manages the selection itself.</summary>
public static class KeepSelectedRow
{
    private const int LargestTable = 20_000; // above this, looking the row up would slow the window down

    private static int _recording;

    /// <summary>Another recording is open: rows picked in the previous one mean nothing any more.</summary>
    public static void NewRecording() => _recording++;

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
        var recording = _recording;
        var pending = false;
        grid.SelectionChanged += (_, e) =>
        {
            // The local value of Enabled="False" may arrive after the style's: ask every time.
            if (!ReferenceEquals(e.OriginalSource, grid) || !GetEnabled(grid)) return;
            var selected = grid.SelectedItem;
            // Dropped because the rows were rebuilt: not a choice.
            if (selected is null && e.RemovedItems.Count > 0 &&
                e.RemovedItems.Cast<object>().All(row => !grid.Items.Contains(row))) return;
            (wanted, recording) = (selected, _recording);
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
                pending || wanted is null || !GetEnabled(grid)) return;
            pending = true;
            grid.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                pending = false;
                if (wanted is null || recording != _recording || grid.SelectedItem is not null ||
                    grid.Items.Count > LargestTable) return;
                var row = Find(grid, wanted);
                if (row is null) return;
                grid.SetCurrentValue(Selector.SelectedItemProperty, row);
                grid.ScrollIntoView(row);
            }));
        };
    }

    /// <summary>The wanted row, or the row rebuilt from the same data.</summary>
    private static object? Find(DataGrid grid, object wanted)
    {
        var index = grid.Items.IndexOf(wanted);
        if (index >= 0) return grid.Items[index];
        if (wanted is not IRowIdentity identity) return null;
        var key = identity.RowKey;
        foreach (var item in grid.Items)
            if (item is IRowIdentity other && key.Equals(other.RowKey)) return item;
        return null;
    }
}
