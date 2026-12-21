using System.Globalization;
using System.Text;
using System.Xml;
using RbgCanInsight.DiagData;

namespace RbgCanInsight.Tests.Synthetic;

/// <summary>
/// Emits small invented CANdela-style CDD documents in the shape <see cref="CddCatalogReader"/> parses
/// (PROTOCOLSERVICE templates carrying the service id, DIAGINST entries with a SERVICE and a STATICVALUE that
/// holds the DID or routine identifier, typed data objects with length / unit / linear scaling, DTC entries and
/// ECU variants). Output is deterministic and contains no real vehicle, ECU or customer data.
/// </summary>
/// <summary>One data object (or STRUCT / gap) of a synthetic CDD data record. Positions are packed back to
/// back unless <see cref="TemplateBitOffset"/> (a PDU-relative template position) is set.</summary>
public sealed class CddField
{
    public string Name { get; init; } = "";
    public int Bits { get; init; } = 8;
    public string Unit { get; init; } = "";
    public double? Factor { get; init; }
    public double Offset { get; init; }
    public bool Signed { get; init; }
    /// <summary>CANdela coded encoding: uns, asc, bcd, flt.</summary>
    public string Encoding { get; init; } = "uns";
    /// <summary>Explicit byte order text (big, little, ...), empty when the source declares none.</summary>
    public string Endian { get; init; } = "";
    public int? TemplateBitOffset { get; init; }
    public IReadOnlyList<(int Value, string Text)> Enum { get; init; } = [];
    /// <summary>Emits a piecewise (two COMP) conversion.</summary>
    public bool Piecewise { get; init; }
    /// <summary>Omits the datatype reference so the type cannot be resolved.</summary>
    public bool UnresolvedType { get; init; }
    public bool IsGap { get; init; }
    /// <summary>Fixed element count: a numeric array (qty="field") or, for a STRUCT, a repeated structure.</summary>
    public int Count { get; init; } = 1;
    /// <summary>Piecewise scale chain: inclusive raw range and factor/offset of each segment.</summary>
    public IReadOnlyList<(double Lo, double Hi, double F, double O)> Segments { get; init; } = [];
    /// <summary>Interpolation table points (raw x, physical y).</summary>
    public IReadOnlyList<(double X, double Y)> Points { get; init; } = [];
    /// <summary>Attribute names used for the validity range of <see cref="Segments"/> (default lo/hi).</summary>
    public (string Lo, string Hi) RangeAttrs { get; init; } = ("lo", "hi");
    /// <summary>Attribute names used for <see cref="Points"/> (default x/y).</summary>
    public (string X, string Y) PointAttrs { get; init; } = ("x", "y");
    /// <summary>Emit a second, conflicting range dialect (low/high with other values) on every segment.</summary>
    public bool AmbiguousRange { get; init; }
    /// <summary>When set, every segment after the first uses these range attribute names (mixed dialects in one chain).</summary>
    public (string Lo, string Hi)? SecondRangeAttrs { get; init; }
    /// <summary>Text table entries covering a raw range.</summary>
    public IReadOnlyList<(int Lo, int Hi, string Text)> EnumRanges { get; init; } = [];
    public IReadOnlyList<CddField> Children { get; init; } = [];
    public bool IsStruct => Children.Count > 0;

    public static CddField Gap(int bits) => new() { IsGap = true, Bits = bits };
    public static CddField Struct(string name, params CddField[] children) =>
        new() { Name = name, Children = children };
    public static CddField StructArray(string name, int count, params CddField[] children) =>
        new() { Name = name, Children = children, Count = count };
}

public sealed class CddBuilder
{
    private sealed record DidSpec(int Id, string Name, int Bits, string Unit, double Factor, double Offset, string LongName);
    private sealed record RoutineSpec(int Id, string Name, string LongName);
    private sealed record DtcSpec(int Code, string Name, string Text);
    private sealed record VariantSpec(string Name, string Description);
    private sealed record ServiceSpec(string Name, int ServiceId, int? Sub);

    private readonly List<DidSpec> _dids = [];
    private readonly List<RoutineSpec> _routines = [];
    private readonly List<DtcSpec> _dtcs = [];
    private readonly List<VariantSpec> _variants = [];
    private readonly List<ServiceSpec> _services = [];
    private sealed record RecordSpec(int Id, string Name, IReadOnlyList<CddField> Fields);
    private sealed record ParamRoutineSpec(int Id, string Name, IReadOnlyList<CddField> In, IReadOnlyList<CddField> Out);
    private sealed record DtcRecordSpec(int Code, string Name, string Text, IReadOnlyList<CddField> Snapshot,
        IReadOnlyList<CddField> Extended, string Severity, int? Mask);
    private sealed record IoSpec(int Id, string Name, IReadOnlyList<CddField> State, IReadOnlyList<CddField> Mask);
    private readonly List<IoSpec> _ioControls = [];
    private readonly List<(int? ServiceId, int Code, string Name)> _nrcs = [];
    private readonly List<RecordSpec> _records = [];
    private readonly List<ParamRoutineSpec> _paramRoutines = [];
    private readonly List<DtcRecordSpec> _dtcRecords = [];
    private sealed record DtcSetSpec(int Code, string Name, IReadOnlyList<(int? No, IReadOnlyList<CddField> Fields)> Snapshots,
        IReadOnlyList<(int? No, IReadOnlyList<CddField> Fields)> Extended);
    private readonly List<DtcSetSpec> _dtcSets = [];
    private readonly List<string> _extraXml = [];
    private int _typeCounter;
    private string _ecu = "SYNTH_ECU";

    public CddBuilder Ecu(string name)
    {
        _ecu = name;
        return this;
    }

    /// <summary>Adds a readable DID: a lone scalar data object of <paramref name="bits"/> bits; a non-zero
    /// <paramref name="factor"/> adds linear scaling, a non-empty <paramref name="unit"/> a unit.</summary>
    public CddBuilder Did(int id, string name, int bits = 8, string unit = "", double factor = 1, double offset = 0,
        string longName = "")
    {
        _dids.Add(new DidSpec(id, name, bits, unit, factor, offset, longName));
        return this;
    }

    public CddBuilder Routine(int id, string name, string longName = "")
    {
        _routines.Add(new RoutineSpec(id, name, longName));
        return this;
    }

    public CddBuilder Dtc(int code, string name, string text = "")
    {
        _dtcs.Add(new DtcSpec(code, name, text));
        return this;
    }

    /// <summary>A readable DID whose data record consists of several fields (STRUCTs, gaps, enums...).</summary>
    public CddBuilder DidRecord(int id, string name, params CddField[] fields)
    {
        _records.Add(new RecordSpec(id, name, fields));
        return this;
    }

    /// <summary>A routine with directional input / output parameter records.</summary>
    public CddBuilder RoutineWithParams(int id, string name, IReadOnlyList<CddField> input, IReadOnlyList<CddField> output)
    {
        _paramRoutines.Add(new ParamRoutineSpec(id, name, input, output));
        return this;
    }

    /// <summary>An InputOutputControlByIdentifier (0x2F) DID with controlState (dir="in") and optional
    /// controlEnableMask (dir="mask") record layouts.</summary>
    public CddBuilder IoControl(int id, string name, IReadOnlyList<CddField> state, IReadOnlyList<CddField>? mask = null)
    {
        _ioControls.Add(new IoSpec(id, name, state, mask ?? []));
        return this;
    }

    /// <summary>Declares a negative response code (reader dialect: an NRC element with a v attribute) for one service
    /// (<paramref name="serviceId"/>, via its protocol service) or, when null, for every service.</summary>
    public CddBuilder Nrc(int? serviceId, int code, string name = "")
    {
        _nrcs.Add((serviceId, code, name));
        return this;
    }

    /// <summary>A DTC with optional snapshot / extended data record layouts, severity and status mask.</summary>
    public CddBuilder DtcWithRecords(int code, string name, string text = "",
        IReadOnlyList<CddField>? snapshot = null, IReadOnlyList<CddField>? extended = null,
        string severity = "", int? statusMask = null)
    {
        _dtcRecords.Add(new DtcRecordSpec(code, name, text, snapshot ?? [], extended ?? [], severity, statusMask));
        return this;
    }

    /// <summary>A DTC with several snapshot and extended-data records, each optionally numbered.</summary>
    public CddBuilder DtcWithRecordSets(int code, string name,
        IReadOnlyList<(int? No, IReadOnlyList<CddField> Fields)>? snapshots = null,
        IReadOnlyList<(int? No, IReadOnlyList<CddField> Fields)>? extended = null)
    {
        _dtcSets.Add(new DtcSetSpec(code, name, snapshots ?? [], extended ?? []));
        return this;
    }

    /// <summary>Appends a raw XML fragment inside ECUDOC (unknown elements, malformed parts, templates...).</summary>
    public CddBuilder RawXml(string fragment)
    {
        _extraXml.Add(fragment);
        return this;
    }

    public CddBuilder Variant(string name, string description = "")
    {
        _variants.Add(new VariantSpec(name, description));
        return this;
    }

    /// <summary>A service with a fixed id and optional sub-function (for example SecurityAccess 0x27 / 0x01).</summary>
    public CddBuilder Service(string name, int serviceId, int? subFunction = null)
    {
        _services.Add(new ServiceSpec(name, serviceId, subFunction));
        return this;
    }

    public string Build()
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<CANDELA>\n  <ECUDOC>\n");
        sb.Append("    <ECU qual=\"").Append(Esc(_ecu)).Append("\"><NAME>").Append(Esc(_ecu)).Append("</NAME></ECU>\n");
        foreach (var v in _variants)
            sb.Append("    <ECUVARIANT qual=\"").Append(Esc(v.Name)).Append("\"><NAME>").Append(Esc(v.Name))
                .Append("</NAME><DESC>").Append(Esc(v.Description)).Append("</DESC></ECUVARIANT>\n");

        // Protocol service templates: RDBI (0x22), RC (0x31) and one per extra service.
        sb.Append("    <PROTOCOLSERVICE id=\"_P22\"><QUAL>RDBI</QUAL><REQ><CONSTCOMP id=\"_c22\" spec=\"sid\" bl=\"8\" v=\"34\"/></REQ></PROTOCOLSERVICE>\n");
        sb.Append("    <PROTOCOLSERVICE id=\"_P31\"><QUAL>RC</QUAL><REQ><CONSTCOMP id=\"_c31\" spec=\"sid\" bl=\"8\" v=\"49\"/></REQ></PROTOCOLSERVICE>\n");
        sb.Append("    <PROTOCOLSERVICE id=\"_P2F\"><QUAL>IOCBI</QUAL><REQ><CONSTCOMP id=\"_c2F\" spec=\"sid\" bl=\"8\" v=\"47\"/></REQ></PROTOCOLSERVICE>\n");
        sb.Append("    <DCLSRVTMPL id=\"_D2F\" tmplref=\"_P2F\"><QUAL>Control</QUAL></DCLSRVTMPL>\n");
        sb.Append("    <DCLSRVTMPL id=\"_D22\" tmplref=\"_P22\"><QUAL>Read</QUAL></DCLSRVTMPL>\n");
        sb.Append("    <DCLSRVTMPL id=\"_D31\" tmplref=\"_P31\"><QUAL>Start</QUAL></DCLSRVTMPL>\n");
        for (var i = 0; i < _services.Count; i++)
        {
            var s = _services[i];
            sb.Append("    <PROTOCOLSERVICE id=\"_PX").Append(i).Append("\"><QUAL>").Append(Esc(s.Name)).Append("</QUAL><REQ>")
              .Append("<CONSTCOMP id=\"_cx").Append(i).Append("\" spec=\"sid\" bl=\"8\" v=\"").Append(s.ServiceId.ToString(CultureInfo.InvariantCulture)).Append("\"/>");
            if (s.Sub is { } sub)
                sb.Append("<CONSTCOMP id=\"_cs").Append(i).Append("\" spec=\"sub\" bl=\"8\" v=\"").Append(sub.ToString(CultureInfo.InvariantCulture)).Append("\"/>");
            sb.Append("</REQ></PROTOCOLSERVICE>\n");
            sb.Append("    <DCLSRVTMPL id=\"_DX").Append(i).Append("\" tmplref=\"_PX").Append(i).Append("\"><QUAL>Send</QUAL></DCLSRVTMPL>\n");
        }

        for (var i = 0; i < _nrcs.Count; i++)
        {
            var (sid, code, name) = _nrcs[i];
            var nrc = "<NRC v=\"" + code.ToString(CultureInfo.InvariantCulture) + "\">" + (name.Length > 0 ? "<NAME>" + Esc(name) + "</NAME>" : "") + "</NRC>";
            if (sid is { } id)
                sb.Append("    <PROTOCOLSERVICE id=\"_PN").Append(i).Append("\"><QUAL>NrcOwner").Append(i).Append("</QUAL><REQ><CONSTCOMP id=\"_cn").Append(i)
                  .Append("\" spec=\"sid\" bl=\"8\" v=\"").Append(id.ToString(CultureInfo.InvariantCulture)).Append("\"/></REQ>").Append(nrc).Append("</PROTOCOLSERVICE>\n");
            else
                sb.Append("    ").Append(nrc).Append('\n');
        }
        sb.Append("    <SHSTATIC id=\"_SH\" spec=\"sub\"><QUAL>Identifier</QUAL></SHSTATIC>\n");
        for (var i = 0; i < _dids.Count; i++)
        {
            var d = _dids[i];
            sb.Append("    <LINCOMP id=\"_T").Append(i).Append("\" bm=\"255\"><QUAL>").Append(Esc(d.Name)).Append("Type</QUAL>")
              .Append("<CVALUETYPE bl=\"").Append(d.Bits.ToString(CultureInfo.InvariantCulture)).Append("\" enc=\"uns\" sig=\"0\" qty=\"atom\"/>")
              .Append("<PVALUETYPE bl=\"64\" enc=\"dbl\" sig=\"1\" df=\"flt\" qty=\"atom\">");
            if (d.Unit.Length > 0) sb.Append("<UNIT>").Append(Esc(d.Unit)).Append("</UNIT>");
            sb.Append("</PVALUETYPE><COMP f=\"").Append(Num(d.Factor)).Append("\" o=\"").Append(Num(d.Offset)).Append("\"/></LINCOMP>\n");
        }

        var recordBodies = new List<string>();
        foreach (var r in _records) recordBodies.Add(EmitObjects(sb, r.Fields));
        var routineIn = new List<string>();
        var routineOut = new List<string>();
        foreach (var r in _paramRoutines)
        {
            routineIn.Add(EmitObjects(sb, r.In));
            routineOut.Add(EmitObjects(sb, r.Out));
        }
        var ioState = new List<string>();
        var ioMask = new List<string>();
        foreach (var r in _ioControls)
        {
            ioState.Add(EmitObjects(sb, r.State));
            ioMask.Add(EmitObjects(sb, r.Mask));
        }
        var dtcSnap = new List<string>();
        var dtcExt = new List<string>();
        foreach (var t in _dtcRecords)
        {
            dtcSnap.Add(EmitObjects(sb, t.Snapshot));
            dtcExt.Add(EmitObjects(sb, t.Extended));
        }

        var setBodies = new List<(List<string> Snap, List<string> Ext)>();
        foreach (var t in _dtcSets)
            setBodies.Add((t.Snapshots.Select(r => EmitObjects(sb, r.Fields)).ToList(), t.Extended.Select(r => EmitObjects(sb, r.Fields)).ToList()));

        sb.Append("    <DIAGCLASS>\n");
        for (var i = 0; i < _records.Count; i++)
        {
            var r = _records[i];
            sb.Append("      <DIAGINST id=\"_RI").Append(i).Append("\"><QUAL>").Append(Esc(r.Name)).Append("</QUAL>")
              .Append("<SERVICE id=\"_RIS").Append(i).Append("\" tmplref=\"_D22\"><QUAL>Read</QUAL><SHORTCUTQUAL>")
              .Append(Esc(r.Name)).Append("_Read</SHORTCUTQUAL></SERVICE>")
              .Append("<STATICVALUE shstaticref=\"_SH\" v=\"").Append(r.Id.ToString(CultureInfo.InvariantCulture)).Append("\"/>")
              .Append("<SIMPLECOMPCONT>").Append(recordBodies[i]).Append("</SIMPLECOMPCONT></DIAGINST>\n");
        }
        for (var i = 0; i < _paramRoutines.Count; i++)
        {
            var r = _paramRoutines[i];
            sb.Append("      <DIAGINST id=\"_PR").Append(i).Append("\"><QUAL>").Append(Esc(r.Name)).Append("</QUAL>")
              .Append("<SERVICE id=\"_PRS").Append(i).Append("\" tmplref=\"_D31\"><QUAL>Start</QUAL><SHORTCUTQUAL>")
              .Append(Esc(r.Name)).Append("</SHORTCUTQUAL></SERVICE>")
              .Append("<STATICVALUE shstaticref=\"_SH\" v=\"").Append(r.Id.ToString(CultureInfo.InvariantCulture)).Append("\"/>")
              .Append("<SIMPLECOMPCONT dir=\"in\">").Append(routineIn[i]).Append("</SIMPLECOMPCONT>")
              .Append("<SIMPLECOMPCONT dir=\"out\">").Append(routineOut[i]).Append("</SIMPLECOMPCONT></DIAGINST>\n");
        }
        for (var i = 0; i < _ioControls.Count; i++)
        {
            var r = _ioControls[i];
            sb.Append("      <DIAGINST id=\"_IO").Append(i).Append("\"><QUAL>").Append(Esc(r.Name)).Append("</QUAL>")
              .Append("<SERVICE id=\"_IOS").Append(i).Append("\" tmplref=\"_D2F\"><QUAL>Control</QUAL><SHORTCUTQUAL>")
              .Append(Esc(r.Name)).Append("</SHORTCUTQUAL></SERVICE>")
              .Append("<STATICVALUE shstaticref=\"_SH\" v=\"").Append(r.Id.ToString(CultureInfo.InvariantCulture)).Append("\"/>")
              .Append("<SIMPLECOMPCONT dir=\"in\">").Append(ioState[i]).Append("</SIMPLECOMPCONT>");
            if (ioMask[i].Length > 0) sb.Append("<SIMPLECOMPCONT dir=\"mask\">").Append(ioMask[i]).Append("</SIMPLECOMPCONT>");
            sb.Append("</DIAGINST>\n");
        }
        for (var i = 0; i < _dids.Count; i++)
        {
            var d = _dids[i];
            sb.Append("      <DIAGINST id=\"_I").Append(i).Append("\"><QUAL>").Append(Esc(d.Name)).Append("</QUAL>");
            if (d.LongName.Length > 0) sb.Append("<NAME>").Append(Esc(d.LongName)).Append("</NAME>");
            sb.Append("<SERVICE id=\"_S").Append(i).Append("\" tmplref=\"_D22\"><QUAL>Read</QUAL><SHORTCUTQUAL>")
              .Append(Esc(d.Name)).Append("_Read</SHORTCUTQUAL></SERVICE>")
              .Append("<STATICVALUE shstaticref=\"_SH\" v=\"").Append(d.Id.ToString(CultureInfo.InvariantCulture)).Append("\"/>")
              .Append("<SIMPLECOMPCONT><DATAOBJ dtref=\"_T").Append(i).Append("\"><QUAL>").Append(Esc(d.Name)).Append("</QUAL></DATAOBJ></SIMPLECOMPCONT>")
              .Append("</DIAGINST>\n");
        }
        for (var i = 0; i < _routines.Count; i++)
        {
            var r = _routines[i];
            sb.Append("      <DIAGINST id=\"_R").Append(i).Append("\"><QUAL>").Append(Esc(r.Name)).Append("</QUAL>");
            if (r.LongName.Length > 0) sb.Append("<NAME>").Append(Esc(r.LongName)).Append("</NAME>");
            sb.Append("<SERVICE id=\"_RS").Append(i).Append("\" tmplref=\"_D31\"><QUAL>Start</QUAL><SHORTCUTQUAL>")
              .Append(Esc(r.Name)).Append("</SHORTCUTQUAL></SERVICE>")
              .Append("<STATICVALUE shstaticref=\"_SH\" v=\"").Append(r.Id.ToString(CultureInfo.InvariantCulture)).Append("\"/></DIAGINST>\n");
        }
        for (var i = 0; i < _services.Count; i++)
        {
            var s = _services[i];
            sb.Append("      <DIAGINST id=\"_X").Append(i).Append("\"><QUAL>").Append(Esc(s.Name)).Append("</QUAL>")
              .Append("<SERVICE id=\"_XS").Append(i).Append("\" tmplref=\"_DX").Append(i).Append("\"><QUAL>Send</QUAL><SHORTCUTQUAL>")
              .Append(Esc(s.Name)).Append("</SHORTCUTQUAL></SERVICE></DIAGINST>\n");
        }
        sb.Append("    </DIAGCLASS>\n");

        foreach (var t in _dtcs)
        {
            sb.Append("    <DTC v=\"").Append(t.Code.ToString(CultureInfo.InvariantCulture)).Append("\"><SHORTCUTQUAL>").Append(Esc(t.Name))
              .Append("</SHORTCUTQUAL><NAME>").Append(Esc(t.Text)).Append("</NAME></DTC>\n");
        }
        for (var i = 0; i < _dtcRecords.Count; i++)
        {
            var t = _dtcRecords[i];
            sb.Append("    <DTC v=\"").Append(t.Code.ToString(CultureInfo.InvariantCulture)).Append('"');
            if (t.Severity.Length > 0) sb.Append(" sev=\"").Append(Esc(t.Severity)).Append('"');
            if (t.Mask is { } m) sb.Append(" mask=\"").Append(m.ToString(CultureInfo.InvariantCulture)).Append('"');
            sb.Append("><SHORTCUTQUAL>").Append(Esc(t.Name)).Append("</SHORTCUTQUAL><NAME>").Append(Esc(t.Text)).Append("</NAME>");
            if (dtcSnap[i].Length > 0) sb.Append("<SNAPSHOT>").Append(dtcSnap[i]).Append("</SNAPSHOT>");
            if (dtcExt[i].Length > 0) sb.Append("<EXTDATA>").Append(dtcExt[i]).Append("</EXTDATA>");
            sb.Append("</DTC>\n");
        }
        for (var i = 0; i < _dtcSets.Count; i++)
        {
            var t = _dtcSets[i];
            sb.Append("    <DTC v=\"").Append(t.Code.ToString(CultureInfo.InvariantCulture)).Append("\"><SHORTCUTQUAL>").Append(Esc(t.Name))
              .Append("</SHORTCUTQUAL><NAME>").Append(Esc(t.Name)).Append("</NAME>");
            for (var r = 0; r < t.Snapshots.Count; r++)
                sb.Append("<SNAPSHOT").Append(RecAttr(t.Snapshots[r].No)).Append('>').Append(setBodies[i].Snap[r]).Append("</SNAPSHOT>");
            for (var r = 0; r < t.Extended.Count; r++)
                sb.Append("<EXTDATA").Append(RecAttr(t.Extended[r].No)).Append('>').Append(setBodies[i].Ext[r]).Append("</EXTDATA>");
            sb.Append("</DTC>\n");
        }
        foreach (var fragment in _extraXml) sb.Append("    ").Append(fragment).Append('\n');
        sb.Append("  </ECUDOC>\n</CANDELA>\n");
        return sb.ToString();
    }

    /// <summary>Writes the document to <paramref name="path"/> (UTF-8, no BOM).</summary>
    public string WriteTo(string path)
    {
        File.WriteAllText(path, Build(), new UTF8Encoding(false));
        return path;
    }

    /// <summary>Builds and parses the document with the real reader (temporary file, removed afterwards).</summary>
    public DidCatalog Load()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rbg-synth-cdd-{Guid.NewGuid():N}.cdd");
        try
        {
            WriteTo(path);
            return DidCatalog.Load(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Emits the datatypes of <paramref name="fields"/> into <paramref name="typeSink"/> and returns the
    /// object markup (DATAOBJ / STRUCT / GAPDATAOBJ) that references them.</summary>
    private string EmitObjects(StringBuilder typeSink, IReadOnlyList<CddField> fields)
    {
        var body = new StringBuilder();
        foreach (var f in fields) EmitObject(typeSink, body, f);
        return body.ToString();
    }

    private void EmitObject(StringBuilder typeSink, StringBuilder body, CddField f)
    {
        var position = f.TemplateBitOffset is { } at ? " bitoffset=\"" + at.ToString(CultureInfo.InvariantCulture) + "\"" : "";
        if (f.IsGap)
        {
            body.Append("<GAPDATAOBJ").Append(position).Append(" bl=\"").Append(f.Bits.ToString(CultureInfo.InvariantCulture)).Append("\"/>");
            return;
        }
        if (f.IsStruct)
        {
            var repeat = f.Count > 1 ? " qty=\"field\" minsz=\"" + f.Count.ToString(CultureInfo.InvariantCulture) + "\" maxsz=\"" + f.Count.ToString(CultureInfo.InvariantCulture) + "\"" : "";
            body.Append("<STRUCT").Append(position).Append(repeat).Append("><QUAL>").Append(Esc(f.Name)).Append("</QUAL>");
            foreach (var child in f.Children) EmitObject(typeSink, body, child);
            body.Append("</STRUCT>");
            return;
        }
        var typeId = "_F" + (_typeCounter++).ToString(CultureInfo.InvariantCulture);
        var kind = f.Enum.Count > 0 || f.EnumRanges.Count > 0 ? "TEXTTBL" : f.Points.Count > 0 ? "COMPTBL" : f.Segments.Count > 0 || f.Piecewise || f.Factor is not null || f.Offset != 0 || f.Unit.Length > 0 ? "LINCOMP" : "IDENTICAL";
        var endian = f.Endian.Length > 0 ? " endian=\"" + Esc(f.Endian) + "\"" : "";
        typeSink.Append("    <").Append(kind).Append(" id=\"").Append(typeId).Append("\"><QUAL>").Append(Esc(f.Name)).Append("Type</QUAL>")
            .Append("<CVALUETYPE bl=\"").Append(f.Bits.ToString(CultureInfo.InvariantCulture)).Append("\" enc=\"").Append(Esc(f.Encoding))
            .Append("\" sig=\"").Append(f.Signed ? "1" : "0").Append("\" ").Append(f.Count > 1 ? "qty=\"field\" minsz=\"" + f.Count.ToString(CultureInfo.InvariantCulture) + "\" maxsz=\"" + f.Count.ToString(CultureInfo.InvariantCulture) + "\"" : "qty=\"atom\"").Append(endian).Append("/>");
        if (f.Unit.Length > 0) typeSink.Append("<PVALUETYPE bl=\"64\" enc=\"dbl\" sig=\"1\" df=\"flt\" qty=\"atom\"><UNIT>").Append(Esc(f.Unit)).Append("</UNIT></PVALUETYPE>");
        if (kind == "COMPTBL")
            foreach (var (x, y) in f.Points)
                typeSink.Append("<COMP ").Append(f.PointAttrs.X).Append("=\"").Append(Num(x)).Append("\" ").Append(f.PointAttrs.Y).Append("=\"").Append(Num(y)).Append("\"/>");
        else if (kind == "LINCOMP" && f.Segments.Count > 0)
            for (var i = 0; i < f.Segments.Count; i++)
            {
                var (lo, hi, fa, of) = f.Segments[i];
                var (loName, hiName) = i > 0 && f.SecondRangeAttrs is { } second ? second : f.RangeAttrs;
                typeSink.Append("<COMP ").Append(loName).Append("=\"").Append(Num(lo)).Append("\" ").Append(hiName).Append("=\"").Append(Num(hi)).Append('"');
                if (f.AmbiguousRange) typeSink.Append(" low=\"").Append(Num(lo + 1)).Append("\" high=\"").Append(Num(hi + 1)).Append('"');
                typeSink.Append(" f=\"").Append(Num(fa)).Append("\" o=\"").Append(Num(of)).Append("\"/>");
            }
        else if (kind == "LINCOMP")
        {
            typeSink.Append("<COMP f=\"").Append(Num(f.Factor ?? 1)).Append("\" o=\"").Append(Num(f.Offset)).Append("\"/>");
            if (f.Piecewise) typeSink.Append("<COMP f=\"2\" o=\"0\"/>");
        }
        foreach (var (value, text) in f.Enum)
            typeSink.Append("<TEXTMAP s=\"").Append(value.ToString(CultureInfo.InvariantCulture)).Append("\" e=\"").Append(value.ToString(CultureInfo.InvariantCulture))
                .Append("\"><TEXT><TUV xml:lang=\"en\">").Append(Esc(text)).Append("</TUV></TEXT></TEXTMAP>");
        foreach (var (lo, hi, text) in f.EnumRanges)
            typeSink.Append("<TEXTMAP s=\"").Append(lo.ToString(CultureInfo.InvariantCulture)).Append("\" e=\"").Append(hi.ToString(CultureInfo.InvariantCulture))
                .Append("\"><TEXT><TUV xml:lang=\"en\">").Append(Esc(text)).Append("</TUV></TEXT></TEXTMAP>");
        typeSink.Append("</").Append(kind).Append(">\n");
        body.Append("<DATAOBJ").Append(f.UnresolvedType ? "" : " dtref=\"" + typeId + "\"").Append(position)
            .Append("><QUAL>").Append(Esc(f.Name)).Append("</QUAL></DATAOBJ>");
    }

    private static string RecAttr(int? no) =>
        no is { } n ? " rn=\"" + n.ToString(CultureInfo.InvariantCulture) + "\"" : "";

    private static string Num(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static string Esc(string text) => System.Security.SecurityElement.Escape(text) ?? "";
}
