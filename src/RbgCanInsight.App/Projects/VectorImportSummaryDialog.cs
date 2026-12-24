using RbgCanInsight.App.Localization;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.App.Common;

namespace RbgCanInsight.App.Projects;

public enum VectorImportDialogAction
{
    Close,
    LoadIntoWorkspace,
    SavePortableProject,
    SaveSharedVisualization
}

/// <summary>
/// Non-destructive preview dialog showing Imported, Partial, Unsupported, and Missing items
/// from a Vector configuration import, with status filtering, search, selective inclusion, and
/// optional read-only COM metadata refresh.
/// </summary>
public static class VectorImportSummaryDialog
{
    private sealed class SelectableImportRow : INotifyPropertyChanged
    {
        private bool _included;
        public SelectableImportRow(VectorImportItem item)
        {
            Item = item;
            CanSelect = item.Status is VectorImportItemStatus.Imported or VectorImportItemStatus.Partial
                && !string.IsNullOrWhiteSpace(item.SourcePath);
            _included = CanSelect;
        }

        public VectorImportItem Item { get; }
        public bool CanSelect { get; }
        public bool Included
        {
            get => _included;
            set
            {
                if (!CanSelect || _included == value) return;
                _included = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Included)));
            }
        }
        public VectorImportItemStatus Status => Item.Status;
        public string Category => Item.Category;
        public string Name => Item.Name;
        public string Detail => Item.Detail;
        public string? SourcePath => Item.SourcePath;

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public static (VectorImportDialogAction Action, VectorConfigurationImportReport Report, IReadOnlySet<string> SelectedSourcePaths) Show(
        Window owner,
        VectorConfigurationImportReport initialReport,
        string? extraNote = null,
        Func<Task<(VectorConfigurationImportReport Report, string Note)>>? onReadCom = null)
    {
        var report = initialReport;
        var action = VectorImportDialogAction.Close;
        var window = new Window
        {
            Title = UiText.Message($"Vector Configuration Import — {report.ConfigurationName}"),
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 960,
            Height = 610,
            MinWidth = 700,
            MinHeight = 440,
            ShowInTaskbar = false
        };
        window.SetResourceReference(Window.BackgroundProperty, "BackgroundBrush");
        TitleBarTheme.Hook(window);
        AutomationProperties.SetAutomationId(window, "vectorImport.dialog");

        var panel = new DockPanel { Margin = new Thickness(14) };

        static string FormatSummary(VectorConfigurationImportReport r, string? note) =>
            $"Source: {System.IO.Path.GetFileName(r.SourcePath)}  ·  Method: {r.ImportMethod}\n" +
            $"Imported: {r.ImportedCount}   ·   Partial (folder): {r.PartialCount}   ·   " +
            $"Unsupported: {r.UnsupportedCount}   ·   Missing: {r.MissingCount}" +
            (string.IsNullOrWhiteSpace(note) ? "" : $"\n{note}");

        var header = new TextBlock
        {
            Text = FormatSummary(report, extraNote),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        };
        AutomationProperties.SetAutomationId(header, "vectorImport.summary");
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);

        var filterBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 8)
        };
        filterBar.Children.Add(new TextBlock { Text = UiText.Message("Status:"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        var statusFilter = new ComboBox
        {
            Width = 140,
            Margin = new Thickness(0, 0, 12, 0),
            ItemsSource = new[] { "All", "Imported", "Partial", "Unsupported", "Missing" },
            SelectedIndex = 0
        };
        AutomationProperties.SetAutomationId(statusFilter, "vectorImport.statusFilter");
        filterBar.Children.Add(statusFilter);
        filterBar.Children.Add(new TextBlock { Text = UiText.Message("Search:"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        var searchBox = new TextBox { Width = 260 };
        AutomationProperties.SetAutomationId(searchBox, "vectorImport.search");
        filterBar.Children.Add(searchBox);
        DockPanel.SetDock(filterBar, Dock.Top);
        panel.Children.Add(filterBar);

        var rows = report.Items.Select(i => new SelectableImportRow(i)).ToList();
        var view = CollectionViewSource.GetDefaultView(rows);

        void ApplyFilter()
        {
            var selectedStatus = statusFilter.SelectedItem as string ?? "All";
            var query = searchBox.Text?.Trim() ?? string.Empty;
            view.Filter = obj =>
            {
                if (obj is not SelectableImportRow r) return false;
                if (selectedStatus != "All" && !string.Equals(r.Status.ToString(), selectedStatus, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (query.Length > 0 &&
                    !r.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !r.Category.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !r.Detail.Contains(query, StringComparison.OrdinalIgnoreCase))
                    return false;
                return true;
            };
            view.Refresh();
        }
        statusFilter.SelectionChanged += (_, _) => ApplyFilter();
        searchBox.TextChanged += (_, _) => ApplyFilter();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };

        Button MakeButton(string text, string id, VectorImportDialogAction targetAction, bool isDefault = false, bool isCancel = false)
        {
            var btn = new Button
            {
                Content = text,
                MinWidth = 100,
                Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(12, 5, 12, 5),
                IsDefault = isDefault,
                IsCancel = isCancel
            };
            AutomationProperties.SetAutomationId(btn, id);
            btn.Click += (_, _) => { action = targetAction; window.Close(); };
            return btn;
        }

        static bool CanLoad(VectorConfigurationImportReport r) =>
            r.ResolvedDbcSources.Count > 0 || r.ResolvedTracePaths.Count > 0 || r.ResolvedCatalogPaths.Count > 0;

        var hasLoadable = CanLoad(report);
        var loadBtn = MakeButton("Load into workspace", "vectorImport.loadWorkspace", VectorImportDialogAction.LoadIntoWorkspace, isDefault: hasLoadable);
        loadBtn.IsEnabled = hasLoadable;
        var saveBtn = MakeButton("Save project (.rbgproj)…", "vectorImport.saveProject", VectorImportDialogAction.SavePortableProject);
        saveBtn.IsEnabled = hasLoadable;
        var vizBtn = MakeButton("Save visualization (.rbgconfig)…", "vectorImport.saveVisualization", VectorImportDialogAction.SaveSharedVisualization);
        vizBtn.IsEnabled = report.Panels.Count > 0;
        var closeBtn = MakeButton("Close", "vectorImport.close", VectorImportDialogAction.Close, isCancel: true);

        var grid = new DataGrid
        {
            ItemsSource = view,
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            IsReadOnly = false,
            SelectionMode = DataGridSelectionMode.Single,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal
        };
        AutomationProperties.SetAutomationId(grid, "vectorImport.grid");

        var checkFactory = new FrameworkElementFactory(typeof(CheckBox));
        checkFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        checkFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        checkFactory.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
            new Binding(nameof(SelectableImportRow.Included)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        checkFactory.SetBinding(UIElement.IsEnabledProperty, new Binding(nameof(SelectableImportRow.CanSelect)));
        grid.Columns.Add(new DataGridTemplateColumn { Header = UiText.Message("Use"), CellTemplate = new DataTemplate { VisualTree = checkFactory }, Width = 46 });
        grid.Columns.Add(new DataGridTextColumn { Header = UiText.Message("Status"), Binding = new Binding(nameof(SelectableImportRow.Status)), IsReadOnly = true, Width = 96 });
        grid.Columns.Add(new DataGridTextColumn { Header = UiText.Message("Category"), Binding = new Binding(nameof(SelectableImportRow.Category)), IsReadOnly = true, Width = 155 });
        grid.Columns.Add(new DataGridTextColumn { Header = UiText.Message("Item"), Binding = new Binding(nameof(SelectableImportRow.Name)), IsReadOnly = true, Width = 200 });
        grid.Columns.Add(new DataGridTextColumn { Header = UiText.Message("Detail"), Binding = new Binding(nameof(SelectableImportRow.Detail)), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });

        if (onReadCom is not null)
        {
            var comBtn = new Button
            {
                Content = UiText.Message("Read Vector COM (read-only)"),
                MinWidth = 170,
                Margin = new Thickness(0, 0, 8, 0),
                Padding = new Thickness(12, 5, 12, 5)
            };
            AutomationProperties.SetAutomationId(comBtn, "vectorImport.readCom");
            comBtn.Click += async (_, _) =>
            {
                comBtn.IsEnabled = false;
                try
                {
                    var (updated, note) = await onReadCom();
                    report = updated;
                    header.Text = FormatSummary(report, note);
                    rows.Clear();
                    rows.AddRange(report.Items.Select(i => new SelectableImportRow(i)));
                    ApplyFilter();
                    var can = CanLoad(report);
                    loadBtn.IsEnabled = can;
                    saveBtn.IsEnabled = can;
                    vizBtn.IsEnabled = report.Panels.Count > 0;
                }
                finally
                {
                    comBtn.IsEnabled = true;
                }
            };
            buttons.Children.Add(comBtn);
        }

        buttons.Children.Add(loadBtn);
        buttons.Children.Add(saveBtn);
        buttons.Children.Add(vizBtn);
        buttons.Children.Add(closeBtn);
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);

        panel.Children.Add(grid);
        window.Content = panel;
        window.ShowDialog();

        var selectedPaths = rows
            .Where(r => r.Included && !string.IsNullOrWhiteSpace(r.SourcePath))
            .Select(r => System.IO.Path.GetFullPath(r.SourcePath!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (action, report, selectedPaths);
    }
}
