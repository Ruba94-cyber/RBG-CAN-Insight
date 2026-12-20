using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RbgCanInsight.Correlation;

namespace RbgCanInsight.App.Controls;

/// <summary>One-row strip above the signal plot marking diagnostic, error, gap and bookmark events.
/// Events are grouped into pixel clusters (see <see cref="PlotEventGrouper"/>) so tens of thousands of events stay
/// responsive. It shares the plot's horizontal geometry, follows the plot's visible window (fit mode and restricted
/// windows included) and has a fixed height, so showing or hiding it never moves the plot while the user works.
/// Click moves the plot cursor (single event) or zooms to the group (several); Ctrl+click or double-click opens the
/// frame in the Trace.</summary>
public sealed class PlotEventStripControl : FrameworkElement
{
    public const double StripHeight = 22;
    private const double HitTolerance = 8;
    private static readonly int AllKinds = (1 << Enum.GetValues<PlotEventKind>().Length) - 1;

    private IReadOnlyList<PlotEvent> _events = [];
    private int _enabledMask = AllKinds;
    private long _windowStart = -1;
    private long _windowEnd = -1;
    private IReadOnlyList<PlotEventGroup> _groups = [];
    private double _groupedWidth = -1;
    private int _focusedGroup = -1;
    private PlotEventGroup? _hover;
    private readonly ToolTip _tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Relative };

    public PlotEventStripControl()
    {
        Height = StripHeight;
        Focusable = true;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        Unloaded += (_, _) => _tip.IsOpen = false;
    }

    /// <summary>Raised on a single-event click. The flag asks to open the event's frame in the Trace.</summary>
    public event EventHandler<PlotEventActivatedEventArgs>? EventActivated;

    /// <summary>Raised on a click on a multi-event group: the host zooms the plot to this range.</summary>
    public event EventHandler<(long Start, long End)>? GroupZoomRequested;

    public IReadOnlyList<PlotEvent> Events
    {
        get => _events;
        set
        {
            _events = value ?? [];
            _focusedGroup = -1;
            Regroup();
        }
    }

    /// <summary>Number of events across the whole trace, before any filter or window.</summary>
    public int TotalEvents => _events.Count;

    /// <summary>Groups currently drawn.</summary>
    public IReadOnlyList<PlotEventGroup> Groups => _groups;

    public bool IsKindEnabled(PlotEventKind kind) => (_enabledMask & (1 << (int)kind)) != 0;

    public void SetKindEnabled(PlotEventKind kind, bool enabled)
    {
        var bit = 1 << (int)kind;
        var next = enabled ? _enabledMask | bit : _enabledMask & ~bit;
        if (next == _enabledMask) return;
        _enabledMask = next;
        Regroup();
    }

    /// <summary>Follows the plot window; (-1, -1) falls back to the span of the events themselves.</summary>
    public void SetWindow(long start, long end)
    {
        if (_windowStart == start && _windowEnd == end) return;
        _windowStart = start;
        _windowEnd = end;
        Regroup();
    }

    private (long Start, long End) EffectiveWindow()
    {
        if (_windowStart >= 0 && _windowEnd > _windowStart) return (_windowStart, _windowEnd);
        if (_events.Count == 0) return (0, 0);
        var first = _events[0].TimestampNanoseconds;
        var last = _events[^1].TimestampNanoseconds;
        return (first, last > first ? last : first + 1);
    }

    private double UsableWidth => Math.Max(1, ActualWidth - SignalPlotControl.PlotEdgeInset * 2);

    private void Regroup()
    {
        var (start, end) = EffectiveWindow();
        _groups = PlotEventGrouper.Group(_events, start, end, UsableWidth, isVisible: IsKindEnabled);
        _groupedWidth = UsableWidth;
        _hover = null;
        _tip.IsOpen = false;
        if (_focusedGroup >= _groups.Count) _focusedGroup = -1;
        InvalidateVisual();
        UIElementAutomationPeer.FromElement(this)?.RaisePropertyChangedEvent(
            System.Windows.Automation.AutomationElementIdentifiers.ItemStatusProperty, "", StatusText);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (Math.Abs(UsableWidth - _groupedWidth) > 0.5) Regroup();
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, StripHeight);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var palette = Brush("SurfaceBrush", Colors.Transparent);
        dc.DrawRectangle(palette, null, new Rect(0, 0, ActualWidth, ActualHeight));
        var line = new Pen(Brush("BorderBrush", Colors.Gray), 1);
        dc.DrawLine(line, new Point(0, ActualHeight - 0.5), new Point(ActualWidth, ActualHeight - 0.5));

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = new Typeface("Segoe UI Symbol");
        for (var i = 0; i < _groups.Count; i++)
        {
            var group = _groups[i];
            var x = SignalPlotControl.PlotEdgeInset + group.X;
            var color = (Color)ColorConverter.ConvertFromString("#" + PlotEventStyle.ColorHex(group.DominantKind));
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            var glyph = new FormattedText(PlotEventStyle.Glyph(group.DominantKind), CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, typeface, 13, brush, dpi);
            dc.DrawText(glyph, new Point(x - glyph.Width / 2, (ActualHeight - glyph.Height) / 2));
            if (group.Count > 1)
            {
                var badge = new FormattedText(group.Count > 999 ? "999+" : group.Count.ToString(CultureInfo.InvariantCulture),
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 9, brush, dpi);
                dc.DrawText(badge, new Point(x + glyph.Width / 2, 1));
            }
            if (i == _focusedGroup)
                dc.DrawRectangle(null, new Pen(brush, 1),
                    new Rect(x - glyph.Width / 2 - 2, 2, glyph.Width + 4, ActualHeight - 4));
        }
    }

    private Brush Brush(string key, Color fallback) =>
        TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);

    // ------------------------------------------------------------------ input

    private PlotEventGroup? GroupAt(Point p) =>
        PlotEventGrouper.HitTest(_groups, p.X - SignalPlotControl.PlotEdgeInset, HitTolerance);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = GroupAt(e.GetPosition(this));
        Cursor = hit is null ? Cursors.Arrow : Cursors.Hand;
        if (ReferenceEquals(hit, _hover)) return;
        _hover = hit;
        if (hit is null)
        {
            _tip.IsOpen = false;
            return;
        }
        _tip.Content = TipText(hit);
        _tip.PlacementTarget = this;
        _tip.HorizontalOffset = SignalPlotControl.PlotEdgeInset + hit.X + 8;
        _tip.VerticalOffset = ActualHeight + 2;
        _tip.IsOpen = true;
    }

    private static string TipText(PlotEventGroup group)
    {
        var action = group.Count > 1
            ? "Click: zoom to these events"
            : "Click: move cursor here · Ctrl+click: open frame in Trace";
        return PlotEventGrouper.TooltipText(group) + Environment.NewLine + action;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        _tip.IsOpen = false;
        Cursor = Cursors.Arrow;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (GroupAt(e.GetPosition(this)) is not { } group) return;
        Activate(group, openFrame: e.ClickCount == 2 || Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_groups.Count == 0) return;
        switch (e.Key)
        {
            case Key.Right:
                _focusedGroup = Math.Min(_groups.Count - 1, _focusedGroup + 1);
                break;
            case Key.Left:
                _focusedGroup = Math.Max(0, _focusedGroup < 0 ? 0 : _focusedGroup - 1);
                break;
            case Key.Enter when _focusedGroup >= 0:
                Activate(_groups[_focusedGroup], Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
                e.Handled = true;
                return;
            default:
                return;
        }
        InvalidateVisual();
        e.Handled = true;
    }

    private void Activate(PlotEventGroup group, bool openFrame)
    {
        if (group.Count > 1 && !openFrame)
            GroupZoomRequested?.Invoke(this, PlotEventGrouper.ZoomRangeFor(group));
        else
            EventActivated?.Invoke(this, new PlotEventActivatedEventArgs(group.First, openFrame));
    }

    // ------------------------------------------------------------------ automation

    /// <summary>Observable summary for UI automation: total events, drawn groups and their pixel offsets from the
    /// strip's left edge (first 12), e.g. "events:4;groups:2;w:900.0;x:150.0,310.5" (w is the strip width in device-independent pixels).</summary>
    internal string StatusText =>
        string.Create(CultureInfo.InvariantCulture,
            $"events:{_events.Count};groups:{_groups.Count};w:{ActualWidth:F1};x:{string.Join(",", _groups.Take(12).Select(g => (SignalPlotControl.PlotEdgeInset + g.X).ToString("F1", CultureInfo.InvariantCulture)))}");

    protected override AutomationPeer OnCreateAutomationPeer() => new StripPeer(this);

    private sealed class StripPeer(PlotEventStripControl owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Custom;
        protected override string GetClassNameCore() => nameof(PlotEventStripControl);
        protected override string GetLocalizedControlTypeCore() => "plot event strip";
        protected override string GetItemStatusCore() => owner.StatusText;
    }
}

public sealed class PlotEventActivatedEventArgs(PlotEvent plotEvent, bool openFrame) : EventArgs
{
    public PlotEvent Event { get; } = plotEvent;
    public bool OpenFrame { get; } = openFrame;
}
