using System.Globalization;

namespace RbgCanInsight.Diagnostics.Obd;

/// <summary>One-line, user-facing text of an OBD value: numeric value with unit, readiness-monitor summary
/// (mode 01 PID 01 / 41) and mode 05 / 06 / WWH test result with its computed verdict. Nothing is invented:
/// unknown values keep their raw bytes.</summary>
public static class ObdValueText
{
    public static string Describe(ObdValue v)
    {
        ArgumentNullException.ThrowIfNull(v);
        if (v.Test is { } t)
            return $"{v.Name}: {ObdMode06Decoder.Describe(t)}";
        if (v.Readiness is { } r)
            return $"{v.Name}: {ReadinessSummary(r)}" + (v.Monitor is { MilOn: true } ? " · MIL on" : string.Empty);
        if (!v.IsKnown)
            return $"{v.Name} (raw {Convert.ToHexString(v.Raw)})".Trim();
        if (v.NumericValue is { } n)
            return $"{v.Name} = {n.ToString("0.##", CultureInfo.InvariantCulture)} {v.Unit}".TrimEnd();
        return $"{v.Name} {v.Text}".Trim();
    }

    public static string ReadinessSummary(ObdReadiness r)
    {
        var supported = r.Supported.Count();
        var incomplete = r.Incomplete.Select(m => m.Name).ToArray();
        var kind = r.CompressionIgnition ? "compression" : "spark";
        return incomplete.Length == 0
            ? $"{supported} monitor(s) supported, all complete ({kind} ignition)"
            : $"{supported} monitor(s) supported, not complete: {string.Join(", ", incomplete)} ({kind} ignition)";
    }

    public static string ModeLabel(byte mode) =>
        string.Create(CultureInfo.InvariantCulture, $"{mode:X2} {ObdPidCatalog.ModeName(mode)}");
}
