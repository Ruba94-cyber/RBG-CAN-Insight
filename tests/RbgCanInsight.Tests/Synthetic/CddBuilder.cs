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

        sb.Append("    <DIAGCLASS>\n");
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

    private static string Num(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static string Esc(string text) => System.Security.SecurityElement.Escape(text) ?? "";
}
