namespace RbgCanInsight.Domain;

/// <summary>A rectangle on the screen, in the screen's own units.</summary>
public readonly record struct ScreenRect(double Left, double Top, double Width, double Height);

public static class WindowFit
{
    /// <summary>The tallest a detail panel may be: what the page leaves after its other rows and a usable table,
    /// never less than the panel's own minimum.</summary>
    public static double DetailLimit(double page, double otherRows, double tableMinimum, double detailMinimum) =>
        Math.Max(detailMinimum, page - otherRows - tableMinimum);

    /// <summary>The window made no larger than the work area and moved wholly inside it.</summary>
    public static ScreenRect Fit(ScreenRect window, ScreenRect area)
    {
        var width = Math.Min(window.Width, area.Width);
        var height = Math.Min(window.Height, area.Height);
        return new ScreenRect(Math.Clamp(window.Left, area.Left, area.Left + area.Width - width),
            Math.Clamp(window.Top, area.Top, area.Top + area.Height - height), width, height);
    }
}
