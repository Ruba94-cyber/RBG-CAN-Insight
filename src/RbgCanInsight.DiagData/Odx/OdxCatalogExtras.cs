using System.Xml.Linq;

namespace RbgCanInsight.DiagData;

/// <summary>
/// Layer-level ODX data attached to the effective catalogs after the service/DID import: communication
/// parameters (with derived timing limits and CAN identifiers), variant-selection patterns and the visible
/// reasons for constructs that are present but not decoded.
/// </summary>
internal static class OdxCatalogExtras
{
    private static readonly HashSet<string> LayerNames =
        ["PROTOCOL", "FUNCTIONAL-GROUP", "BASE-VARIANT", "ECU-VARIANT", "ECU-SHARED-DATA"];

    public static IReadOnlyList<DidCatalog> Apply(
        IReadOnlyList<DidCatalog> catalogs, IReadOnlyList<XDocument> documents, IReadOnlyList<XDocument> auxiliary)
    {
        var all = documents.Concat(auxiliary).ToArray();
        var layers = all.SelectMany(d => d.Descendants()).Where(e => LayerNames.Contains(e.Name.LocalName)).ToArray();
        var byId = IndexIds(all);
        var notes = OdxCapabilityAudit.Analyze(all).VisibleNotes;
        var layersById = layers
            .Select(l => (Id: (string?)l.Attribute("ID") ?? "", Layer: l)).Where(x => x.Id.Length > 0)
            .GroupBy(x => x.Id, StringComparer.Ordinal).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single().Layer, StringComparer.Ordinal);

        return catalogs.Select(catalog =>
        {
            var leaf = layers.FirstOrDefault(l => ShortName(l) == catalog.Ecu && l.Name.LocalName == "ECU-VARIANT") ??
                       layers.FirstOrDefault(l => ShortName(l) == catalog.Ecu);
            var chain = leaf is null ? layers.ToList() : Chain(leaf, layersById);
            var references = chain.SelectMany(OdxCommParamReader.ReadRefs).ToArray();
            var parameters = OdxCommParamReader.Resolve(references, byId);
            var matches = leaf is null ? [] : ReadMatches(leaf, catalog);
            var jobs = OdxJobReader.Read(chain, byId, catalog);
            return CopyExtras(catalog, parameters, matches, notes) with { Jobs = jobs, DeclaredNegativeResponses = OdxNrcReader.Read(chain, byId, catalog) };
        }).ToArray();
    }

    private static DidCatalog CopyExtras(DidCatalog catalog, IReadOnlyList<DiagnosticCommParam> parameters,
        IReadOnlyList<DiagnosticVariantMatch> matches, IReadOnlyList<string> notes)
    {
        var result = catalog with
        {
            CommunicationParameters = parameters,
            Timing = OdxCommParamReader.Timing(parameters),
            VariantMatches = matches,
            CapabilityNotes = notes
        };
        // CAN identifiers from communication parameters fill in a connection only when the file gave none.
        if (catalog.ConnectionDefinitions.Count == 0)
        {
            var (request, response) = OdxCommParamReader.CanIdentifiers(parameters);
            if (request is not null || response is not null)
            {
                var extended = (request ?? response) > 0x7FF;
                result = result with
                {
                    Connections =
                    [
                        new DiagnosticConnection(catalog.Ecu, request, response, extended,
                            extended ? "29-bit physical" : "11-bit physical", catalog.Ecu, catalog.SourcePath)
                    ]
                };
            }
        }
        return result;
    }

    /// <summary>Parents first, the leaf last, so the leaf's values override inherited ones.</summary>
    private static List<XElement> Chain(XElement leaf, IReadOnlyDictionary<string, XElement> layersById)
    {
        var ordered = new List<XElement>();
        var visited = new HashSet<XElement>();
        void Visit(XElement layer, int depth)
        {
            if (depth > 64 || !visited.Add(layer)) return;
            foreach (var parent in layer.Elements().Where(e => e.Name.LocalName == "PARENT-REFS")
                         .Elements().Where(e => e.Name.LocalName == "PARENT-REF"))
                if ((string?)parent.Attribute("ID-REF") is { Length: > 0 } id && layersById.TryGetValue(id, out var target))
                    Visit(target, depth + 1);
            ordered.Add(layer);
        }
        Visit(leaf, 0);
        return ordered;
    }

    private static IReadOnlyList<DiagnosticVariantMatch> ReadMatches(XElement layer, DidCatalog catalog)
    {
        var result = new List<DiagnosticVariantMatch>();
        foreach (var match in layer.Descendants().Where(e => e.Name.LocalName == "MATCHING-PARAMETER"))
        {
            var expected = match.Elements().FirstOrDefault(e => e.Name.LocalName == "EXPECTED-VALUE")?.Value.Trim();
            if (string.IsNullOrEmpty(expected)) continue;
            var service = (string?)match.Elements().FirstOrDefault(e => e.Name.LocalName == "DIAG-COMM-SNREF")?.Attribute("SHORT-NAME");
            var parameter = (string?)match.Elements().FirstOrDefault(e => e.Name.LocalName == "OUT-PARAM-IF-SNREF")?.Attribute("SHORT-NAME") ?? "";
            int? did = catalog.ServiceDefinitions
                .FirstOrDefault(s => s.ServiceId == 0x22 && s.Identifier is not null && s.Name == service)?.Identifier;
            result.Add(new DiagnosticVariantMatch(did, parameter, expected));
        }
        return result;
    }

    private static string ShortName(XElement element) =>
        element.Elements().FirstOrDefault(e => e.Name.LocalName == "SHORT-NAME")?.Value.Trim() ?? string.Empty;

    private static IReadOnlyDictionary<string, XElement> IndexIds(IEnumerable<XDocument> documents)
    {
        var unique = new Dictionary<string, XElement>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in documents.SelectMany(d => d.Descendants()))
        {
            var id = (string?)node.Attribute("ID");
            if (string.IsNullOrWhiteSpace(id) || ambiguous.Contains(id)) continue;
            if (!unique.TryAdd(id, node)) { unique.Remove(id); ambiguous.Add(id); }
        }
        return unique;
    }
}
