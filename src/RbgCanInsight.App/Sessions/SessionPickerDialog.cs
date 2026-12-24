using RbgCanInsight.App.Localization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using RbgCanInsight.App.Common;
using RbgCanInsight.TraceIO.Sessions;

namespace RbgCanInsight.App.Sessions;

/// <summary>One line of the session picker: a catalog row plus the display texts of the warning column.</summary>
public sealed record SessionPickerRow(LogSessionCatalogRow Catalog)
{
    public string Device => Catalog.Device;
    public string Session => Catalog.DisplayName;
    public string Start => Catalog.Start;
    public string End => Catalog.End;
    public string Duration => Catalog.Duration;
    public int Files => Catalog.FileCount;
    public string Size => Catalog.Size;
    public string Warnings => SessionPickerModel.WarningText(Catalog);
    public string WarningsTooltip => SessionPickerModel.WarningTooltip(Catalog);

    /// <summary>Row text used by UI Automation and logs: the display name only, never the raw session key or path.</summary>
    public override string ToString() => string.IsNullOrWhiteSpace(Device) ? Session : $"{Session} ({Device})";
}

/// <summary>Modal list of the log sessions found in a folder. Several sessions can be selected; the caller then asks how they
/// are merged. Column headers sort through <see cref="SessionPickerModel"/> so sizes and durations sort by value, not by text.</summary>
public sealed class SessionPickerDialog : Window
{
    private readonly IReadOnlyList<LogSession> _sessions;
    private readonly DataGrid _grid;
    private readonly TextBlock _summary;
    private readonly Button _open;
    private SessionPickerSort _sort = SessionPickerSort.Start;
    private bool _descending;
    private IReadOnlyList<LogSessionCatalogRow> _displayed = [];

    private SessionPickerDialog(string root, IReadOnlyList<LogSession> sessions)
    {
        _sessions = sessions;
        Title = SessionPickerModel.Title(root, sessions.Count);
        Width = 1020;
        Height = 460;
        MinWidth = 640;
        MinHeight = 280;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "BackgroundBrush");
        TitleBarTheme.Hook(this);

        _grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            SelectionMode = DataGridSelectionMode.Extended,
            SelectionUnit = DataGridSelectionUnit.FullRow,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            CanUserSortColumns = true,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            Margin = new Thickness(0, 8, 0, 8)
        };
        AutomationProperties.SetAutomationId(_grid, "sessions.grid");
        AutomationProperties.SetName(_grid, "Log sessions");
        AddColumn("Device", nameof(SessionPickerRow.Device), 90, SessionPickerSort.Device);
        AddColumn("Session", nameof(SessionPickerRow.Session), 190, null);
        AddColumn("Start", nameof(SessionPickerRow.Start), 160, SessionPickerSort.Start);
        AddColumn("End", nameof(SessionPickerRow.End), 160, null);
        AddColumn("Duration", nameof(SessionPickerRow.Duration), 100, SessionPickerSort.Duration);
        AddColumn("Files", nameof(SessionPickerRow.Files), 55, SessionPickerSort.Files);
        AddColumn("Size", nameof(SessionPickerRow.Size), 75, SessionPickerSort.Size);
        var warningColumn = new DataGridTextColumn
        {
            Header = UiText.Message("Warnings"),
            Binding = new System.Windows.Data.Binding(nameof(SessionPickerRow.Warnings)),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            MinWidth = 120,
            CanUserSort = false
        };
        var warningStyle = new Style(typeof(TextBlock));
        warningStyle.Setters.Add(new Setter(TextBlock.ToolTipProperty, new System.Windows.Data.Binding(nameof(SessionPickerRow.WarningsTooltip))));
        warningStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        warningColumn.ElementStyle = warningStyle;
        _grid.Columns.Add(warningColumn);
        var rowStyle = new Style(typeof(DataGridRow));
        rowStyle.Setters.Add(new Setter(AutomationProperties.NameProperty, new System.Windows.Data.Binding(".") { Mode = System.Windows.Data.BindingMode.OneWay }));
        _grid.RowStyle = rowStyle;
        _grid.Sorting += OnSorting;
        _grid.SelectionChanged += (_, _) => RefreshSelection();
        _grid.MouseDoubleClick += (_, e) =>
        {
            if (_grid.SelectedItems.Count > 0 && e.OriginalSource is FrameworkElement { DataContext: SessionPickerRow }) Accept();
        };

        _summary = new TextBlock { Text = UiText.Message("No session selected."), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(_summary, "sessions.summary");
        _open = new Button { Content = UiText.Message("Open"), IsDefault = true, Width = 90, Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
        AutomationProperties.SetAutomationId(_open, "sessions.open");
        AutomationProperties.SetName(_open, "Open selected sessions");
        _open.Click += (_, _) => Accept();
        var cancel = new Button { Content = UiText.Message("Cancel"), IsCancel = true, Width = 90 };
        AutomationProperties.SetAutomationId(cancel, "sessions.cancel");
        AutomationProperties.SetName(cancel, "Cancel");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(_open);
        buttons.Children.Add(cancel);

        var hint = new TextBlock
        {
            Text = UiText.Message("Select one or more sessions (Ctrl or Shift for several). Each session opens as one source, all of its split files merged in time order."),
            TextWrapping = TextWrapping.Wrap
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var bottom = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(buttons, Dock.Right);
        bottom.Children.Add(buttons);
        bottom.Children.Add(_summary);

        var panel = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(hint, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        panel.Children.Add(hint);
        panel.Children.Add(bottom);
        panel.Children.Add(_grid);
        Content = panel;

        Display(selectedKeys: sessions.Count == 1 ? [sessions[0].Key.ToString()] : []);
    }

    private void AddColumn(string header, string path, double width, SessionPickerSort? sort)
    {
        var column = new DataGridTextColumn
        {
            Header = header,
            Binding = new System.Windows.Data.Binding(path),
            Width = width,
            CanUserSort = sort is not null
        };
        if (sort is { } value) column.SetValue(SortColumnProperty, value);
        _grid.Columns.Add(column);
    }

    private static readonly DependencyProperty SortColumnProperty =
        DependencyProperty.RegisterAttached("SortColumn", typeof(SessionPickerSort?), typeof(SessionPickerDialog));

    private void OnSorting(object? sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        if (e.Column.GetValue(SortColumnProperty) is not SessionPickerSort sort) return;
        _descending = _sort == sort && !_descending;
        _sort = sort;
        var keys = SelectedKeys();
        Display(keys);
        foreach (var column in _grid.Columns) column.SortDirection = null;
        e.Column.SortDirection = _descending
            ? System.ComponentModel.ListSortDirection.Descending
            : System.ComponentModel.ListSortDirection.Ascending;
    }

    private HashSet<string> SelectedKeys() =>
        [.. _grid.SelectedItems.OfType<SessionPickerRow>().Select(row => row.Catalog.KeyText)];

    private void Display(IEnumerable<string> selectedKeys)
    {
        var keys = selectedKeys.ToHashSet(StringComparer.Ordinal);
        _displayed = SessionPickerModel.Sort(_sessions, _sort, _descending);
        var rows = _displayed.Select(row => new SessionPickerRow(row)).ToList();
        _grid.ItemsSource = rows;
        foreach (var row in rows.Where(row => keys.Contains(row.Catalog.KeyText)))
            _grid.SelectedItems.Add(row);
        RefreshSelection();
    }

    private void RefreshSelection()
    {
        var selected = _grid.SelectedItems.OfType<SessionPickerRow>().Select(row => row.Catalog).ToList();
        _summary.Text = SessionPickerModel.SelectionSummary(selected, _sessions);
        _open.IsEnabled = selected.Count > 0;
    }

    private void Accept()
    {
        if (_grid.SelectedItems.Count == 0) return;
        DialogResult = true;
    }

    /// <summary>Keys of the chosen sessions in display order, or null when the dialog was cancelled.</summary>
    public static IReadOnlyList<string>? Ask(Window? owner, string root, IReadOnlyList<LogSession> sessions)
    {
        var dialog = new SessionPickerDialog(root, sessions) { Owner = owner };
        if (dialog.ShowDialog() != true) return null;
        var selected = dialog._grid.SelectedItems.OfType<SessionPickerRow>().Select(row => row.Catalog).ToList();
        return SessionPickerModel.KeysInOrder(selected, dialog._displayed);
    }
}
