using System.Globalization;
using System.Xml.Linq;

namespace RbgCanInsight.DiagData;

/// <summary>
/// Resolves the coordinate system of CANdela template positions. A BITOFFSET declared inside a service
/// template counts from the first bit of the response PDU (the service id byte). A UDS data record starts
/// after the response header (SID plus identifier), so the record-relative offset is the declared offset
/// minus the header width. When the header width cannot be established the position stays unresolved and
/// the field is reported raw-only: a decode is never guessed.
/// </summary>
internal static class CddTemplateResolver
{
    /// <summary>Header width in bits of the positive response PDU for a service, or null when unknown.</summary>
    public static int? ResponseHeaderBits(
        XElement service, IReadOnlyDictionary<string, XElement> byId, byte sid)
    {
        // ISO 14229-1 fixes these layouts: 0x62/0x6E carry SID + 16-bit DID, 0x71 carries SID + sub-function
        // + 16-bit routine identifier.
        switch (sid)
        {
            case 0x22:
            case 0x2E:
                return 24;
            case 0x31:
                return 32;
        }

        var protocol = CddServiceStructureReader.FindProtocolService(service, byId);
        var response = protocol?.Elements().FirstOrDefault(e => e.Name.LocalName == "RES");
        if (response is null) return null;
        var bits = 0;
        foreach (var component in response.Elements().Where(e =>
                     e.Name.LocalName is "CONSTCOMP" or "STATICCOMP"))
        {
            if (!int.TryParse((string?)component.Attribute("bl"), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var length) || length <= 0)
                return null;
            bits += length;
        }
        return bits >= 8 ? bits : null;
    }

    /// <summary>Converts a PDU-relative template position to a data-record-relative one.
    /// Null when the header is unknown or the position points into the header itself.</summary>
    public static int? ToRecordOffset(long declaredPduBit, int? headerBits)
    {
        if (headerBits is not { } header) return null;
        var relative = declaredPduBit - header;
        return relative is >= 0 and <= int.MaxValue ? (int)relative : null;
    }

    /// <summary>Parses a decimal or 0x-prefixed numeric literal; null otherwise.</summary>
    public static long? ParseNumber(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out var hex) ? hex : null;
        return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value : null;
    }
}
