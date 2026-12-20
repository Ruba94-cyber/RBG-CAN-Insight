using System.IO.Compression;
using System.Text;
using RbgCanInsight.DiagData;

namespace RbgCanInsight.Tests.Synthetic;

/// <summary>
/// Builds invented ODX 2.2 documents and PDX packages for tests by describing a <see cref="DidCatalog"/> and
/// running it through the real <see cref="OdxCatalogWriter"/> (so the output is schema-shaped and deterministic),
/// plus helpers that wrap hand-written ODX in a PDX ZIP. No real vehicle or customer data.
/// </summary>
public sealed class OdxBuilder
{
    private readonly List<DidParameter> _dids = [];
    private readonly List<DiagnosticTroubleCode> _dtcs = [];
    private readonly List<DiagnosticRoutine> _routines = [];
    private readonly List<DiagnosticServiceDefinition> _services = [];
    private string _ecu = "SYNTH_ECU";
    private const string Source = "synthetic.odx-d";

    public OdxBuilder Ecu(string name)
    {
        _ecu = name;
        return this;
    }

    public OdxBuilder Did(int did, string name, string unit = "", double? factor = null, double? offset = null,
        int? bits = 8, double? min = null, double? max = null, string dataType = "A_UINT32")
    {
        _dids.Add(new DidParameter(did, name, "", "", unit, min, max, factor, offset, dataType, bits, _ecu, Source));
        return this;
    }

    public OdxBuilder Dtc(int code, string name, string text = "")
    {
        _dtcs.Add(new DiagnosticTroubleCode(code, name, text, "", _ecu, Source));
        return this;
    }

    public OdxBuilder Routine(int id, string name)
    {
        _routines.Add(new DiagnosticRoutine(id, name, "", "", _ecu, Source));
        return this;
    }

    public OdxBuilder Service(byte serviceId, string name, byte? subFunction = null, int? identifier = null)
    {
        _services.Add(new DiagnosticServiceDefinition(serviceId, subFunction, identifier, name, "", "", _ecu, Source));
        return this;
    }

    public DidCatalog ToCatalog() =>
        new("Synthetic", _ecu, Source, _dids, _dtcs, _routines, _services);

    /// <summary>Writes the ODX-D file at <paramref name="path"/> through <see cref="OdxCatalogWriter"/>.</summary>
    public string WriteTo(string path)
    {
        OdxCatalogWriter.Write(ToCatalog(), path);
        return path;
    }

    /// <summary>The ODX-D text.</summary>
    public string BuildText()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rbg-synth-odx-{Guid.NewGuid():N}.odx-d");
        try
        {
            WriteTo(path);
            return File.ReadAllText(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>A PDX package (ZIP) holding this ODX-D plus any extra members (name -> text).</summary>
    public byte[] ToPdxBytes(IReadOnlyDictionary<string, string>? extraMembers = null) =>
        Pdx(new Dictionary<string, string>(extraMembers ?? new Dictionary<string, string>())
        {
            [_ecu + ".odx-d"] = BuildText()
        });

    /// <summary>Wraps hand-written ODX content in a root element. <paramref name="xmlns"/> selects the ODX
    /// namespace (2.0.x and 2.2.x differ only there and in MODEL-VERSION).</summary>
    public static string RawDocument(string content, string version = "2.2.0", string xmlns = "") =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<ODX" +
        (xmlns.Length > 0 ? " xmlns=\"" + xmlns + "\"" : "") + " MODEL-VERSION=\"" + version + "\">" + content + "</ODX>";

    /// <summary>REQUEST, POS-RESPONSE and DIAG-SERVICE of a ReadDataByIdentifier service for <paramref name="did"/>.
    /// <paramref name="responseParams"/> are PARAM elements; <paramref name="definitions"/> holds the DOPs and other
    /// referenced definitions (use <c>DOP_{name}</c> as the DATA-OBJECT-PROP id).</summary>
    public static string ReadService(string name, int did, string responseParams, string definitions = "") => $"""
        <REQUEST ID="REQ_{name}">
          <PARAM SEMANTIC="SERVICE-ID"><CODED-VALUE>34</CODED-VALUE><DIAG-CODED-TYPE><BIT-LENGTH>8</BIT-LENGTH></DIAG-CODED-TYPE></PARAM>
          <PARAM SEMANTIC="ID"><CODED-VALUE>{did}</CODED-VALUE><DIAG-CODED-TYPE><BIT-LENGTH>16</BIT-LENGTH></DIAG-CODED-TYPE></PARAM>
        </REQUEST>
        <POS-RESPONSE ID="RESP_{name}">{responseParams}</POS-RESPONSE>
        {definitions}
        <DIAG-SERVICE><SHORT-NAME>Read_{name}</SHORT-NAME><REQUEST-REF ID-REF="REQ_{name}"/><POS-RESPONSE-REF ID-REF="RESP_{name}"/></DIAG-SERVICE>
        """;

    /// <summary>Wraps arbitrary ODX documents in a PDX ZIP, entries in ordinal name order (deterministic).</summary>
    public static byte[] Pdx(IReadOnlyDictionary<string, string> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in members.OrderBy(m => m.Key, StringComparer.Ordinal))
            {
                var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
                entry.LastWriteTime = new DateTimeOffset(2035, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(text);
            }
        }
        return stream.ToArray();
    }

    /// <summary>Writes the PDX package to <paramref name="path"/> and returns the path.</summary>
    public string WritePdx(string path, IReadOnlyDictionary<string, string>? extraMembers = null)
    {
        File.WriteAllBytes(path, ToPdxBytes(extraMembers));
        return path;
    }
}
