using System.Globalization;

namespace RbgCanInsight.TraceIO;

/// <summary>The two choices an ASC header line makes for the rest of the file ("base hex|dec",
/// "timestamps absolute|relative"). A file without the line is read as hexadecimal with absolute times.
/// Relative times count from the previous event of any kind, so every timed line moves the clock,
/// including the ones that are not CAN frames.</summary>
internal sealed class AscDialect
{
    private bool _relative;
    private decimal _clock;

    /// <summary>Number base of identifiers and data bytes.</summary>
    public NumberStyles Numbers { get; private set; } = NumberStyles.HexNumber;

    /// <summary>Applies a header line, and returns a timed line with its time counted from the start.</summary>
    public string Normalize(string line)
    {
        var text = line.AsSpan().TrimStart();
        if (text.StartsWith("base ", StringComparison.OrdinalIgnoreCase))
        {
            Numbers = text[5..].TrimStart().StartsWith("dec", StringComparison.OrdinalIgnoreCase)
                ? NumberStyles.None : NumberStyles.HexNumber;
            _relative = text.Contains("timestamps relative", StringComparison.OrdinalIgnoreCase);
            return line;
        }
        if (!_relative || text.IsEmpty || !char.IsAsciiDigit(text[0])) return line;
        var end = text.IndexOfAny(' ', '\t');
        if (end < 0 || !decimal.TryParse(text[..end], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
                out var delta) || delta > 9_000_000_000m) return line;
        _clock += delta;
        return string.Concat(_clock.ToString(CultureInfo.InvariantCulture), text[end..]);
    }
}
