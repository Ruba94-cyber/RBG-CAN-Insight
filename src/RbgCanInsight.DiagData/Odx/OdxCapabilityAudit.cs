using System.Xml.Linq;

namespace RbgCanInsight.DiagData;

public enum OdxSupportLevel
{
    /// <summary>Read and used for decoding.</summary>
    Supported,
    /// <summary>Read, but only part of the construct is used for decoding.</summary>
    Partial,
    /// <summary>Present in the file but never decoded into physical values; raw data stays visible.</summary>
    NotDecoded
}

/// <summary>One row of the ODX capability matrix.</summary>
public sealed record OdxConstructSupport(string Construct, OdxSupportLevel Level, string Note);

/// <summary>A matrix row together with how often the construct occurs in an audited file.</summary>
public sealed record OdxConstructFinding(OdxConstructSupport Support, int Occurrences);

public sealed record OdxCapabilityReport(string OdxVersion, IReadOnlyList<OdxConstructFinding> Findings)
{
    public IReadOnlyList<OdxConstructFinding> NotDecoded =>
        Findings.Where(f => f.Support.Level == OdxSupportLevel.NotDecoded).ToArray();
    public bool HasUndecodedConstructs => NotDecoded.Count > 0;

    /// <summary>One human-readable reason per construct that is present but not (fully) decoded.</summary>
    public IReadOnlyList<string> VisibleNotes => Findings
        .Where(f => f.Support.Level != OdxSupportLevel.Supported)
        .Select(f => $"{(f.Support.Level == OdxSupportLevel.NotDecoded ? "Not decoded" : "Partly decoded")}: " +
                     $"{f.Support.Construct} ({f.Occurrences} occurrence(s)) - {f.Support.Note}")
        .ToArray();
}

/// <summary>
/// Capability audit of ODX / PDX content: which ISO 22901 constructs a file uses and how the reader handles
/// each of them. The matrix is code (not prose) so tests keep it honest, and constructs that are present but
/// not decoded surface as visible notes instead of silently producing partial results.
/// </summary>
public static class OdxCapabilityAudit
{
    public static readonly IReadOnlyList<OdxConstructSupport> Matrix =
    [
        // Data object properties and conversions
        new("DATA-OBJECT-PROP", OdxSupportLevel.Supported, "Standard-length coded types with COMPU-METHOD."),
        new("COMPU:IDENTICAL", OdxSupportLevel.Supported, "Raw value is the physical value."),
        new("COMPU:LINEAR", OdxSupportLevel.Supported, "Linear conversion."),
        new("COMPU:SCALE-LINEAR", OdxSupportLevel.Supported, "Piecewise linear conversion."),
        new("COMPU:RAT-FUNC", OdxSupportLevel.Supported, "Rational function."),
        new("COMPU:SCALE-RAT-FUNC", OdxSupportLevel.Supported, "Piecewise rational function."),
        new("COMPU:TEXTTABLE", OdxSupportLevel.Supported, "Text table: symbolic labels."),
        new("COMPU:TAB-INTP", OdxSupportLevel.Supported, "Table interpolation, no extrapolation."),
        new("COMPU:COMPUCODE", OdxSupportLevel.NotDecoded, "Program code conversions are never executed; the raw coded value is shown."),
        new("MIN-MAX-LENGTH-TYPE", OdxSupportLevel.Partial, "Terminated values are extracted by OdxStructuredDecoder (DidParameter.DynamicLayout), not by the fixed-field DID decoder."),
        new("LEADING-LENGTH-INFO-TYPE", OdxSupportLevel.Partial, "Length-prefixed values are decoded by OdxStructuredDecoder from DidParameter.DynamicLayout; the live DID decoder still shows raw bytes."),
        new("PARAM-LENGTH-INFO-TYPE", OdxSupportLevel.Partial, "Length from a LENGTH-KEY is evaluated by OdxStructuredDecoder (DidParameter.DynamicLayout); the live DID decoder still shows raw bytes."),
        // Structured data
        new("STRUCTURE", OdxSupportLevel.Partial, "Members decode through OdxStructuredDecoder (DidParameter.DynamicLayout); the live DID decoder handles only plain scalars."),
        new("MUX", OdxSupportLevel.Partial, "Switch key and case selection are evaluated by OdxStructuredDecoder (DidParameter.DynamicLayout); the live DID decoder still shows raw bytes."),
        new("END-OF-PDU-FIELD", OdxSupportLevel.Partial, "Repetition to the end of the PDU is decoded by OdxStructuredDecoder (DidParameter.DynamicLayout); the live DID decoder still shows raw bytes."),
        new("DYNAMIC-LENGTH-FIELD", OdxSupportLevel.Partial, "Counter-driven repetition is decoded by OdxStructuredDecoder (DidParameter.DynamicLayout); the live DID decoder still shows raw bytes."),
        new("STATIC-FIELD", OdxSupportLevel.Partial, "Fixed repetition is decoded by OdxStructuredDecoder (DidParameter.DynamicLayout); the live DID decoder still shows raw bytes."),
        new("TABLE", OdxSupportLevel.Partial, "TABLE-KEY / TABLE-STRUCT row selection is decoded by OdxStructuredDecoder (DidParameter.DynamicLayout); the live DID decoder still shows raw bytes."),
        new("DTC-DOP", OdxSupportLevel.Supported, "DTC definitions are imported."),
        new("ENV-DATA", OdxSupportLevel.Supported, "DTC environment data."),
        new("SINGLE-ECU-JOB", OdxSupportLevel.Partial, "Job name, parameters and referenced services are imported as metadata; program code is never executed."),
        new("MULTIPLE-ECU-JOB", OdxSupportLevel.Partial, "Job name, parameters and referenced services are imported as metadata; program code is never executed."),
        new("PROG-CODE", OdxSupportLevel.NotDecoded, "Job program code is shown as a reference name only and is never executed."),
        // Services
        new("DIAG-SERVICE", OdxSupportLevel.Supported, "Requests, positive responses and inheritance."),
        new("NEG-RESPONSE", OdxSupportLevel.Partial, "Service-specific NRC-CONST codes are imported with their declared text; other negative-response parameters are not decoded."),
        new("STATE-CHART", OdxSupportLevel.Supported, "Session and security pre-conditions of services."),
        // Communication and layers
        new("COMPARAM-SPEC", OdxSupportLevel.Supported, "Communication parameter definitions (P2, P2*, STmin, CAN identifiers)."),
        new("COMPARAM-REF", OdxSupportLevel.Supported, "Communication parameter values per layer."),
        new("ECU-VARIANT-PATTERN", OdxSupportLevel.Supported, "Variant selection from observed identification values."),
        new("PARENT-REF", OdxSupportLevel.Supported, "Layer inheritance with NOT-INHERITED exclusions."),
    ];

    private static readonly Dictionary<string, string> ElementConstructs = new(StringComparer.Ordinal)
    {
        ["DATA-OBJECT-PROP"] = "DATA-OBJECT-PROP",
        ["STRUCTURE"] = "STRUCTURE",
        ["MUX"] = "MUX",
        ["END-OF-PDU-FIELD"] = "END-OF-PDU-FIELD",
        ["DYNAMIC-LENGTH-FIELD"] = "DYNAMIC-LENGTH-FIELD",
        ["STATIC-FIELD"] = "STATIC-FIELD",
        ["TABLE"] = "TABLE",
        ["SINGLE-ECU-JOB"] = "SINGLE-ECU-JOB",
        ["MULTIPLE-ECU-JOB"] = "MULTIPLE-ECU-JOB",
        ["PROG-CODE"] = "PROG-CODE",
        ["DTC-DOP"] = "DTC-DOP",
        ["ENV-DATA"] = "ENV-DATA",
        ["DIAG-SERVICE"] = "DIAG-SERVICE",
        ["NEG-RESPONSE"] = "NEG-RESPONSE",
        ["STATE-CHART"] = "STATE-CHART",
        ["COMPARAM-SPEC"] = "COMPARAM-SPEC",
        ["COMPARAM-REF"] = "COMPARAM-REF",
        ["ECU-VARIANT-PATTERN"] = "ECU-VARIANT-PATTERN",
        ["PARENT-REF"] = "PARENT-REF",
    };

    public static OdxCapabilityReport Analyze(IEnumerable<XDocument> documents)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var version = string.Empty;
        void Add(string key) => counts[key] = counts.GetValueOrDefault(key) + 1;

        foreach (var document in documents)
        {
            if (document.Root is not { } root) continue;
            if (version.Length == 0) version = VersionOf(root);
            foreach (var element in root.DescendantsAndSelf())
            {
                var name = element.Name.LocalName;
                if (ElementConstructs.TryGetValue(name, out var construct)) Add(construct);
                if (name == "COMPU-METHOD")
                {
                    var category = element.Elements().FirstOrDefault(e => e.Name.LocalName == "CATEGORY")?.Value.Trim().ToUpperInvariant();
                    if (!string.IsNullOrEmpty(category)) Add("COMPU:" + category);
                }
                else if (name == "DIAG-CODED-TYPE")
                {
                    var kind = element.Attributes().FirstOrDefault(a => a.Name.LocalName == "type")?.Value.Trim();
                    if (kind is not null)
                    {
                        var colon = kind.IndexOf(':');
                        Add(colon >= 0 ? kind[(colon + 1)..] : kind);
                    }
                }
            }
        }

        var findings = new List<OdxConstructFinding>();
        foreach (var row in Matrix)
            if (counts.TryGetValue(row.Construct, out var n) && n > 0)
                findings.Add(new OdxConstructFinding(row, n));
        // Categories and coded types the matrix does not know are reported explicitly.
        foreach (var (key, n) in counts.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            if (Matrix.Any(r => r.Construct == key)) continue;
            if (key.StartsWith("COMPU:", StringComparison.Ordinal) ||
                key.EndsWith("-TYPE", StringComparison.Ordinal) && key != "STANDARD-LENGTH-TYPE")
                findings.Add(new OdxConstructFinding(new OdxConstructSupport(key, OdxSupportLevel.NotDecoded,
                    "Unknown to the reader; raw coded value only."), n));
        }
        return new OdxCapabilityReport(version, findings);
    }

    /// <summary>Audits an .odx / .odx-d / .pdx file.</summary>
    public static OdxCapabilityReport AnalyzeFile(string path) =>
        Analyze(OdxCatalogReader.ReadAllDocuments(path));

    /// <summary>"2.0.1", "2.2.0" ... from the MODEL-VERSION attribute or a versioned namespace; empty when unknown.</summary>
    private static string VersionOf(XElement root)
    {
        var attribute = ((string?)root.Attribute("MODEL-VERSION"))?.Trim();
        if (!string.IsNullOrEmpty(attribute)) return attribute;
        var ns = root.Name.NamespaceName;
        var marker = ns.LastIndexOf('/');
        var tail = marker >= 0 ? ns[(marker + 1)..] : ns;
        return tail.Length > 0 && char.IsDigit(tail[0]) ? tail : string.Empty;
    }
}
