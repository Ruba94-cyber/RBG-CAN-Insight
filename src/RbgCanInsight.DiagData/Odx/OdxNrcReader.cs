using System.Xml.Linq;

namespace RbgCanInsight.DiagData;

/// <summary>
/// Reads the service-specific negative response codes declared by ODX NEG-RESPONSE elements (NRC-CONST parameters with
/// their CODED-VALUE list). A NEG-RESPONSE referenced by a DIAG-SERVICE belongs to that service; a
/// GLOBAL-NEG-RESPONSE applies to every service (ServiceId null). The text is the parameter / response long name,
/// falling back to its short name; nothing is taken from the ISO table here.
/// </summary>
internal static class OdxNrcReader
{
    public static IReadOnlyList<DiagnosticNrcDeclaration> Read(
        IEnumerable<XElement> layers, IReadOnlyDictionary<string, XElement> byId, DidCatalog catalog)
    {
        var result = new Dictionary<(byte? Sid, byte Nrc), DiagnosticNrcDeclaration>();
        foreach (var layer in layers)
        {
            foreach (var service in layer.Descendants().Where(e => e.Name.LocalName == "DIAG-SERVICE"))
            {
                var name = Text(service, "SHORT-NAME");
                var sid = catalog.ServiceDefinitions.FirstOrDefault(s => s.Name == name)?.ServiceId;
                if (sid is null) continue;
                foreach (var reference in service.Descendants().Where(e => e.Name.LocalName == "NEG-RESPONSE-REF"))
                    if (byId.TryGetValue((string?)reference.Attribute("ID-REF") ?? "", out var response))
                        Add(result, sid, response);
            }
            foreach (var global in layer.Descendants().Where(e => e.Name.LocalName == "GLOBAL-NEG-RESPONSE"))
                Add(result, null, global);
        }
        return result.Values.OrderBy(d => d.ServiceId).ThenBy(d => d.Nrc).ToArray();
    }

    private static void Add(Dictionary<(byte? Sid, byte Nrc), DiagnosticNrcDeclaration> result, byte? sid, XElement response)
    {
        var responseText = Text(response, "LONG-NAME") is { Length: > 0 } l ? l : Text(response, "SHORT-NAME");
        foreach (var param in response.Descendants().Where(e => e.Name.LocalName == "PARAM" &&
                     e.Attributes().Any(a => a.Name.LocalName == "type" && a.Value.EndsWith("NRC-CONST", StringComparison.Ordinal))))
        {
            var text = Text(param, "LONG-NAME") is { Length: > 0 } pl ? pl : responseText.Length > 0 ? responseText : Text(param, "SHORT-NAME");
            foreach (var value in param.Descendants().Where(e => e.Name.LocalName == "CODED-VALUE"))
                if (OdxCompuMethod.ParseNumber(value.Value) is { } n && n is >= 0 and <= 255 && n % 1 == 0)
                    result.TryAdd((sid, (byte)n), new DiagnosticNrcDeclaration(sid, (byte)n, text));
        }
    }

    private static string Text(XElement e, string name) =>
        e.Elements().FirstOrDefault(c => c.Name.LocalName == name)?.Value.Trim() ?? string.Empty;
}
