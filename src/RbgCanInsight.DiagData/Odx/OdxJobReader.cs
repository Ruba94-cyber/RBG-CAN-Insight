using System.Xml.Linq;

namespace RbgCanInsight.DiagData;

/// <summary>
/// Reads ODX SINGLE-ECU-JOB and MULTIPLE-ECU-JOB elements of a layer chain as metadata: names, functional class,
/// INPUT / OUTPUT / NEG-OUTPUT parameters with their data objects (DOP-BASE-REF resolved against the document ids),
/// referenced diagnostic services and PROG-CODE names. Program code is never executed or interpreted.
/// </summary>
internal static class OdxJobReader
{
    public static IReadOnlyList<DiagnosticJob> Read(
        IEnumerable<XElement> layers, IReadOnlyDictionary<string, XElement> byId, DidCatalog catalog)
    {
        var jobs = new Dictionary<string, DiagnosticJob>(StringComparer.Ordinal);
        foreach (var layer in layers)
            foreach (var element in layer.Descendants().Where(e => e.Name.LocalName is "SINGLE-ECU-JOB" or "MULTIPLE-ECU-JOB"))
            {
                var name = Text(element, "SHORT-NAME");
                if (name.Length == 0) continue;
                var services = catalog.ServiceDefinitions.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
                var diag = new List<string>();
                var unresolved = new List<string>();
                foreach (var reference in element.Descendants().Where(e => e.Name.LocalName is "DIAG-COMM-REF" or "DIAG-COMM-SNREF"))
                {
                    string target;
                    if (reference.Name.LocalName == "DIAG-COMM-SNREF")
                        target = (string?)reference.Attribute("SHORT-NAME") ?? string.Empty;
                    else
                    {
                        var id = (string?)reference.Attribute("ID-REF") ?? string.Empty;
                        target = byId.TryGetValue(id, out var node) ? Text(node, "SHORT-NAME") : string.Empty;
                        if (target.Length == 0) { unresolved.Add(id); continue; }
                    }
                    diag.Add(target);
                    if (!services.Contains(target)) unresolved.Add(target);
                }
                var functional = string.Join(", ", element.Descendants()
                    .Where(e => e.Name.LocalName is "FUNCTIONAL-CLASS-REF" or "FUNCTIONAL-CLASS-SNREF")
                    .Select(e => e.Name.LocalName == "FUNCTIONAL-CLASS-SNREF"
                        ? (string?)e.Attribute("SHORT-NAME") ?? string.Empty
                        : byId.TryGetValue((string?)e.Attribute("ID-REF") ?? "", out var fc) ? Text(fc, "SHORT-NAME") : string.Empty)
                    .Where(t => t.Length > 0));
                var codes = element.Descendants().Where(e => e.Name.LocalName == "PROG-CODE")
                    .Select(e => Text(e, "CODE-FILE") is { Length: > 0 } f ? f : Text(e, "SHORT-NAME")).Where(t => t.Length > 0).ToArray();
                jobs[element.Name.LocalName + ":" + name] = new DiagnosticJob(
                    name, Text(element, "LONG-NAME"), element.Name.LocalName == "MULTIPLE-ECU-JOB", functional,
                    Params(element, "INPUT-PARAM", byId), Params(element, "OUTPUT-PARAM", byId), Params(element, "NEG-OUTPUT-PARAM", byId),
                    codes, diag, unresolved.Distinct(StringComparer.Ordinal).ToArray(), catalog.Ecu, catalog.SourcePath);
            }
        return jobs.Values.OrderBy(j => j.Name, StringComparer.Ordinal).ToArray();
    }

    private static IReadOnlyList<DiagnosticJobParameter> Params(XElement job, string elementName, IReadOnlyDictionary<string, XElement> byId) =>
        job.Descendants().Where(e => e.Name.LocalName == elementName).Select(p =>
        {
            var reference = p.Elements().FirstOrDefault(e => e.Name.LocalName is "DOP-BASE-REF" or "DOP-BASE-SNREF");
            var id = (string?)reference?.Attribute("ID-REF") ?? (string?)reference?.Attribute("SHORT-NAME") ?? string.Empty;
            XElement? dop = null;
            var resolved = reference is not null && reference.Name.LocalName == "DOP-BASE-REF" && byId.TryGetValue(id, out dop);
            if (reference is not null && reference.Name.LocalName == "DOP-BASE-SNREF")
                resolved = byId.Values.FirstOrDefault(e => e.Name.LocalName.StartsWith("DATA-OBJECT", StringComparison.Ordinal) &&
                    Text(e, "SHORT-NAME") == id) is { } found && (dop = found) is not null;
            var coded = dop?.Descendants().FirstOrDefault(e => e.Name.LocalName == "DIAG-CODED-TYPE");
            var unitId = dop?.Descendants().FirstOrDefault(e => e.Name.LocalName == "UNIT-REF")?.Attribute("ID-REF")?.Value;
            var unit = unitId is not null && byId.TryGetValue(unitId, out var u)
                ? Text(u, "DISPLAY-NAME") is { Length: > 0 } d ? d : Text(u, "SHORT-NAME") : string.Empty;
            return new DiagnosticJobParameter(Text(p, "SHORT-NAME"), Text(p, "LONG-NAME"),
                dop is null ? string.Empty : Text(dop, "SHORT-NAME"), (string?)coded?.Attribute("BASE-DATA-TYPE") ?? string.Empty,
                unit, reference is null || resolved, id);
        }).ToArray();

    private static string Text(XElement e, string name) =>
        e.Elements().FirstOrDefault(c => c.Name.LocalName == name)?.Value.Trim() ?? string.Empty;
}
