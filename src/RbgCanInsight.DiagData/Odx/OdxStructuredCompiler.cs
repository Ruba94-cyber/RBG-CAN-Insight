using System.Globalization;
using System.Xml.Linq;

namespace RbgCanInsight.DiagData;

/// <summary>
/// Compiles the POS-RESPONSE of an ODX read service into an <see cref="OdxDynamicLayout"/> when it uses
/// constructs a flat fixed-offset field list cannot express: MUX, TABLE, STATIC-FIELD, DYNAMIC-LENGTH-FIELD,
/// END-OF-PDU-FIELD, nested STRUCTURE with variable members, and LEADING-LENGTH / PARAM-LENGTH / MIN-MAX-LENGTH
/// coded types (ISO 22901-1). COMPU-CODE is never executed. A response of plain scalars compiles to null.
/// </summary>
internal static class OdxStructuredCompiler
{
    private const int MaximumDepth = 16;
    private const int MaximumNodes = 20000;

    public static OdxDynamicLayout? Compile(
        XElement response,
        IReadOnlyDictionary<string, XElement> byId,
        IReadOnlyDictionary<string, XElement?> byShortName,
        int recordOrigin)
    {
        var ctx = new Context(byId, byShortName);
        var nodes = new List<OdxLayoutNode>();
        foreach (var param in response.Descendants().Where(e => e.Name.LocalName == "PARAM" &&
                     e.Parent?.Name.LocalName == "PARAMS" && e.Parent.Parent == response))
        {
            if (CompileParam(param, ctx, 0) is { } node) nodes.Add(node);
        }
        if (ctx.Constructs.Count == 0) return null;
        return new OdxDynamicLayout
        {
            Parameters = nodes,
            RecordOriginByte = recordOrigin,
            Constructs = ctx.Constructs.OrderBy(c => c, StringComparer.Ordinal).ToArray(),
            Issues = ctx.Issues.Distinct(StringComparer.Ordinal).ToArray()
        };
    }

    private sealed class Context(IReadOnlyDictionary<string, XElement> byId, IReadOnlyDictionary<string, XElement?> byShortName)
    {
        public IReadOnlyDictionary<string, XElement> ById { get; } = byId;
        public IReadOnlyDictionary<string, XElement?> ByShortName { get; } = byShortName;
        public HashSet<string> Constructs { get; } = new(StringComparer.Ordinal);
        public List<string> Issues { get; } = [];
        public int Nodes;
    }

    private static OdxLayoutNode? CompileParam(XElement param, Context ctx, int depth)
    {
        if (depth > MaximumDepth || ++ctx.Nodes > MaximumNodes)
        {
            ctx.Issues.Add("The response layout is nested too deeply or too large; the rest stays raw.");
            return null;
        }
        var type = ParamType(param);
        var name = ChildText(param, "SHORT-NAME");
        var id = (string?)param.Attribute("ID") ?? string.Empty;
        var keyId = id.Length > 0 ? id : name;
        var bytePosition = Int(ChildText(param, "BYTE-POSITION"));
        var bitPosition = Int(ChildText(param, "BIT-POSITION"));
        var longName = ChildText(param, "LONG-NAME");

        OdxLayoutNode Const(int bits) => new()
        {
            Name = name, KeyId = keyId, BytePosition = bytePosition, BitPosition = bitPosition, BitLength = bits, Emit = false
        };

        switch (type)
        {
            case "CODED-CONST" or "RESERVED" or "NRC-CONST":
            {
                var coded = param.Descendants().FirstOrDefault(e => e.Name.LocalName == "DIAG-CODED-TYPE");
                var bits = Int(coded?.Descendants().FirstOrDefault(e => e.Name.LocalName == "BIT-LENGTH")?.Value) ??
                           Int(ChildText(param, "BIT-LENGTH")) ?? 0;
                return Const(bits);
            }
            case "MATCHING-REQUEST-PARAM":
                return Const((Int(ChildText(param, "BYTE-LENGTH")) ?? 0) * 8);
            case "SYSTEM":
                return null;
            case "TABLE-KEY":
            {
                var table = CompileTable(param, ctx, depth);
                if (table is null) return null;
                ctx.Constructs.Add("TABLE");
                return new OdxLayoutNode
                {
                    Name = name, LongName = longName, KeyId = keyId, Kind = OdxLayoutKind.TableKey,
                    BytePosition = bytePosition, BitPosition = bitPosition, Table = table
                };
            }
            case "TABLE-STRUCT":
            {
                var keyRef = RefValue(param, "TABLE-KEY-REF", "TABLE-KEY-SNREF", ctx, out var keyTarget);
                ctx.Constructs.Add("TABLE");
                return new OdxLayoutNode
                {
                    Name = name, LongName = longName, KeyId = keyId, Kind = OdxLayoutKind.TableStruct,
                    BytePosition = bytePosition, BitPosition = bitPosition,
                    TableKeyRef = keyTarget is not null && (string?)keyTarget.Attribute("ID") is { Length: > 0 } kid ? kid : keyRef
                };
            }
        }

        // VALUE, PHYS-CONST, LENGTH-KEY: the data object is referenced.
        var dop = ResolveRef(param, "DOP-REF", "DOP-SNREF", ctx);
        OdxLayoutNode? node;
        if (dop is null)
        {
            if (type == "LENGTH-KEY") return null;
            var coded = param.Descendants().FirstOrDefault(e => e.Name.LocalName == "DIAG-CODED-TYPE");
            if (coded is null) return null;
            node = Scalar(param, coded, null, ctx, name);
        }
        else
        {
            node = CompileDop(dop, name, ctx, depth + 1);
        }
        if (node is null) return null;
        var positioned = new OdxLayoutNode
        {
            Name = name.Length > 0 ? name : node.Name, LongName = longName.Length > 0 ? longName : node.LongName,
            KeyId = keyId, Kind = node.Kind, BytePosition = bytePosition, BitPosition = bitPosition,
            Length = node.Length, BitLength = node.BitLength, BaseDataType = node.BaseDataType, LittleEndian = node.LittleEndian,
            Coding = node.Coding, Unit = node.Unit, Emit = type != "PHYS-CONST" && node.Emit,
            IsLengthKey = type == "LENGTH-KEY", LengthKeyRef = node.LengthKeyRef, MinMax = node.MinMax,
            Children = node.Children, StructureByteSize = node.StructureByteSize, Item = node.Item, Count = node.Count,
            ItemByteSize = node.ItemByteSize, OffsetBytes = node.OffsetBytes, CountNode = node.CountNode,
            MinItems = node.MinItems, MaxItems = node.MaxItems, SwitchKey = node.SwitchKey,
            MuxBytePosition = node.MuxBytePosition, Cases = node.Cases, DefaultCase = node.DefaultCase,
            Table = node.Table, TableKeyRef = node.TableKeyRef
        };
        return positioned;
    }

    private static OdxLayoutNode? CompileDop(XElement dop, string paramName, Context ctx, int depth)
    {
        if (depth > MaximumDepth || ++ctx.Nodes > MaximumNodes)
        {
            ctx.Issues.Add("The response layout is nested too deeply or too large; the rest stays raw.");
            return null;
        }
        var name = ChildText(dop, "SHORT-NAME");
        var longName = ChildText(dop, "LONG-NAME");
        switch (dop.Name.LocalName)
        {
            case "DATA-OBJECT-PROP" or "DTC-DOP":
            {
                var coded = dop.Descendants().FirstOrDefault(e => e.Name.LocalName == "DIAG-CODED-TYPE");
                return coded is null ? null : Scalar(dop, coded, dop, ctx, name);
            }
            case "STRUCTURE":
            {
                var children = new List<OdxLayoutNode>();
                foreach (var p in dop.Elements().Where(e => e.Name.LocalName == "PARAMS")
                             .SelectMany(e => e.Elements()).Where(e => e.Name.LocalName == "PARAM"))
                    if (CompileParam(p, ctx, depth + 1) is { } child) children.Add(child);
                ctx.Constructs.Add("STRUCTURE");
                return new OdxLayoutNode
                {
                    Name = name, LongName = longName, Kind = OdxLayoutKind.Structure, Children = children,
                    StructureByteSize = Int(ChildText(dop, "BYTE-SIZE"))
                };
            }
            case "STATIC-FIELD":
            {
                ctx.Constructs.Add("STATIC-FIELD");
                var item = ResolveRef(dop, "BASIC-STRUCTURE-REF", "BASIC-STRUCTURE-SNREF", ctx);
                var itemNode = item is null ? null : CompileDop(item, name, ctx, depth + 1);
                if (itemNode is null) { ctx.Issues.Add($"STATIC-FIELD '{name}' has no resolvable item structure; raw only."); return null; }
                return new OdxLayoutNode
                {
                    Name = name, LongName = longName, Kind = OdxLayoutKind.StaticField, Item = itemNode,
                    Count = Int(ChildText(dop, "FIXED-NUMBER-OF-ITEMS")) ?? 0,
                    ItemByteSize = Int(ChildText(dop, "ITEM-BYTE-SIZE"))
                };
            }
            case "DYNAMIC-LENGTH-FIELD":
            {
                ctx.Constructs.Add("DYNAMIC-LENGTH-FIELD");
                var item = ResolveRef(dop, "BASIC-STRUCTURE-REF", "BASIC-STRUCTURE-SNREF", ctx);
                var itemNode = item is null ? null : CompileDop(item, name, ctx, depth + 1);
                var determine = dop.Elements().FirstOrDefault(e => e.Name.LocalName == "DETERMINE-NUMBER-OF-ITEMS");
                var countDop = determine is null ? null : ResolveRef(determine, "DATA-OBJECT-PROP-REF", "DATA-OBJECT-PROP-SNREF", ctx);
                var countNode = countDop is null ? null : CompileDop(countDop, name + ".count", ctx, depth + 1);
                if (itemNode is null || countNode is null || determine is null)
                {
                    ctx.Issues.Add($"DYNAMIC-LENGTH-FIELD '{name}' lacks a resolvable item structure or item counter; raw only.");
                    return null;
                }
                return new OdxLayoutNode
                {
                    Name = name, LongName = longName, Kind = OdxLayoutKind.DynamicLengthField, Item = itemNode,
                    OffsetBytes = Int(ChildText(dop, "OFFSET")) ?? 0,
                    CountNode = new OdxLayoutNode
                    {
                        Name = countNode.Name, Length = countNode.Length, BitLength = countNode.BitLength,
                        BaseDataType = countNode.BaseDataType, LittleEndian = countNode.LittleEndian, Coding = countNode.Coding,
                        BytePosition = Int(ChildText(determine, "BYTE-POSITION")) ?? 0,
                        BitPosition = Int(ChildText(determine, "BIT-POSITION"))
                    }
                };
            }
            case "END-OF-PDU-FIELD":
            {
                ctx.Constructs.Add("END-OF-PDU-FIELD");
                var item = ResolveRef(dop, "BASIC-STRUCTURE-REF", "BASIC-STRUCTURE-SNREF", ctx);
                var itemNode = item is null ? null : CompileDop(item, name, ctx, depth + 1);
                if (itemNode is null) { ctx.Issues.Add($"END-OF-PDU-FIELD '{name}' has no resolvable item structure; raw only."); return null; }
                return new OdxLayoutNode
                {
                    Name = name, LongName = longName, Kind = OdxLayoutKind.EndOfPduField, Item = itemNode,
                    MinItems = Int(ChildText(dop, "MIN-NUMBER-OF-ITEMS")), MaxItems = Int(ChildText(dop, "MAX-NUMBER-OF-ITEMS"))
                };
            }
            case "MUX":
                return CompileMux(dop, name, longName, ctx, depth);
            default:
                ctx.Issues.Add($"Data object '{name}' of kind {dop.Name.LocalName} is not part of the structured decoder; raw only.");
                return null;
        }
    }

    private static OdxLayoutNode? CompileMux(XElement mux, string name, string longName, Context ctx, int depth)
    {
        ctx.Constructs.Add("MUX");
        var switchElement = mux.Elements().FirstOrDefault(e => e.Name.LocalName == "SWITCH-KEY");
        var keyDop = switchElement is null ? null : ResolveRef(switchElement, "DATA-OBJECT-PROP-REF", "DATA-OBJECT-PROP-SNREF", ctx);
        var keyScalar = keyDop is null ? null : CompileDop(keyDop, name + ".switch", ctx, depth + 1);
        if (switchElement is null || keyScalar is null)
        {
            ctx.Issues.Add($"MUX '{name}' has no resolvable switch key; raw only.");
            return null;
        }
        var cases = new List<OdxMuxCase>();
        foreach (var c in mux.Descendants().Where(e => e.Name.LocalName == "CASE"))
        {
            var structure = ResolveRef(c, "STRUCTURE-REF", "STRUCTURE-SNREF", ctx);
            var node = structure is null ? null : CompileDop(structure, ChildText(c, "SHORT-NAME"), ctx, depth + 1);
            var lower = Num(ChildText(c, "LOWER-LIMIT"));
            var upper = Num(ChildText(c, "UPPER-LIMIT")) ?? lower;
            if (node is null || lower is null || upper is null)
            {
                ctx.Issues.Add($"MUX '{name}' case '{ChildText(c, "SHORT-NAME")}' is incomplete; it stays raw.");
                continue;
            }
            cases.Add(new OdxMuxCase(ChildText(c, "SHORT-NAME"), lower.Value, upper.Value, node));
        }
        OdxLayoutNode? defaultCase = null;
        var def = mux.Elements().FirstOrDefault(e => e.Name.LocalName == "DEFAULT-CASE");
        if (def is not null)
        {
            var structure = ResolveRef(def, "STRUCTURE-REF", "STRUCTURE-SNREF", ctx);
            defaultCase = structure is null ? null : CompileDop(structure, ChildText(def, "SHORT-NAME"), ctx, depth + 1);
        }
        return new OdxLayoutNode
        {
            Name = name, LongName = longName, Kind = OdxLayoutKind.Mux,
            SwitchKey = new OdxLayoutNode
            {
                Name = keyScalar.Name.Length > 0 ? keyScalar.Name : name + ".switch", Length = keyScalar.Length,
                BitLength = keyScalar.BitLength, BaseDataType = keyScalar.BaseDataType, LittleEndian = keyScalar.LittleEndian,
                Coding = keyScalar.Coding, Unit = keyScalar.Unit,
                BytePosition = Int(ChildText(switchElement, "BYTE-POSITION")) ?? 0,
                BitPosition = Int(ChildText(switchElement, "BIT-POSITION"))
            },
            MuxBytePosition = Int(ChildText(mux, "BYTE-POSITION")) ?? 0,
            Cases = cases, DefaultCase = defaultCase
        };
    }

    private static OdxTableModel? CompileTable(XElement keyParam, Context ctx, int depth)
    {
        var table = ResolveRef(keyParam, "TABLE-REF", "TABLE-SNREF", ctx);
        if (table is null || table.Name.LocalName != "TABLE")
        {
            ctx.Issues.Add($"TABLE-KEY '{ChildText(keyParam, "SHORT-NAME")}' does not reference a resolvable TABLE; raw only.");
            return null;
        }
        var keyDop = ResolveRef(table, "KEY-DOP-REF", "KEY-DOP-SNREF", ctx);
        var keyNode = keyDop is null ? null : CompileDop(keyDop, ChildText(table, "SHORT-NAME") + ".key", ctx, depth + 1);
        if (keyNode is null)
        {
            ctx.Issues.Add($"TABLE '{ChildText(table, "SHORT-NAME")}' has no resolvable key data object; raw only.");
            return null;
        }
        var rows = new List<OdxTableRow>();
        foreach (var row in table.Elements().Where(e => e.Name.LocalName == "TABLE-ROW"))
        {
            var structure = ResolveRef(row, "STRUCTURE-REF", "STRUCTURE-SNREF", ctx);
            var node = structure is null ? null : CompileDop(structure, ChildText(row, "SHORT-NAME"), ctx, depth + 1);
            rows.Add(new OdxTableRow(ChildText(row, "SHORT-NAME"), ChildText(row, "KEY"), node));
        }
        return new OdxTableModel(ChildText(table, "SHORT-NAME"), keyNode, rows);
    }

    private static OdxLayoutNode? Scalar(XElement owner, XElement coded, XElement? dop, Context ctx, string name)
    {
        var kind = (coded.Attributes().FirstOrDefault(a => a.Name.LocalName == "type")?.Value ?? "STANDARD-LENGTH-TYPE").Trim();
        var colon = kind.IndexOf(':');
        if (colon >= 0) kind = kind[(colon + 1)..];
        var baseType = (string?)coded.Attribute("BASE-DATA-TYPE") ?? string.Empty;
        var order = coded.Elements().FirstOrDefault(e => e.Name.LocalName == "IS-HIGHLOW-BYTE-ORDER")?.Value.Trim();
        var little = string.Equals(order, "false", StringComparison.OrdinalIgnoreCase);
        var coding = dop is null ? null : OdxFieldCoding.Create(dop, ctx.ById, name);
        var unit = dop is null ? string.Empty : UnitOf(dop, ctx);
        var common = new OdxLayoutNode
        {
            Name = name, BaseDataType = baseType, LittleEndian = little, Coding = coding, Unit = unit,
            LongName = dop is null ? string.Empty : ChildText(dop, "LONG-NAME")
        };
        OdxLayoutNode With(OdxLengthKind length, int bits, string lengthKeyRef = "", OdxVariableLengthType? minMax = null) => new()
        {
            Name = common.Name, LongName = common.LongName, BaseDataType = baseType, LittleEndian = little,
            Coding = coding, Unit = unit, Length = length, BitLength = bits, LengthKeyRef = lengthKeyRef, MinMax = minMax
        };
        switch (kind)
        {
            case "STANDARD-LENGTH-TYPE":
            {
                var bits = Int(coded.Descendants().FirstOrDefault(e => e.Name.LocalName == "BIT-LENGTH")?.Value);
                if (bits is not > 0) return null;
                return With(OdxLengthKind.Standard, bits.Value);
            }
            case "LEADING-LENGTH-INFO-TYPE":
            {
                ctx.Constructs.Add("LEADING-LENGTH-INFO-TYPE");
                var bits = Int(coded.Descendants().FirstOrDefault(e => e.Name.LocalName == "BIT-LENGTH")?.Value);
                if (bits is not (> 0 and <= 32) || bits % 8 != 0)
                {
                    ctx.Issues.Add($"'{name}': LEADING-LENGTH-INFO-TYPE needs a whole-byte length prefix of at most 32 bit; raw only.");
                    return null;
                }
                return With(OdxLengthKind.LeadingLength, bits.Value);
            }
            case "PARAM-LENGTH-INFO-TYPE":
            {
                ctx.Constructs.Add("PARAM-LENGTH-INFO-TYPE");
                var key = ResolveRef(coded, "LENGTH-KEY-REF", "LENGTH-KEY-SNREF", ctx, out var keyId);
                var target = key is not null && (string?)key.Attribute("ID") is { Length: > 0 } id ? id : keyId;
                if (target.Length == 0)
                {
                    ctx.Issues.Add($"'{name}': PARAM-LENGTH-INFO-TYPE has no LENGTH-KEY reference; raw only.");
                    return null;
                }
                return With(OdxLengthKind.ParamLength, 0, target);
            }
            case "MIN-MAX-LENGTH-TYPE":
            {
                ctx.Constructs.Add("MIN-MAX-LENGTH-TYPE");
                var parsed = OdxVariableLengthType.Parse(coded);
                if (parsed is null)
                {
                    ctx.Issues.Add($"'{name}': MIN-MAX-LENGTH-TYPE is malformed; raw only.");
                    return null;
                }
                return With(OdxLengthKind.MinMax, 0, minMax: parsed);
            }
            default:
                ctx.Issues.Add($"'{name}': coded type {kind} is not supported; raw only.");
                return null;
        }
    }

    private static string UnitOf(XElement dop, Context ctx)
    {
        var id = dop.Descendants().FirstOrDefault(e => e.Name.LocalName == "UNIT-REF")?.Attribute("ID-REF")?.Value;
        if (id is null || !ctx.ById.TryGetValue(id, out var unit)) return string.Empty;
        var display = ChildText(unit, "DISPLAY-NAME");
        return display.Length > 0 ? display : ChildText(unit, "SHORT-NAME");
    }

    private static string ParamType(XElement param)
    {
        var type = param.Attributes().FirstOrDefault(a => a.Name.LocalName == "type")?.Value.Trim();
        if (string.IsNullOrEmpty(type)) return "VALUE";
        var colon = type.IndexOf(':');
        return colon >= 0 ? type[(colon + 1)..] : type;
    }

    private static XElement? ResolveRef(XElement owner, string idName, string snName, Context ctx) =>
        ResolveRef(owner, idName, snName, ctx, out _);

    private static XElement? ResolveRef(XElement owner, string idName, string snName, Context ctx, out string reference)
    {
        reference = string.Empty;
        var element = owner.Elements().FirstOrDefault(e => e.Name.LocalName == idName || e.Name.LocalName == snName);
        if (element is null) return null;
        if (element.Name.LocalName == idName)
        {
            reference = (string?)element.Attribute("ID-REF") ?? string.Empty;
            return reference.Length > 0 && ctx.ById.TryGetValue(reference, out var byId) ? byId : null;
        }
        reference = (string?)element.Attribute("SHORT-NAME") ?? string.Empty;
        return reference.Length > 0 && ctx.ByShortName.TryGetValue(reference, out var byName) ? byName : null;
    }

    private static string RefValue(XElement owner, string idName, string snName, Context ctx, out XElement? target)
    {
        target = ResolveRef(owner, idName, snName, ctx, out var reference);
        return reference;
    }

    private static string ChildText(XElement element, string name) =>
        element.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? string.Empty;

    private static int? Int(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : null;

    private static double? Num(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;
}
