using System.Globalization;
using System.Xml.Linq;

namespace RbgCanInsight.DiagData;

/// <summary>Result of laying out one CANdela data record: its fields plus every reason a part of the
/// layout stayed raw-only.</summary>
internal sealed record CddRecordLayout(
    IReadOnlyList<DiagnosticFieldDefinition> Fields, IReadOnlyList<string> Issues)
{
    public static readonly CddRecordLayout Empty = new([], []);
    public bool IsEmpty => Fields.Count == 0;
}

/// <summary>
/// Lays out a CANdela data record (the children of one SIMPLECOMPCONT-like container) into
/// <see cref="DiagnosticFieldDefinition"/> items with verified, record-relative bit offsets.
/// Rules:
/// <list type="bullet">
/// <item>Objects are packed back to back in document order (DATAOBJ, STRUCT members, GAPDATAOBJ gaps).</item>
/// <item>An explicit BITOFFSET (attribute or child element) is a template position counted from the PDU start;
/// <see cref="CddTemplateResolver"/> converts it using the response header width.</item>
/// <item>A datatype that is missing, ambiguous or without a coded length makes every following position
/// unknown until an explicit resolvable BITOFFSET restores it; such fields are raw-only (offset -1).</item>
/// <item>Float (32/64 bit), packed BCD (4/8 bit), piecewise chains with declared ranges, interpolation tables and
/// text ranges are converted through <see cref="CddConversion"/>; fixed-size arrays expand to one field per element.
/// Anything not fully understood keeps its offset but is raw only, with the reason in the issue list.</item>
/// <item>Unknown elements are ignored.</item>
/// </list>
/// </summary>
internal static class CddRecordReader
{
    private const int MaximumDepth = 24;
    private const int MaximumFields = 20000;
    private const int MaximumArray = 256;

    public static CddRecordLayout Read(
        IEnumerable<XElement> containers, IReadOnlyDictionary<string, XElement> byId, int? headerBits)
    {
        var state = new State(byId, headerBits);
        foreach (var container in containers)
            foreach (var child in container.Elements())
                state.Process(child, string.Empty, 0);
        return new CddRecordLayout(state.Fields, state.Issues.Distinct(StringComparer.Ordinal).ToArray());
    }

    private sealed class State(IReadOnlyDictionary<string, XElement> byId, int? headerBits)
    {
        public readonly List<DiagnosticFieldDefinition> Fields = [];
        public readonly List<string> Issues = [];
        private long? _cursor = 0;

        public void Process(XElement element, string prefix, int depth)
        {
            if (depth > MaximumDepth || Fields.Count >= MaximumFields) return;
            switch (element.Name.LocalName)
            {
                case "DATAOBJ":
                    ReadObject(element, prefix);
                    break;
                case "STRUCT":
                    ApplyExplicitPosition(element, Label(element, prefix));
                    var structPrefix = Label(element, prefix);
                    var repeat = StructCount(element);
                    if (repeat > 1 && element.Descendants().Any(d => d.Attributes().Any(a =>
                            a.Name.LocalName.Equals("bitoffset", StringComparison.OrdinalIgnoreCase)) ||
                            d.Name.LocalName == "BITOFFSET"))
                    {
                        Issues.Add($"Array '{structPrefix}' has members with explicit positions; only its first element is laid out, the rest is raw only.");
                        repeat = 1;
                        foreach (var child in element.Elements())
                            Process(child, structPrefix + "[0]", depth + 1);
                        _cursor = null;
                        break;
                    }
                    if (repeat <= 1)
                    {
                        foreach (var child in element.Elements())
                            Process(child, structPrefix, depth + 1);
                        break;
                    }
                    for (var i = 0; i < repeat; i++)
                        foreach (var child in element.Elements())
                            Process(child, $"{structPrefix}[{i}]", depth + 1);
                    break;
                case "GAPDATAOBJ":
                    ApplyExplicitPosition(element, "gap");
                    var gap = (int?)CddTemplateResolver.ParseNumber((string?)element.Attribute("bl")) ??
                              (int?)CddTemplateResolver.ParseNumber(ChildText(element, "BITLENGTH"));
                    if (gap is > 0 && _cursor is not null) _cursor += gap;
                    else
                    {
                        _cursor = null;
                        Issues.Add("A gap object without a bit length makes the following layout unknown.");
                    }
                    break;
            }
        }

        private void ReadObject(XElement element, string prefix)
        {
            var name = Label(element, prefix);
            ApplyExplicitPosition(element, name);
            var reference = ((string?)element.Attribute("dtref"))?.Trim();
            XElement? type = null;
            if (!string.IsNullOrEmpty(reference)) byId.TryGetValue(reference, out type);
            if (type is null || DiagnosticParameterHierarchyReader.IsAmbiguousCddType(type))
            {
                Issues.Add($"Datatype of '{name}' is missing or ambiguous; its layout and everything after it is raw only.");
                _cursor = null;
                return;
            }

            var coded = type.Elements().FirstOrDefault(e => e.Name.LocalName == "CVALUETYPE");
            var bits = CodedBits(coded);
            if (bits is null)
            {
                Issues.Add($"Datatype of '{name}' has no fixed coded length; its layout and everything after it is raw only.");
                _cursor = null;
                return;
            }

            var encoding = ((string?)coded!.Attribute("enc"))?.Trim().ToLowerInvariant() ?? string.Empty;
            var count = ElementCount(coded, encoding);
            if (count > 1)
            {
                // A fixed-size array of numeric elements becomes one field per element.
                var each = bits.Value / count;
                for (var i = 0; i < count && Fields.Count < MaximumFields; i++)
                    AddField(element, type, coded, $"{name}[{i}]", each, encoding);
                return;
            }
            AddField(element, type, coded, name, bits.Value, encoding);
        }

        private void AddField(XElement element, XElement type, XElement coded, string name, int bits, string encoding)
        {
            var signed = (string?)coded.Attribute("sig") == "1";
            var byteOrder = ByteOrderOf(coded, element);
            var offset = _cursor is { } c && c <= int.MaxValue ? (int)c : -1;
            var aligned = offset >= 0 && offset % 8 == 0 && bits % 8 == 0;
            if (byteOrder.Length == 0 && aligned && encoding is "uns" or "asc" or "bcd" or "flt" or "dbl" or "ieee")
                byteOrder = "BIG_ENDIAN"; // ISO 14229 data records are big-endian unless a field says otherwise.

            var dataType = encoding switch
            {
                "uns" => signed ? "A_INT32" : "A_UINT32",
                "asc" => "A_ASCIISTRING",
                "bcd" => "A_BCD",
                "flt" or "dbl" or "ieee" => bits == 64 ? "A_FLOAT64" : "A_FLOAT32",
                "" => "A_BYTEFIELD",
                _ => "A_" + encoding.ToUpperInvariant()
            };

            double? factor = null, shift = null;
            var piecewise = false;
            var values = (IReadOnlyList<DiagnosticEnumValue>)[];
            var meanings = (IReadOnlyList<DiagnosticDeclaredValueMeaning>)[];
            switch (type.Name.LocalName)
            {
                case "LINCOMP":
                case "COMPTBL":
                    var comps = type.Elements().Where(e => e.Name.LocalName == "COMP").ToArray();
                    if (comps.Length == 1 && Finite((string?)comps[0].Attribute("f"), out var f))
                    {
                        factor = f;
                        if (Finite((string?)comps[0].Attribute("o"), out var o)) shift = o;
                    }
                    else if (comps.Length > 1)
                    {
                        piecewise = true;
                    }
                    break;
                case "TEXTTBL":
                    meanings = CddDeclaredValueReader.Read(type);
                    values = OdxDeclaredValueReader.ExactIntegerValues(meanings);
                    break;
            }

            var integer = encoding is "uns" && bits <= 64;
            var text = encoding is "asc";
            var isFloat = encoding is "flt" or "dbl" or "ieee";
            var isBcd = encoding is "bcd";
            OdxFieldCoding? coding = null;
            string? conversionIssue = null;
            if (offset >= 0 && aligned && !text)
            {
                if (isFloat) coding = CddConversion.ForFloat(type, name, bits, out conversionIssue);
                else if (isBcd) coding = CddConversion.ForBcd(type, name, bits, out conversionIssue);
                else if (integer) coding = CddConversion.ForInteger(type, name, signed, meanings, out conversionIssue);
            }
            else if (offset >= 0 && integer)
            {
                coding = CddConversion.ForInteger(type, name, signed, meanings, out conversionIssue);
            }
            if (coding is not null)
            {
                piecewise = false;
                factor = shift = null;
                if (isBcd) dataType = "A_UINT32";
            }
            if (conversionIssue is not null) Issues.Add(conversionIssue);

            var convertible = coding is not null
                ? byteOrder.Length > 0 || bits == 8 && offset % 8 == 0
                : offset >= 0 && !piecewise && (integer || text) && (byteOrder.Length > 0 || bits == 8 && offset % 8 == 0);
            var description = ChildText(element, "DESC");
            if (offset < 0)
                description = Join(description, "Position unknown: raw only.");
            else if (conversionIssue is not null)
                description = Join(description, "Conversion not applied: raw coded value only.");
            else if (piecewise)
                description = Join(description, "Piecewise conversion is not applied: raw coded value only.");
            else if (coding is null && !integer && !text)
                description = Join(description, $"Encoding '{(encoding.Length == 0 ? "unspecified" : encoding)}' is not converted: raw only.");
            else if (byteOrder.Length == 0 && !convertible)
                description = Join(description, "Byte order is not declared for this unaligned field: raw only.");

            var longName = ChildText(element, "NAME");
            Fields.Add(new DiagnosticFieldDefinition(
                name,
                longName,
                description,
                offset,
                bits,
                dataType,
                CddDataTypeReader.PhysicalUnit(type),
                DirectDouble(element, "MINVALUE", "MIN"),
                DirectDouble(element, "MAXVALUE", "MAX"),
                factor,
                shift,
                IsSigned: signed && integer,
                ByteOrder: byteOrder,
                Values: values,
                SupportsPhysicalConversion: convertible,
                Odx: convertible ? coding : null));
            if (_cursor is not null) _cursor += bits;
        }

        /// <summary>An explicit BITOFFSET (attribute or child) re-anchors the cursor from the PDU start.</summary>
        private void ApplyExplicitPosition(XElement element, string name)
        {
            var raw = ((string?)element.Attributes().FirstOrDefault(a =>
                          a.Name.LocalName.Equals("bitoffset", StringComparison.OrdinalIgnoreCase)))
                      ?? ChildText(element, "BITOFFSET");
            if (string.IsNullOrWhiteSpace(raw)) return;
            var declared = CddTemplateResolver.ParseNumber(raw);
            if (declared is null || declared < 0)
            {
                Issues.Add($"Template position '{raw}' of '{name}' is not a valid bit offset; raw only.");
                _cursor = null;
                return;
            }
            var relative = CddTemplateResolver.ToRecordOffset(declared.Value, headerBits);
            if (relative is null)
            {
                Issues.Add(headerBits is null
                    ? $"Template position {declared} of '{name}' cannot be resolved: the response header width is unknown; raw only."
                    : $"Template position {declared} of '{name}' lies inside the {headerBits}-bit response header; raw only.");
                _cursor = null;
                return;
            }
            _cursor = relative;
        }
    }

    /// <summary>Number of elements of a fixed-size numeric array (qty="field", equal min and max); 1 otherwise.
    /// Text and untyped byte fields stay a single field.</summary>
    private static int ElementCount(XElement coded, string encoding)
    {
        if ((string?)coded.Attribute("qty") != "field" || encoding is not ("uns" or "bcd" or "flt" or "dbl" or "ieee")) return 1;
        return int.TryParse((string?)coded.Attribute("minsz"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var min) &&
               int.TryParse((string?)coded.Attribute("maxsz"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var max) &&
               min == max && min is > 1 and <= MaximumArray ? min : 1;
    }

    private static int StructCount(XElement element) =>
        int.TryParse((string?)element.Attribute("minsz"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var min) &&
        int.TryParse((string?)element.Attribute("maxsz"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var max) &&
        min == max && min is > 1 and <= MaximumArray ? min : 1;

    private static int? CodedBits(XElement? coded)
    {
        if (coded is null) return null;
        if (!int.TryParse((string?)coded.Attribute("bl"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bl) || bl <= 0)
            return null;
        if ((string?)coded.Attribute("qty") != "field") return bl;
        // A fixed-size field of elements declares equal minimum and maximum element counts.
        if (int.TryParse((string?)coded.Attribute("minsz"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var min) &&
            int.TryParse((string?)coded.Attribute("maxsz"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var max) &&
            min == max && min > 0 && (long)bl * min <= 65536)
            return bl * min;
        return null;
    }

    /// <summary>Explicit byte order from the field or its coded type: big/high-low/Motorola or
    /// little/low-high/Intel. Anything else counts as not declared.</summary>
    private static string ByteOrderOf(XElement coded, XElement owner)
    {
        var raw = (string?)coded.Attribute("endian") ?? (string?)coded.Attribute("byteorder") ??
                  (string?)owner.Attribute("endian") ?? (string?)owner.Attribute("byteorder") ??
                  ChildText(owner, "BYTEORDER");
        raw = raw?.Trim().ToLowerInvariant() ?? string.Empty;
        return raw switch
        {
            "big" or "be" or "hl" or "highlow" or "high_low" or "motorola" or "big_endian" => "BIG_ENDIAN",
            "little" or "le" or "lh" or "lowhigh" or "low_high" or "intel" or "little_endian" => "LITTLE_ENDIAN",
            _ => string.Empty
        };
    }

    private static string Label(XElement element, string prefix)
    {
        var name = ((string?)element.Attribute("qual")) is { Length: > 0 } q ? q : ChildText(element, "QUAL");
        if (name.Length == 0) name = ChildText(element, "NAME");
        if (name.Length == 0) name = "Unnamed";
        return prefix.Length == 0 ? name : prefix + "." + name;
    }

    private static string ChildText(XElement element, string name)
    {
        var child = element.Elements().FirstOrDefault(e => e.Name.LocalName == name);
        if (child is null) return string.Empty;
        var tuv = child.Descendants().FirstOrDefault(e => e.Name.LocalName == "TUV");
        return ((string?)child.Attribute("v") ?? tuv?.Value ?? child.Value).Trim();
    }

    private static double? DirectDouble(XElement element, params string[] names)
    {
        foreach (var name in names)
            if (Finite(ChildText(element, name), out var value)) return value;
        return null;
    }

    private static bool Finite(string? text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private static string Join(string a, string b) => a.Length == 0 ? b : a + " " + b;
}
