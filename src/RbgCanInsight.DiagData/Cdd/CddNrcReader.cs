using System.Xml.Linq;

namespace RbgCanInsight.DiagData;

/// <summary>
/// Reads declared negative response codes from a CANdela document into <see cref="DiagnosticNrcDeclaration"/>s, the same
/// model the ODX reader fills. The element names of real CANdela files cannot be verified offline: this reader accepts an
/// explicit dialect only (an <c>NRC</c> element with a numeric <c>v</c> attribute and an optional <c>NAME</c>/<c>QUAL</c>
/// child or <c>name</c> attribute) and is proven by synthetic round trips. An <c>NRC</c> below a SERVICE or PROTOCOLSERVICE
/// belongs to that service (resolved structurally to its SID); one elsewhere applies to every service. A document with
/// no such element yields an empty list, which is never read as "no NRC is allowed".
/// </summary>
internal static class CddNrcReader
{
    public static IReadOnlyList<DiagnosticNrcDeclaration> Read(XDocument document, IReadOnlyDictionary<string, XElement> byId)
    {
        var result = new Dictionary<(byte? Sid, byte Nrc), DiagnosticNrcDeclaration>();
        foreach (var element in document.Descendants().Where(e => e.Name.LocalName == "NRC"))
        {
            if (CddCatalogReader.LongAttr(element, "v") is not ({ } code and >= 0 and <= 0xFF)) continue;
            var sid = OwnerService(element, byId, out var unresolvedOwner);
            if (unresolvedOwner) continue; // inside a service whose SID is unknown: never promote it to a global declaration
            var name = element.Elements().FirstOrDefault(e => e.Name.LocalName == "NAME")?.Value.Trim() is { Length: > 0 } n ? n
                : element.Elements().FirstOrDefault(e => e.Name.LocalName == "QUAL")?.Value.Trim() is { Length: > 0 } q ? q
                : ((string?)element.Attribute("name"))?.Trim() ?? string.Empty;
            result.TryAdd((sid, (byte)code), new DiagnosticNrcDeclaration(sid, (byte)code, name));
        }
        return result.Values.OrderBy(d => d.ServiceId).ThenBy(d => d.Nrc).ToArray();
    }

    private static byte? OwnerService(XElement nrc, IReadOnlyDictionary<string, XElement> byId, out bool unresolved)
    {
        unresolved = false;
        foreach (var ancestor in nrc.Ancestors())
        {
            switch (ancestor.Name.LocalName)
            {
                case "SERVICE":
                    if (CddServiceStructureReader.Resolve(ancestor, byId) is { } s) return s.ServiceId;
                    unresolved = true;
                    return null;
                case "PROTOCOLSERVICE":
                    var sid = ancestor.Elements().FirstOrDefault(e => e.Name.LocalName == "REQ")?.Elements()
                        .Where(e => e.Name.LocalName == "CONSTCOMP" && string.Equals((string?)e.Attribute("spec"), "sid", StringComparison.OrdinalIgnoreCase))
                        .Select(e => CddCatalogReader.LongAttr(e, "v")).FirstOrDefault();
                    if (sid is >= 0 and <= 0xFF) return (byte)sid.Value;
                    unresolved = true;
                    return null;
            }
        }
        return null;
    }
}
