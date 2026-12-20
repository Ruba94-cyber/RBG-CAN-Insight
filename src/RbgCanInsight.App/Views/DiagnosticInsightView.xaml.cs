using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RbgCanInsight.App.ViewModels;

namespace RbgCanInsight.App.Views;

/// <summary>View-only glue of the Events &amp; Diagnostics workspace: double-click opens the evidence frame and a selection made
/// elsewhere (for example a click on the plot strip) is scrolled into view. All state lives in
/// <see cref="DiagnosticInsightViewModel"/>.</summary>
public partial class DiagnosticInsightView : UserControl
{
    public DiagnosticInsightView() => InitializeComponent();

    private DiagnosticInsightViewModel? Insight => (DataContext as MainViewModel)?.Insight;

    private static bool IsOnRow(DataGrid grid, object originalSource) =>
        originalSource is DependencyObject source && ItemsControl.ContainerFromElement(grid, source) is DataGridRow;

    private void OnEventsGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid grid || !IsOnRow(grid, e.OriginalSource)) return;
        Insight?.OpenEvent(Insight.SelectedEvent);
        e.Handled = true;
    }

    private void OnDtcGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid grid || !IsOnRow(grid, e.OriginalSource)) return;
        if (Insight?.OpenDtcFrameCommand is { } command && command.CanExecute(null)) command.Execute(null);
        e.Handled = true;
    }

    private void OnConformanceGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid grid || !IsOnRow(grid, e.OriginalSource)) return;
        if (Insight?.OpenConformanceFrameCommand is { } command && command.CanExecute(null)) command.Execute(null);
        e.Handled = true;
    }

    private void OnEventsGridSelectionChanged(object sender, SelectionChangedEventArgs e) => ScrollSelectionIntoView(sender);

    private void OnConformanceGridSelectionChanged(object sender, SelectionChangedEventArgs e) => ScrollSelectionIntoView(sender);

    private static void ScrollSelectionIntoView(object sender)
    {
        if (sender is DataGrid { SelectedItem: { } item } grid && grid.IsVisible)
            grid.ScrollIntoView(item);
    }
}
