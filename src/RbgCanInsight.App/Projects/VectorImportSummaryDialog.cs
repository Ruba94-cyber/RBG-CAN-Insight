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
    SavePortableProject
}

/// <summary>
/// Non-destructive preview dialog showing Imported, Partial, Unsupported, and Missing items
/// from a Vector configuration import before any workspace change or project save.
/// </summary>
public static class VectorImportSummaryDialog
{
    public static (VectorImportDialogAction Action, VectorConfigurationImportReport Report) Show(
        Window owner,
        VectorConfigurationImportReport initialReport,
        string? extraNote = null,
        Func<Task<(VectorConfigurationImportReport Report, string Note)>>? onReadCom = null)
    {
        var report = initialReport;
        var action = VectorImportDialogAction.Close;
        var window = new Window
        {
            Title = $"Vector Configuration Import — {report.ConfigurationName}",
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 920,
            Height = 580,
            MinWidth = 680,
            MinHeight = 420,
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
            Margin = new Thickness(0, 0, 0, 10)
        };
        AutomationProperties.SetAutomationId(header, "vectorImport.summary");
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);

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
                MinWidth = 110,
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
        var saveBtn = MakeButton("Save portable project (.rbgproj)…", "vectorImport.saveProject", VectorImportDialogAction.SavePortableProject);
        saveBtn.IsEnabled = hasLoadable;
        var closeBtn = MakeButton("Close", "vectorImport.close", VectorImportDialogAction.Close, isCancel: true);

        var grid = new DataGrid
        {
            ItemsSource = report.Items,
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            IsReadOnly = true,
            SelectionMode = DataGridSelectionMode.Single,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal
        };
        AutomationProperties.SetAutomationId(grid, "vectorImport.grid");
        grid.Columns.Add(new DataGridTextColumn { Header = "Status", Binding = new Binding(nameof(VectorImportItem.Status)), Width = 100 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Category", Binding = new Binding(nameof(VectorImportItem.Category)), Width = 165 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Item", Binding = new Binding(nameof(VectorImportItem.Name)), Width = 220 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Detail", Binding = new Binding(nameof(VectorImportItem.Detail)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });

        if (onReadCom is not null)
        {
            var comBtn = new Button
            {
                Content = "Read Vector COM metadata (read-only)",
                MinWidth = 180,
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
                    grid.ItemsSource = report.Items;
                    var can = CanLoad(report);
                    loadBtn.IsEnabled = can;
                    saveBtn.IsEnabled = can;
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
        buttons.Children.Add(closeBtn);
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);

        panel.Children.Add(grid);
        window.Content = panel;
        window.ShowDialog();
        return (action, report);
    }
}
