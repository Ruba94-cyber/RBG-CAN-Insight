using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using RbgCanInsight.Correlation;

namespace RbgCanInsight.App.Controls;

/// <summary>Popup listing every symbol the plot uses (see <see cref="PlotLegendEntries"/>). It floats
/// above the plot, so opening or closing it never changes the plot's size or scroll position, and
/// it closes on any outside click.</summary>
public sealed class PlotLegendPopup : Popup
{
    public PlotLegendPopup()
    {
        StaysOpen = false;
        AllowsTransparency = true;
        Placement = PlacementMode.Bottom;
        PopupAnimation = PopupAnimation.None;
        Child = BuildContent();
    }

    private static UIElement BuildContent()
    {
        var grid = new Grid { Margin = new Thickness(10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var row = 0;
        foreach (var entry in PlotLegendEntries.All)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var symbol = new TextBlock
            {
                Text = entry.Symbol,
                FontSize = 14,
                Width = 24,
                Margin = new Thickness(0, 2, 8, 2),
                VerticalAlignment = VerticalAlignment.Top,
                TextAlignment = TextAlignment.Center
            };
            symbol.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            Grid.SetRow(symbol, row);
            grid.Children.Add(symbol);

            var text = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
            var title = new TextBlock { Text = entry.Title, FontWeight = FontWeights.SemiBold };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            var description = new TextBlock
            {
                Text = entry.Description,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 420
            };
            description.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            text.Children.Add(title);
            text.Children.Add(description);
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            row++;
        }

        var border = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = grid
        };
        border.SetResourceReference(Border.BackgroundProperty, "SurfaceRaisedBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        System.Windows.Automation.AutomationProperties.SetAutomationId(border, "signals.legendPopup");
        return border;
    }
}
