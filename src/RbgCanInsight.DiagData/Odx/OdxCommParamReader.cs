using System.Xml.Linq;

namespace RbgCanInsight.DiagData;

/// <summary>
/// Reads ODX communication parameters: the values a layer assigns through COMPARAM-REFS, resolved to names
/// (and units) from COMPARAM-SPEC / DATA-OBJECT-PROP definitions anywhere in the supplied documents. Only
/// values with an unambiguous referenced name are returned; the timing limits are converted to milliseconds
/// only when the unit is declared.
/// </summary>
public static class OdxCommParamReader
{
    /// <summary>COMPARAM-REFS of one layer element (own entries only, no inheritance).</summary>
    public static IReadOnlyList<(string Id, string Value)> ReadRefs(XElement layer)
    {
        var result = new List<(string, string)>();
        foreach (var reference in layer.Elements().Where(e => e.Name.LocalName == "COMPARAM-REFS")
                     .Elements().Where(e => e.Name.LocalName == "COMPARAM-REF"))
        {
            var id = ((string?)reference.Attribute("ID-REF"))?.Trim();
            if (string.IsNullOrEmpty(id)) continue;
            var simple = reference.Elements().FirstOrDefault(e => e.Name.LocalName == "SIMPLE-VALUE")?.Value.Trim();
            // A complex value is not flattened into a scalar; only plain values are read.
            if (simple is null) continue;
            result.Add((id, simple));
        }
        return result;
    }

    public static IReadOnlyList<DiagnosticCommParam> Resolve(
        IEnumerable<(string Id, string Value)> references, IReadOnlyDictionary<string, XElement> byId)
    {
        // Later entries (the leaf layer) override earlier ones (inherited) for the same parameter.
        var byName = new Dictionary<string, DiagnosticCommParam>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, value) in references)
        {
            if (!byId.TryGetValue(id, out var definition)) continue;
            var name = definition.Elements().FirstOrDefault(e => e.Name.LocalName == "SHORT-NAME")?.Value.Trim();
            if (string.IsNullOrEmpty(name)) continue;
            byName[name] = new DiagnosticCommParam(name, value, UnitOf(definition, byId));
        }
        return byName.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static DiagnosticTimingLimits? Timing(IReadOnlyList<DiagnosticCommParam> parameters)
    {
        double? Ms(Func<string, bool> match)
        {
            var parameter = parameters.FirstOrDefault(p => match(Normalise(p.Name)));
            if (parameter?.Number is not { } number) return null;
            return Normalise(parameter.Unit) switch
            {
                "us" or "\u00b5s" or "microsecond" or "microseconds" => number / 1000d,
                "ms" or "millisecond" or "milliseconds" => number,
                "s" or "sec" or "second" or "seconds" => number * 1000d,
                _ => null // a missing or unknown unit is never guessed
            };
        }

        var p2Star = Ms(n => n.Contains("p2star", StringComparison.Ordinal) || n.Contains("p2ext", StringComparison.Ordinal));
        var p2 = Ms(n => (n.Contains("p2max", StringComparison.Ordinal) || n.Contains("p2server", StringComparison.Ordinal)) &&
                         !n.Contains("star", StringComparison.Ordinal) && !n.Contains("ext", StringComparison.Ordinal));
        var stMin = Ms(n => n.Contains("stmin", StringComparison.Ordinal));
        var limits = new DiagnosticTimingLimits(p2, p2Star, stMin);
        return limits.HasAny ? limits : null;
    }

    /// <summary>CAN identifiers carried as communication parameters, when present.</summary>
    public static (uint? Request, uint? Response) CanIdentifiers(IReadOnlyList<DiagnosticCommParam> parameters)
    {
        uint? Find(string token)
        {
            var parameter = parameters.FirstOrDefault(p => Normalise(p.Name).Contains(token, StringComparison.Ordinal));
            var number = parameter is null ? null : ParseUnsigned(parameter.Value);
            return number is <= uint.MaxValue ? (uint)number.Value : null;
        }
        return (Find("canphysreqid"), Find("canrespusdtid"));
    }

    private static string UnitOf(XElement definition, IReadOnlyDictionary<string, XElement> byId)
    {
        var dop = definition;
        var reference = definition.Elements().FirstOrDefault(e => e.Name.LocalName == "DATA-OBJECT-PROP-REF");
        if (reference is not null)
        {
            var id = (string?)reference.Attribute("ID-REF");
            if (id is null || !byId.TryGetValue(id, out dop!)) return string.Empty;
        }
        var unitId = dop.Elements().FirstOrDefault(e => e.Name.LocalName == "UNIT-REF")?.Attribute("ID-REF")?.Value;
        if (unitId is null || !byId.TryGetValue(unitId, out var unit)) return string.Empty;
        return (unit.Elements().FirstOrDefault(e => e.Name.LocalName == "DISPLAY-NAME")?.Value ??
                unit.Elements().FirstOrDefault(e => e.Name.LocalName == "SHORT-NAME")?.Value ?? string.Empty).Trim();
    }

    private static string Normalise(string text) =>
        text.Replace("_", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal)
            .Replace("*", "star", StringComparison.Ordinal).Trim().ToLowerInvariant();

    private static long? ParseUnsigned(string text)
    {
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.TryParse(text.AsSpan(2), System.Globalization.NumberStyles.AllowHexSpecifier,
                System.Globalization.CultureInfo.InvariantCulture, out var hex) ? hex : null;
        return long.TryParse(text, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var value) && value >= 0 ? value : null;
    }
}
