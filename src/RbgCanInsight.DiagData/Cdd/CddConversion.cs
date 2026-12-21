using System.Globalization;
using System.Xml.Linq;

namespace RbgCanInsight.DiagData;

/// <summary>
/// Physical conversions of CANdela data types that the plain linear path cannot express: IEEE-754 floats,
/// packed BCD, piecewise-linear scale chains, interpolation tables and text tables with ranges. Each is
/// expressed as an <see cref="OdxFieldCoding"/> (the evaluator the ODX path already uses), so decoding,
/// out-of-range flagging and provenance behave identically for CDD and ODX. Anything that is not fully
/// understood yields <c>null</c> plus a reason: the field then stays raw-only (never guessed).
/// </summary>
/// <remarks>
/// The attribute names of real CANdela files cannot be verified offline, so the accepted dialects are an explicit,
/// closed list (<see cref="RangeDialects"/>, <see cref="PointDialects"/>) proven only by synthetic round trips.
/// Piecewise scale chains are read from COMP elements that carry a validity range in exactly one dialect (both bounds
/// inclusive); interpolation tables from COMP elements with one point dialect. A chain that mixes dialects, an element
/// whose dialects disagree, a chain without ranges, overlapping ranges or an unreadable coefficient is not converted:
/// the field stays raw and the issue names the attributes that were seen.
/// </remarks>
internal static class CddConversion
{
    private const int MaximumBcdBits = 64;
    private const int MaximumScales = 4096;

    /// <summary>Accepted (lower, upper) attribute pairs of a piecewise segment; the first is the original dialect.</summary>
    internal static readonly IReadOnlyList<(string Lo, string Hi)> RangeDialects =
        [("lo", "hi"), ("min", "max"), ("low", "high"), ("from", "to")];

    /// <summary>Accepted (x, y) attribute pairs of an interpolation point.</summary>
    internal static readonly IReadOnlyList<(string X, string Y)> PointDialects = [("x", "y"), ("in", "out")];

    private enum SpecKind { Identity, Linear, Scales, Table, Invalid }

    private sealed record Spec(SpecKind Kind, double Factor, double Offset, string Xml, string Issue);

    /// <summary>Coding for an IEEE-754 float field (32 or 64 bit), or null with the reason it stays raw.</summary>
    public static OdxFieldCoding? ForFloat(XElement type, string name, int bits, out string? issue)
    {
        issue = null;
        if (bits is not (32 or 64))
        {
            issue = $"Float field '{name}' is {bits} bit wide; only 32 and 64 bit IEEE-754 floats are converted, raw only.";
            return null;
        }
        var spec = ReadSpec(type);
        if (spec.Kind == SpecKind.Invalid)
        {
            issue = $"Conversion of '{name}': {spec.Issue}";
            return null;
        }
        return Build(name, bits == 32 ? "A_FLOAT32" : "A_FLOAT64", spec);
    }

    /// <summary>Coding for a piecewise / table / range-text integer type, or null when the type is not one of
    /// those (then the ordinary linear path applies). <paramref name="issue"/> is set when it stays raw.</summary>
    public static OdxFieldCoding? ForInteger(
        XElement type, string name, bool signed, IReadOnlyList<DiagnosticDeclaredValueMeaning> meanings, out string? issue)
    {
        issue = null;
        var dataType = signed ? "A_INT32" : "A_UINT32";
        if (type.Name.LocalName == "TEXTTBL")
        {
            if (!meanings.Any(m => m.Status == "Declared range")) return null;
            var scales = new List<string>();
            foreach (var m in meanings)
            {
                if (m.Status is not ("Exact code" or "Declared range") || string.IsNullOrWhiteSpace(m.Meaning)) continue;
                if (!TryNumber(m.LowerRaw, out var lo) || !TryNumber(m.UpperRaw, out var hi)) continue;
                scales.Add($"<COMPU-SCALE><LOWER-LIMIT>{Num(lo)}</LOWER-LIMIT><UPPER-LIMIT>{Num(hi)}</UPPER-LIMIT>" +
                           $"<COMPU-CONST><VT>{System.Security.SecurityElement.Escape(m.Meaning)}</VT></COMPU-CONST></COMPU-SCALE>");
            }
            if (scales.Count == 0 || scales.Count > MaximumScales) return null;
            return Wrap(name, dataType, "TEXTTABLE", string.Concat(scales));
        }

        var spec = ReadSpec(type);
        switch (spec.Kind)
        {
            case SpecKind.Invalid:
                issue = $"Conversion of '{name}': {spec.Issue}";
                return null;
            case SpecKind.Scales:
            case SpecKind.Table:
                return Build(name, dataType, spec);
            default:
                return null;
        }
    }

    /// <summary>Coding for a packed-BCD field (whole nibbles, up to 64 bit). Up to 8 bit it is a scale table; wider fields
    /// carry <see cref="OdxFieldCoding.BcdDigits"/> and the raw integer is turned into its decimal value first. An invalid
    /// nibble (A-F) is flagged instead of converted. A 64 bit BCD value above 2^53 stays raw (not exact in a double).</summary>
    public static OdxFieldCoding? ForBcd(XElement type, string name, int bits, out string? issue)
    {
        issue = null;
        if (bits <= 0 || bits % 4 != 0 || bits > MaximumBcdBits)
        {
            issue = $"BCD field '{name}' ({bits} bit) does not consist of whole nibbles up to {MaximumBcdBits} bit; raw only.";
            return null;
        }
        var spec = ReadSpec(type);
        if (spec.Kind is SpecKind.Scales or SpecKind.Table or SpecKind.Invalid)
        {
            issue = $"BCD field '{name}' combines BCD with a piecewise conversion; raw only.";
            return null;
        }
        var f = spec.Kind == SpecKind.Linear ? spec.Factor : 1d;
        var o = spec.Kind == SpecKind.Linear ? spec.Offset : 0d;
        if (bits > 8)
            return Wrap(name, "A_UINT32", "LINEAR",
                $"<COMPU-SCALE><COMPU-RATIONAL-COEFFS><COMPU-NUMERATOR><V>{Num(o)}</V><V>{Num(f)}</V></COMPU-NUMERATOR></COMPU-RATIONAL-COEFFS></COMPU-SCALE>")
                .AsBcd(bits / 4);
        var scales = new List<string>();
        var digits = bits / 4;
        for (var raw = 0; raw < (1 << bits); raw++)
        {
            if (!TryDecodeBcd(raw, digits, out var decimalValue)) continue;
            scales.Add($"<COMPU-SCALE><LOWER-LIMIT>{raw}</LOWER-LIMIT><UPPER-LIMIT>{raw}</UPPER-LIMIT>" +
                       $"<COMPU-RATIONAL-COEFFS><COMPU-NUMERATOR><V>{Num(o + f * decimalValue)}</V></COMPU-NUMERATOR></COMPU-RATIONAL-COEFFS></COMPU-SCALE>");
        }
        return Wrap(name, "A_UINT32", "SCALE-LINEAR", string.Concat(scales));
    }

    /// <summary>Decodes big-endian packed BCD (two digits per byte, high nibble first). Any nibble above 9
    /// makes the value invalid (false): it must stay raw.</summary>
    public static bool TryDecodeBcd(ReadOnlySpan<byte> bytes, out long value)
    {
        value = 0;
        if (bytes.Length is 0 or > 9) return false;
        long result = 0;
        foreach (var b in bytes)
        {
            var hi = b >> 4;
            var lo = b & 0xF;
            if (hi > 9 || lo > 9) return false;
            result = result * 100 + hi * 10 + lo;
        }
        value = result;
        return true;
    }

    private static bool TryDecodeBcd(int raw, int digits, out int value)
    {
        value = 0;
        for (var i = digits - 1; i >= 0; i--)
        {
            var nibble = (raw >> (4 * i)) & 0xF;
            if (nibble > 9) return false;
            value = value * 10 + nibble;
        }
        return true;
    }

    private static Spec ReadSpec(XElement type)
    {
        var comps = type.Elements().Where(e => e.Name.LocalName == "COMP").ToArray();
        if (type.Name.LocalName is not ("LINCOMP" or "COMPTBL") || comps.Length == 0)
            return new Spec(SpecKind.Identity, 1, 0, string.Empty, string.Empty);

        if (comps.Length == 1 && !PointDialects.Any(d => comps[0].Attribute(d.X) is not null) && Range(comps[0]).Kind == RangeKind.None)
        {
            if (!Finite((string?)comps[0].Attribute("f"), out var f))
                return new Spec(SpecKind.Invalid, 0, 0, string.Empty, "the factor is not a finite number; raw only.");
            var o = 0d;
            if (comps[0].Attribute("o") is { } oa && !Finite((string?)oa, out o))
                return new Spec(SpecKind.Invalid, 0, 0, string.Empty, "the offset is not a finite number; raw only.");
            return new Spec(SpecKind.Linear, f, o, string.Empty, string.Empty);
        }

        if (comps.All(c => PointDialects.Any(d => c.Attribute(d.X) is not null || c.Attribute(d.Y) is not null)))
        {
            var points = new List<(double X, double Y)>();
            string? pointDialect = null;
            foreach (var c in comps)
            {
                var present = PointDialects.Where(d => c.Attribute(d.X) is not null || c.Attribute(d.Y) is not null).ToArray();
                if (present.Length != 1)
                    return new Spec(SpecKind.Invalid, 0, 0, string.Empty,
                        $"an interpolation point uses several point dialects at once ({AttributesSeen(comps)}); raw only.");
                var (xName, yName) = present[0];
                if (pointDialect is not null && pointDialect != xName)
                    return new Spec(SpecKind.Invalid, 0, 0, string.Empty,
                        $"the interpolation table mixes point dialects ({AttributesSeen(comps)}); raw only.");
                pointDialect = xName;
                if (!Finite((string?)c.Attribute(xName), out var x) || !Finite((string?)c.Attribute(yName), out var y))
                    return new Spec(SpecKind.Invalid, 0, 0, string.Empty, $"an interpolation point has an unreadable {xName}/{yName} value; raw only.");
                points.Add((x, y));
            }
            if (points.Count < 2 || points.Count > MaximumScales || points.Select(p => p.X).Distinct().Count() != points.Count)
                return new Spec(SpecKind.Invalid, 0, 0, string.Empty, "the interpolation table needs at least two points with distinct x; raw only.");
            return new Spec(SpecKind.Table, 1, 0,
                string.Concat(points.Select(p => $"<COMPU-SCALE><LOWER-LIMIT>{Num(p.X)}</LOWER-LIMIT>" +
                                                 $"<COMPU-CONST><V>{Num(p.Y)}</V></COMPU-CONST></COMPU-SCALE>")), string.Empty);
        }

        if (comps.Length > MaximumScales)
            return new Spec(SpecKind.Invalid, 0, 0, string.Empty, "the piecewise chain is too long; raw only.");
        var ranges = new List<(double Lo, double Hi, double F, double O)>();
        string? rangeDialect = null;
        foreach (var c in comps)
        {
            var found = Range(c);
            if (found.Kind == RangeKind.Ambiguous)
                return new Spec(SpecKind.Invalid, 0, 0, string.Empty,
                    $"a piecewise segment declares its range in several dialects with different values ({AttributesSeen(comps)}); raw coded value only.");
            if (found.Kind != RangeKind.Valid)
                return new Spec(SpecKind.Invalid, 0, 0, string.Empty,
                    $"the piecewise chain does not declare a validity range for every segment (attributes seen: {AttributesSeen(comps)}); raw coded value only.");
            if (rangeDialect is not null && rangeDialect != found.Dialect)
                return new Spec(SpecKind.Invalid, 0, 0, string.Empty,
                    $"the piecewise chain mixes range dialects ({AttributesSeen(comps)}); raw coded value only.");
            rangeDialect = found.Dialect;
            var range = (found.Lo, found.Hi);
            if (!Finite((string?)c.Attribute("f"), out var f))
                return new Spec(SpecKind.Invalid, 0, 0, string.Empty, "a piecewise segment has an unreadable factor; raw only.");
            var o = 0d;
            if (c.Attribute("o") is { } oa && !Finite((string?)oa, out o))
                return new Spec(SpecKind.Invalid, 0, 0, string.Empty, "a piecewise segment has an unreadable offset; raw only.");
            ranges.Add((range.Lo, range.Hi, f, o));
        }
        ranges.Sort((a, b) => a.Lo.CompareTo(b.Lo));
        for (var i = 0; i < ranges.Count; i++)
        {
            if (ranges[i].Lo > ranges[i].Hi)
                return new Spec(SpecKind.Invalid, 0, 0, string.Empty, "a piecewise segment has lo above hi; raw only.");
            if (i > 0 && ranges[i].Lo <= ranges[i - 1].Hi)
                return new Spec(SpecKind.Invalid, 0, 0, string.Empty, "piecewise segments overlap; raw only.");
        }
        return new Spec(SpecKind.Scales, 1, 0,
            string.Concat(ranges.Select(r => $"<COMPU-SCALE><LOWER-LIMIT>{Num(r.Lo)}</LOWER-LIMIT><UPPER-LIMIT>{Num(r.Hi)}</UPPER-LIMIT>" +
                $"<COMPU-RATIONAL-COEFFS><COMPU-NUMERATOR><V>{Num(r.O)}</V><V>{Num(r.F)}</V></COMPU-NUMERATOR></COMPU-RATIONAL-COEFFS></COMPU-SCALE>")),
            string.Empty);
    }

    private enum RangeKind { None, Valid, Ambiguous }

    private readonly record struct RangeResult(RangeKind Kind, double Lo, double Hi, string Dialect);

    /// <summary>Range of one COMP element in exactly one dialect. Two dialects present with equal values count as one;
    /// differing values are ambiguous. A half-declared or unreadable pair is "none" (not a range).</summary>
    private static RangeResult Range(XElement comp)
    {
        var found = new List<(string Dialect, double Lo, double Hi)>();
        foreach (var (loName, hiName) in RangeDialects)
            if (Finite((string?)comp.Attribute(loName), out var l) && Finite((string?)comp.Attribute(hiName), out var h))
                found.Add((loName + "/" + hiName, l, h));
        if (found.Count == 0) return new RangeResult(RangeKind.None, 0, 0, string.Empty);
        if (found.Any(f => f.Lo != found[0].Lo || f.Hi != found[0].Hi)) return new RangeResult(RangeKind.Ambiguous, 0, 0, string.Empty);
        return new RangeResult(RangeKind.Valid, found[0].Lo, found[0].Hi, found[0].Dialect);
    }

    /// <summary>Sorted distinct attribute names of the COMP elements (excluding the coefficient names), for the issue text.</summary>
    internal static string AttributesSeen(IEnumerable<XElement> comps) =>
        string.Join(", ", comps.SelectMany(c => c.Attributes()).Select(a => a.Name.LocalName)
            .Where(n => n is not ("f" or "o")).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal)
            .DefaultIfEmpty("none"));

    private static OdxFieldCoding Build(string name, string dataType, Spec spec) => spec.Kind switch
    {
        SpecKind.Scales => Wrap(name, dataType, "SCALE-LINEAR", spec.Xml),
        SpecKind.Table => Wrap(name, dataType, "TAB-INTP", spec.Xml),
        SpecKind.Linear => Wrap(name, dataType, "LINEAR",
            $"<COMPU-SCALE><COMPU-RATIONAL-COEFFS><COMPU-NUMERATOR><V>{Num(spec.Offset)}</V><V>{Num(spec.Factor)}</V></COMPU-NUMERATOR></COMPU-RATIONAL-COEFFS></COMPU-SCALE>"),
        _ => Wrap(name, dataType, "IDENTICAL", string.Empty)
    };

    private static OdxFieldCoding Wrap(string name, string dataType, string category, string scales)
    {
        var dop = XElement.Parse(
            "<DATA-OBJECT-PROP><SHORT-NAME>CDD</SHORT-NAME><COMPU-METHOD><CATEGORY>" + category + "</CATEGORY>" +
            (scales.Length == 0 ? string.Empty : "<COMPU-INTERNAL-TO-PHYS><COMPU-SCALES>" + scales + "</COMPU-SCALES></COMPU-INTERNAL-TO-PHYS>") +
            "</COMPU-METHOD><DIAG-CODED-TYPE BASE-DATA-TYPE=\"" + dataType + "\"/></DATA-OBJECT-PROP>");
        return OdxFieldCoding.Create(dop, new Dictionary<string, XElement>(), "CDD " + name);
    }

    private static bool TryNumber(string text, out double value) =>
        (value = OdxCompuMethod.ParseNumber(text) ?? double.NaN) is var v && !double.IsNaN(v);

    private static bool Finite(string? text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private static string Num(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
