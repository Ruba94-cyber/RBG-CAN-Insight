using System.Windows;

namespace RbgCanInsight.App.Common;

/// <summary>Secondary windows never open larger than the screen or partly outside it, and closing one brings its
/// caller back to the front.</summary>
public static class FitWindowsToScreen
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, object?> Fitted = [];

    public static void Register() => EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.SizeChangedEvent,
        // Not Loaded: WPF does not raise it for a class handler alone.
        new SizeChangedEventHandler((sender, _) =>
        {
            if (sender is MainWindow || sender is not Window { WindowState: WindowState.Normal } window ||
                !Fitted.TryAdd(window, null)) return;
            var fitted = Fit(new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight), SystemParameters.WorkArea);
            window.MinWidth = Math.Min(window.MinWidth, fitted.Width);
            window.MinHeight = Math.Min(window.MinHeight, fitted.Height);
            if (fitted.Width < window.ActualWidth) window.Width = fitted.Width;
            if (fitted.Height < window.ActualHeight) window.Height = fitted.Height;
            // A window on another monitor is left where it is.
            if (window.Owner is null || window.Owner.Left < SystemParameters.PrimaryScreenWidth - 40 && window.Owner.Left > -40)
                (window.Left, window.Top) = (fitted.Left, fitted.Top);
            window.Closed += (_, _) => window.Owner?.Activate();
        }));

    public static Rect Fit(Rect window, Rect area)
    {
        var width = Math.Min(window.Width, area.Width);
        var height = Math.Min(window.Height, area.Height);
        return new Rect(Math.Clamp(window.Left, area.Left, area.Right - width),
            Math.Clamp(window.Top, area.Top, area.Bottom - height), width, height);
    }
}
