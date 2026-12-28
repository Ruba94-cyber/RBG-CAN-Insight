using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using RbgCanInsight.Domain;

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
            // In screen pixels, on the monitor of the caller: monitors may lie beside, above or below each other
            // and use different scaling.
            var handle = new WindowInteropHelper(window).Handle;
            var caller = window.Owner is { } owner ? new WindowInteropHelper(owner).Handle : handle;
            var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (handle == 0 || !GetMonitorInfo(MonitorFromWindow(caller, NearestMonitor), ref monitor) ||
                !GetWindowRect(handle, out var bounds)) return;
            var current = bounds.ToScreenRect();
            var fitted = WindowFit.Fit(current, monitor.Work.ToScreenRect());
            var scale = VisualTreeHelper.GetDpi(window);
            window.MinWidth = Math.Min(window.MinWidth, fitted.Width / scale.DpiScaleX);
            window.MinHeight = Math.Min(window.MinHeight, fitted.Height / scale.DpiScaleY);
            if (fitted != current)
                SetWindowPos(handle, 0, (int)fitted.Left, (int)fitted.Top, (int)fitted.Width, (int)fitted.Height, NoZOrderNoActivate);
            window.Closed += (_, _) => window.Owner?.Activate();
        }));

    private const uint NearestMonitor = 2, NoZOrderNoActivate = 0x0004 | 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelRect
    {
        public int Left, Top, Right, Bottom;
        public readonly ScreenRect ToScreenRect() => new(Left, Top, Right - Left, Bottom - Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public PixelRect Monitor, Work;
        public uint Flags;
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out PixelRect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
