namespace RbgCanInsight.Diagnostics;

/// <summary>Overflow-safe differences for ordered signed nanosecond timestamps.</summary>
internal static class DiagnosticTimestampMath
{
    public static bool TryElapsed(long later, long earlier, out ulong nanoseconds)
    {
        if (later < earlier)
        {
            nanoseconds = 0;
            return false;
        }

        // Unsigned subtraction preserves the full [long.MinValue, long.MaxValue] span.
        nanoseconds = unchecked((ulong)later - (ulong)earlier);
        return true;
    }

    public static double ElapsedMilliseconds(long later, long earlier) =>
        TryElapsed(later, earlier, out var elapsed) ? elapsed / 1_000_000d : 0d;
}
