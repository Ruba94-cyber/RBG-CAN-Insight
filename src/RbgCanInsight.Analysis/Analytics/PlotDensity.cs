namespace RbgCanInsight.Analysis.Analytics;

/// <summary>
/// Decides, from how crowded a plot is, whether individual sample points are drawn.
/// Pure and deterministic: the rule is automatic and has no user toggle.
/// </summary>
public static class PlotDensity
{
    /// <summary>Smallest average horizontal distance (in device-independent pixels) between
    /// neighbouring visible samples at which separate dots still read as separate points.</summary>
    public const double MinPixelsBetweenPoints = 8;

    /// <summary>True when the visible samples are sparse enough to draw one dot each.
    /// False for an empty or unmeasurable plot (no width, no samples, NaN) and for crowded plots.</summary>
    public static bool ShouldDrawPoints(int visiblePointCount, double plotWidthPixels)
    {
        if (visiblePointCount <= 0 || !double.IsFinite(plotWidthPixels) || plotWidthPixels <= 0)
            return false;
        // A lone sample can never crowd anything, whatever the width.
        return visiblePointCount == 1 || plotWidthPixels / visiblePointCount >= MinPixelsBetweenPoints;
    }
}
