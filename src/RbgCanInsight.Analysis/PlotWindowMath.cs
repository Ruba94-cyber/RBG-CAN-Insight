namespace RbgCanInsight.Analysis;

/// <summary>Plot time-window rules. A window of 0 seconds means "fit the whole trace";
/// any other value is a finite window in [<see cref="MinimumSeconds"/>, <see cref="MaximumSeconds"/>].</summary>
public static class PlotWindowMath
{
    public const double MinimumSeconds = 0.05;
    public const double MaximumSeconds = 86_400;

    /// <summary>True when the value means "fit the whole trace" (zero, negative or non-finite).</summary>
    public static bool IsFit(double seconds) => !double.IsFinite(seconds) || seconds <= 0;

    /// <summary>Maps any input to 0 (fit) or a finite window inside the supported range.</summary>
    public static double Normalize(double seconds) =>
        IsFit(seconds) ? 0d : Math.Clamp(seconds, MinimumSeconds, MaximumSeconds);

    /// <summary>True for a window a saved configuration may carry: fit (0) or a finite in-range value.</summary>
    public static bool IsValidStored(double seconds) =>
        double.IsFinite(seconds) && (seconds == 0 || seconds is >= MinimumSeconds and <= MaximumSeconds);

    /// <summary>Window length in nanoseconds; a fit window covers the whole trace span.</summary>
    public static long EffectiveWindowNanoseconds(double seconds, long traceSpanNanoseconds) =>
        IsFit(seconds) ? Math.Max(0, traceSpanNanoseconds) : (long)(Normalize(seconds) * 1_000_000_000d);

    /// <summary>Zoom in: halves the window; from fit it halves the whole trace span and, for a
    /// zero-span trace, stays fit (no division by zero).</summary>
    public static double ZoomIn(double seconds, long traceSpanNanoseconds)
    {
        if (!IsFit(seconds)) return Normalize(seconds / 2);
        return traceSpanNanoseconds <= 0 ? 0d : Normalize(traceSpanNanoseconds / 2_000_000_000d);
    }

    /// <summary>Zoom out: doubles the window; fit already shows everything and stays fit.</summary>
    public static double ZoomOut(double seconds) => IsFit(seconds) ? 0d : Normalize(seconds * 2);

    /// <summary>Step of the offline replay buttons: 80 % of the effective window, at least 1 ms.</summary>
    public static long StepNanoseconds(double seconds, long traceSpanNanoseconds) =>
        Math.Max(1_000_000L, (long)(EffectiveWindowNanoseconds(seconds, traceSpanNanoseconds) * 0.8));
}
