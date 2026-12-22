using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace RbgCanInsight.App.Common;

/// <summary>
/// Attached property that shows a muted, centred hint over a <see cref="DataGrid"/> while it has no rows
/// (instead of a blank grid). The hint is drawn by an adorner, so no layout change is needed around the grid.
/// Usage: <c>common:GridEmptyState.Text="No UDS conversations - load a trace with ISO-TP diagnostic traffic"</c>.
/// </summary>
public static class GridEmptyState
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.RegisterAttached("Text", typeof(string), typeof(GridEmptyState),
            new PropertyMetadata(null, OnTextChanged));

    public static string? GetText(DependencyObject d) => (string?)d.GetValue(TextProperty);
    public static void SetText(DependencyObject d, string? value) => d.SetValue(TextProperty, value);

    private static readonly DependencyProperty AdornerProperty =
        DependencyProperty.RegisterAttached("Adorner", typeof(EmptyAdorner), typeof(GridEmptyState));

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid) return;
        grid.Loaded -= OnGridLoaded;
        grid.Unloaded -= OnGridUnloaded;
        if (e.NewValue is string { Length: > 0 })
        {
            grid.Loaded += OnGridLoaded;
            grid.Unloaded += OnGridUnloaded;
            if (grid.IsLoaded) Attach(grid);
        }
        else Detach(grid);
    }

    private static void OnGridLoaded(object sender, RoutedEventArgs e) => Attach((DataGrid)sender);
    private static void OnGridUnloaded(object sender, RoutedEventArgs e) => Detach((DataGrid)sender);

    private static void Attach(DataGrid grid)
    {
        if (grid.GetValue(AdornerProperty) is not null) return;
        var layer = AdornerLayer.GetAdornerLayer(grid);
        if (layer is null) return;
        var adorner = new EmptyAdorner(grid, GetText(grid) ?? string.Empty, layer);
        layer.Add(adorner);
        grid.SetValue(AdornerProperty, adorner);
        ((INotifyCollectionChanged)grid.Items).CollectionChanged += adorner.OnItemsChanged;
        // A grid can be loaded while its panel is still collapsed, or be collapsed later.
        grid.IsVisibleChanged += adorner.OnVisibleChanged;
        adorner.Refresh();
    }

    private static void Detach(DataGrid grid)
    {
        if (grid.GetValue(AdornerProperty) is not EmptyAdorner adorner) return;
        ((INotifyCollectionChanged)grid.Items).CollectionChanged -= adorner.OnItemsChanged;
        grid.IsVisibleChanged -= adorner.OnVisibleChanged;
        // The layer the adorner was added to: it may no longer be found once the grid has left the tree.
        adorner.Layer.Remove(adorner);
        grid.ClearValue(AdornerProperty);
    }

    private sealed class EmptyAdorner : Adorner
    {
        private readonly DataGrid _grid;
        private readonly string _text;

        public AdornerLayer Layer { get; }

        public EmptyAdorner(DataGrid grid, string text, AdornerLayer layer) : base(grid)
        {
            Layer = layer;
            _grid = grid;
            _text = text;
            IsHitTestVisible = false;
        }

        public void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Refresh();

        public void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => Refresh();

        public void Refresh()
        {
            Visibility = _grid.Items.Count == 0 && _grid.IsVisible ? Visibility.Visible : Visibility.Collapsed;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            if (_grid.Items.Count != 0 || ActualWidth < 40) return;
            var brush = _grid.TryFindResource("TextSecondaryBrush") as Brush ?? Brushes.Gray;
            var typeface = new Typeface(_grid.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var text = new FormattedText(_text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface,
                _grid.FontSize, brush, VisualTreeHelper.GetDpi(_grid).PixelsPerDip)
            {
                MaxTextWidth = Math.Max(40, ActualWidth - 24),
                TextAlignment = TextAlignment.Center,
            };
            var top = Math.Max(_grid.ColumnHeaderHeight + 8, (ActualHeight - text.Height) / 2);
            drawingContext.DrawText(text, new Point(12, top));
        }
    }
}
