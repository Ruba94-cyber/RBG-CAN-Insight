using RbgCanInsight.App.Localization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using RbgCanInsight.Analysis;
using RbgCanInsight.App.Common;

namespace RbgCanInsight.App;

/// <summary>Reorderable and resizable panels inside the Trace, Signals and DBC Manager views. Each panel gets a
/// slim header (drag handle, Move up/down, context menu); the view's rows are rearranged by moving the very same
/// RowDefinition and element instances, so named rows, bindings, scroll positions and selections are untouched.</summary>
public partial class MainWindow
{
    private const string PanelDragFormat = "rbg.panel";

    private sealed class PanelSpec
    {
        public required string Id { get; init; }
        public required string Title { get; init; }
        public required UIElement[] Elements { get; init; }
        /// <summary>The panel's own rows, in their original order; elements keep their offset inside this block.</summary>
        public required RowDefinition[] Rows { get; init; }
        public required int FirstOriginalRow { get; init; }
        public bool IsFill { get; init; }
        public bool CanHide { get; init; }
        public GridSplitter? Splitter { get; init; }
        public RowDefinition? SplitterRow { get; init; }
        /// <summary>The row the splitter resizes (fixed height panels only).</summary>
        public RowDefinition? ResizeRow { get; init; }
        public double DefaultSize { get; init; }
        public RowDefinition HeaderRow { get; } = new() { Height = GridLength.Auto };
        public Border Header { get; set; } = null!;
        public StackPanel HeaderButtons { get; set; } = null!;
        public Button UpButton { get; set; } = null!;
        public Button DownButton { get; set; } = null!;
        public int[] ElementOffsets { get; set; } = [];
        /// <summary>Set for panels that share a splitter boundary: header and content live in ONE grid row (inside this
        /// wrapper), so a GridSplitter next to the panel resizes the panel itself and never an Auto header row.</summary>
        public Grid? Wrapper { get; set; }
    }

    /// <summary>Height of a panel header including its bottom gap; added to the rows of wrapped panels.</summary>
    internal const double PanelHeaderAllowance = 20;

    private sealed class PanelViewSpec
    {
        public required string Id { get; init; }
        public required Grid Grid { get; init; }
        public required List<PanelSpec> Panels { get; init; }
        public Button? ResetButton { get; set; }
        public string[] DefaultOrder => Panels.Select(p => p.Id).ToArray();
    }

    private readonly List<PanelViewSpec> _panelViews = [];
    private PanelLayoutSet _panelLayouts = new();

    private void InitializePanelLayouts()
    {
        _panelLayouts = AppSettingsStore.LoadPanelLayouts();

        RegisterPanelView("trace", TraceRootGrid,
        [
            Panel(TraceRootGrid, "tools", "Source and tools", [TraceTopScroll], [0], canHide: false),
            Panel(TraceRootGrid, "overview", "Frame density", [TraceOverviewBorder], [1], canHide: false,
                splitter: TraceOverviewSplitter, splitterRow: 2, resizeRow: TraceOverviewRow, defaultSize: 48),
            Panel(TraceRootGrid, "frames", "Frames", [TraceGrid, TraceEmptyState], [3, 3], canHide: false, fill: true),
        ]);
        RegisterPanelView("dbc", DbcRootGrid,
        [
            Panel(DbcRootGrid, "actions", "Actions and search", [DbcActionsRow, DbcFilterRow], [0, 1], canHide: false),
            Panel(DbcRootGrid, "comparison", "Definition comparison", [DbcDefinitionDiffExpander], [2], canHide: true),
            Panel(DbcRootGrid, "catalog", "Databases, messages and signals", [DbcMasterDetailGrid], [3], canHide: false, fill: true),
        ]);
        RegisterPanelView("signals", SignalsRootGrid,
        [
            Panel(SignalsRootGrid, "toolbars", "Plot actions and view options", [SignalsPrimaryToolbar, SignalsViewToolbar], [0, 1], canHide: false),
            Panel(SignalsRootGrid, "plot", "Plot", [SignalsPlotGrid], [2], canHide: false, fill: true),
            Panel(SignalsRootGrid, "list", "Watch list and signals", [SignalsListGrid], [4], canHide: false,
                splitter: SignalsListSplitter, splitterRow: 3, resizeRow: SignalsRootGrid.RowDefinitions[4], defaultSize: 220),
        ]);

        foreach (var view in _panelViews)
            ApplyPanelLayout(view, applySizes: true, forceDefaultSizes: false);
    }

    private static PanelSpec Panel(Grid grid, string id, string title, UIElement[] elements, int[] elementRows, bool canHide,
        bool fill = false, GridSplitter? splitter = null, int splitterRow = -1, RowDefinition? resizeRow = null, double defaultSize = 0)
    {
        var firstRow = elementRows.Min();
        var lastRow = Math.Max(elementRows.Max(), resizeRow is null ? 0 : grid.RowDefinitions.IndexOf(resizeRow));
        var rows = Enumerable.Range(firstRow, lastRow - firstRow + 1).Select(i => grid.RowDefinitions[i]).ToArray();
        return new PanelSpec
        {
            Id = id,
            Title = title,
            Elements = elements,
            Rows = rows,
            FirstOriginalRow = firstRow,
            IsFill = fill,
            CanHide = canHide,
            Splitter = splitter,
            SplitterRow = splitterRow >= 0 ? grid.RowDefinitions[splitterRow] : null,
            ResizeRow = resizeRow,
            DefaultSize = defaultSize,
            ElementOffsets = elementRows.Select(r => r - firstRow).ToArray()
        };
    }

    private void RegisterPanelView(string viewId, Grid grid, PanelSpec[] panels)
    {
        var view = new PanelViewSpec { Id = viewId, Grid = grid, Panels = panels.ToList() };
        var viewHasSplitter = view.Panels.Any(p => p.ResizeRow is not null);
        foreach (var panel in view.Panels)
        {
            BuildPanelHeader(view, panel);
            if (viewHasSplitter && (panel.Rows.Length == 1 || panel.Rows.All(r => r.Height.IsAuto)))
                WrapPanel(grid, panel);
            else
                grid.Children.Add(panel.Header);
            if (panel.Splitter is not null)
            {
                AutomationProperties.SetAutomationId(panel.Splitter, $"layout.splitter.{viewId}.{panel.Id}");
                panel.Splitter.DragCompleted += (_, _) => OnPanelSplitterDragCompleted(view, panel);
            }

            if (panel.CanHide)
                panel.Header.SetBinding(UIElement.VisibilityProperty,
                    new Binding(nameof(UIElement.Visibility)) { Source = panel.Elements[0] });
        }

        view.ResetButton = new Button
        {
            Content = Localization.UiText.Get("Reset layout"),
            Style = (Style)FindResource("SubtleButton"),
            Padding = new Thickness(6, 0, 6, 0), MinHeight = 0, MinWidth = 0, FontSize = 10, Height = 16,
            ToolTip = UiText.Message("Restore the default panel order and sizes of this view")
        };
        AutomationProperties.SetAutomationId(view.ResetButton, $"layout.reset.{viewId}");
        AutomationProperties.SetName(view.ResetButton, "Reset layout");
        view.ResetButton.Click += (_, _) => ResetPanelLayout(view);
        _panelViews.Add(view);
    }

    private static void WrapPanel(Grid grid, PanelSpec panel)
    {
        var wrapper = new Grid();
        wrapper.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        // The wrapper mirrors the panel's original rows below the header; the root grid keeps only the first one.
        foreach (var original in panel.Rows)
            wrapper.RowDefinitions.Add(new RowDefinition
                { Height = panel.Rows.Length == 1 ? new GridLength(1, GridUnitType.Star) : original.Height });
        for (var e = 0; e < panel.Elements.Length; e++)
        {
            grid.Children.Remove(panel.Elements[e]);
            Grid.SetRow(panel.Elements[e], 1 + panel.ElementOffsets[e]);
            wrapper.Children.Add(panel.Elements[e]);
        }
        Grid.SetRow(panel.Header, 0);
        wrapper.Children.Add(panel.Header);
        grid.Children.Add(wrapper);
        panel.Wrapper = wrapper;

        // The header now lives inside the panel's row, so a sized row grows by the header height.
        var row = panel.Rows[0];
        if (row.MinHeight > 0) row.MinHeight += PanelHeaderAllowance;
        if (!double.IsInfinity(row.MaxHeight)) row.MaxHeight += PanelHeaderAllowance;
        if (row.Height.IsAbsolute) row.Height = new GridLength(row.Height.Value + PanelHeaderAllowance);
    }

    private void BuildPanelHeader(PanelViewSpec view, PanelSpec panel)
    {
        var handle = new TextBlock
        {
            Text = "\u22EE\u22EE", FontSize = 11, Margin = new Thickness(2, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.SizeAll, Foreground = (Brush)FindResource("TextSecondaryBrush"),
            Focusable = true,
            ToolTip = UiText.Message("Drag to reorder this panel (Alt+Up / Alt+Down with keyboard, or use Move up / Move down)")
        };
        AutomationProperties.SetAutomationId(handle, $"layout.handle.{view.Id}.{panel.Id}");
        AutomationProperties.SetName(handle, $"{UiText.Get("Drag handle")} {UiText.Get(panel.Title)}");
        AutomationProperties.SetHelpText(handle, UiText.Get("Press Alt+Up or Alt+Down to reorder this panel."));
        handle.KeyDown += (_, e) =>
        {
            if (e.Key == Key.System && Keyboard.Modifiers == ModifierKeys.Alt)
            {
                if (e.SystemKey == Key.Up)
                {
                    MovePanel(view, panel, -1);
                    handle.Focus();
                    e.Handled = true;
                }
                else if (e.SystemKey == Key.Down)
                {
                    MovePanel(view, panel, 1);
                    handle.Focus();
                    e.Handled = true;
                }
            }
        };
        Point? dragStart = null;
        handle.MouseLeftButtonDown += (_, e) => dragStart = e.GetPosition(null);
        handle.MouseLeftButtonUp += (_, _) => dragStart = null;
        handle.MouseMove += (_, e) =>
        {
            if (dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var now = e.GetPosition(null);
            if (Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            dragStart = null;
            DragDrop.DoDragDrop(handle, new DataObject(PanelDragFormat, $"{view.Id}|{panel.Id}"), DragDropEffects.Move);
        };

        var title = new TextBlock
        {
            Text = Localization.UiText.Get(panel.Title), FontSize = 10, VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)FindResource("TextSecondaryBrush")
        };
        panel.UpButton = SmallPanelButton("\u25B2", "Move up", $"layout.moveUp.{view.Id}.{panel.Id}", () => MovePanel(view, panel, -1));
        panel.DownButton = SmallPanelButton("\u25BC", "Move down", $"layout.moveDown.{view.Id}.{panel.Id}", () => MovePanel(view, panel, 1));

        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(panel.UpButton);
        right.Children.Add(panel.DownButton);
        panel.HeaderButtons = right;
        var dock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(right);
        DockPanel.SetDock(handle, Dock.Left);
        dock.Children.Add(handle);
        dock.Children.Add(title);

        var menu = new ContextMenu();
        var up = new MenuItem { Header = UiText.Message("Move up") };
        var down = new MenuItem { Header = UiText.Message("Move down") };
        var reset = new MenuItem { Header = Localization.UiText.Get("Reset layout") };
        AutomationProperties.SetAutomationId(up, $"layout.menu.moveUp.{view.Id}.{panel.Id}");
        AutomationProperties.SetAutomationId(down, $"layout.menu.moveDown.{view.Id}.{panel.Id}");
        AutomationProperties.SetAutomationId(reset, $"layout.menu.reset.{view.Id}.{panel.Id}");
        up.Click += (_, _) => MovePanel(view, panel, -1);
        down.Click += (_, _) => MovePanel(view, panel, 1);
        reset.Click += (_, _) => ResetPanelLayout(view);
        menu.Items.Add(up);
        menu.Items.Add(down);
        menu.Items.Add(new Separator());
        menu.Items.Add(reset);
        menu.Opened += (_, _) =>
        {
            var layout = _panelLayouts.Get(view.Id, view.DefaultOrder);
            up.IsEnabled = layout.CanMoveUp(panel.Id);
            down.IsEnabled = layout.CanMoveDown(panel.Id);
        };

        panel.Header = new Border
        {
            Height = 18, Margin = new Thickness(0, 0, 0, 2), Background = Brushes.Transparent,
            BorderBrush = (Brush)FindResource("BorderBrush"), BorderThickness = new Thickness(0, 0, 0, 1),
            Child = dock, ContextMenu = menu, AllowDrop = true, Focusable = false
        };
        AutomationProperties.SetAutomationId(panel.Header, $"layout.header.{view.Id}.{panel.Id}");
        AutomationProperties.SetName(panel.Header, panel.Title);
        panel.Header.DragOver += (_, e) =>
        {
            e.Effects = ParsePanelDrag(e.Data, view) is null ? DragDropEffects.None : DragDropEffects.Move;
            e.Handled = true;
        };
        panel.Header.Drop += (_, e) =>
        {
            if (ParsePanelDrag(e.Data, view) is not { } draggedId || draggedId == panel.Id) return;
            var layout = _panelLayouts.Get(view.Id, view.DefaultOrder);
            var target = layout.Order.ToList().IndexOf(panel.Id);
            CommitPanelLayout(view, layout.MoveTo(draggedId, target));
            e.Handled = true;
        };
    }

    private static string? ParsePanelDrag(IDataObject data, PanelViewSpec view)
    {
        if (!data.GetDataPresent(PanelDragFormat) || data.GetData(PanelDragFormat) is not string text) return null;
        var parts = text.Split('|');
        return parts.Length == 2 && parts[0] == view.Id && view.Panels.Any(p => p.Id == parts[1]) ? parts[1] : null;
    }

    private Button SmallPanelButton(string glyph, string name, string automationId, Action action)
    {
        var button = new Button
        {
            Content = glyph, Style = (Style)FindResource("SubtleButton"),
            Padding = new Thickness(5, 0, 5, 0), MinHeight = 0, MinWidth = 0, FontSize = 8, Height = 16,
            ToolTip = name
        };
        AutomationProperties.SetAutomationId(button, automationId);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => action();
        return button;
    }

    private void MovePanel(PanelViewSpec view, PanelSpec panel, int delta)
    {
        var layout = _panelLayouts.Get(view.Id, view.DefaultOrder);
        CommitPanelLayout(view, delta < 0 ? layout.MoveUp(panel.Id) : layout.MoveDown(panel.Id));
    }

    private void ResetPanelLayout(PanelViewSpec view)
    {
        _panelLayouts.Reset(view.Id);
        ApplyPanelLayout(view, applySizes: true, forceDefaultSizes: true);
        // The density strip height and panel layout share app-settings.json: write both atomically once.
        if (view.Id == "trace")
            AppSettingsStore.SaveTraceOverviewAndPanelLayouts(_traceOverviewPreferredHeight, _panelLayouts);
        else
            AppSettingsStore.SavePanelLayouts(_panelLayouts);
        _viewModel.StatusText = "Layout reset to defaults.";
    }

    private void CommitPanelLayout(PanelViewSpec view, PanelLayout layout)
    {
        _panelLayouts.Set(view.Id, layout);
        AppSettingsStore.SavePanelLayouts(_panelLayouts);
        ApplyPanelLayout(view, applySizes: false, forceDefaultSizes: false);
    }

    private static double HeaderAllowance(PanelSpec panel) => panel.Wrapper is null ? 0 : PanelHeaderAllowance;

    private bool IsTraceOverviewCompact =>
        TraceRootGrid is not null && TraceRootGrid.ActualHeight > 0 && TraceRootGrid.ActualHeight < 640;

    private void OnPanelSplitterDragCompleted(PanelViewSpec view, PanelSpec panel)
    {
        if (panel.ResizeRow is null || panel.ResizeRow.ActualHeight <= 0) return;
        var contentHeight = Math.Max(0, panel.ResizeRow.ActualHeight - HeaderAllowance(panel));
        var layout = _panelLayouts.Get(view.Id, view.DefaultOrder).WithSize(panel.Id, contentHeight);
        _panelLayouts.Set(view.Id, layout);
        if (view.Id == "trace" && panel.Id == "overview")
        {
            if (!IsTraceOverviewCompact)
                _traceOverviewPreferredHeight = contentHeight;
            AppSettingsStore.SaveTraceOverviewAndPanelLayouts(_traceOverviewPreferredHeight, _panelLayouts);
        }
        else
        {
            AppSettingsStore.SavePanelLayouts(_panelLayouts);
        }
    }

    /// <summary>Rebuilds the view's row list in the saved order. The same RowDefinition and element instances are
    /// reused (only their position changes), so no panel content is recreated, scrolled or deselected.</summary>
    private void ApplyPanelLayout(PanelViewSpec view, bool applySizes, bool forceDefaultSizes)
    {
        var layout = _panelLayouts.Get(view.Id, view.DefaultOrder);
        var ordered = layout.Order.Select(id => view.Panels.First(p => p.Id == id)).ToList();
        var grid = view.Grid;
        var rows = new List<RowDefinition>();

        for (var i = 0; i < ordered.Count; i++)
        {
            var panel = ordered[i];
            panel.HeaderRow.Height = GridLength.Auto;
            var wrapped = panel.Wrapper is not null;
            // The splitter sits on a boundary of its panel, preferring the side that faces a filling panel.
            var below = i < ordered.Count - 1 ? ordered[i + 1] : null;
            var above = i > 0 ? ordered[i - 1] : null;
            var splitterBelow = panel.Splitter is not null && below is not null && (below.IsFill || above is null || !above.IsFill);
            var splitterAbove = panel.Splitter is not null && !splitterBelow && above is not null;
            if (splitterAbove) rows.Add(panel.SplitterRow!);
            if (!wrapped) rows.Add(panel.HeaderRow);
            if (wrapped) rows.Add(panel.Rows[0]); else rows.AddRange(panel.Rows);
            if (splitterBelow) rows.Add(panel.SplitterRow!);
            if (panel.Splitter is null || panel.SplitterRow is null) continue;
            var visible = splitterBelow || splitterAbove;
            panel.Splitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            panel.SplitterRow.Height = new GridLength(visible ? 6 : 0);
            if (!visible) rows.Add(panel.SplitterRow);
        }

        grid.RowDefinitions.Clear();
        foreach (var row in rows) grid.RowDefinitions.Add(row);

        // Every element is re-positioned from the final row list, so all indexes are exact.
        foreach (var panel in ordered)
        {
            var firstRowIndex = rows.IndexOf(panel.Rows[0]);
            if (panel.Wrapper is not null)
                Grid.SetRow(panel.Wrapper, firstRowIndex);
            else
            {
                Grid.SetRow(panel.Header, rows.IndexOf(panel.HeaderRow));
                for (var e = 0; e < panel.Elements.Length; e++)
                    Grid.SetRow(panel.Elements[e], firstRowIndex + panel.ElementOffsets[e]);
            }
            if (panel.Splitter is not null && panel.SplitterRow is not null)
                Grid.SetRow(panel.Splitter, rows.IndexOf(panel.SplitterRow));
        }

        var compactTrace = view.Id == "trace" && IsTraceOverviewCompact;
        foreach (var panel in ordered)
        {
            if (panel.ResizeRow is null) continue;
            var allowance = HeaderAllowance(panel);
            if (forceDefaultSizes && panel.DefaultSize > 0)
            {
                panel.ResizeRow.Height = new GridLength(panel.DefaultSize + allowance);
                if (view.Id == "trace") _traceOverviewPreferredHeight = panel.DefaultSize;
            }
            else if (applySizes && layout.Sizes.TryGetValue(panel.Id, out var contentSize))
            {
                var targetRowHeight = Math.Clamp(contentSize + allowance, panel.ResizeRow.MinHeight, panel.ResizeRow.MaxHeight);
                panel.ResizeRow.Height = new GridLength(targetRowHeight);
                if (view.Id == "trace" && !compactTrace)
                    _traceOverviewPreferredHeight = Math.Max(0, targetRowHeight - allowance);
            }
        }

        // Header state: Move up/down availability, and the Reset button lives in the first always-visible header.
        foreach (var panel in ordered)
        {
            panel.UpButton.IsEnabled = layout.CanMoveUp(panel.Id);
            panel.DownButton.IsEnabled = layout.CanMoveDown(panel.Id);
        }

        if (view.ResetButton is { } reset)
        {
            (reset.Parent as Panel)?.Children.Remove(reset);
            var host = ordered.First(p => !p.CanHide);
            host.HeaderButtons.Children.Insert(0, reset);
        }
    }
}
