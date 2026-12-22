using RbgCanInsight.DiagData;

namespace RbgCanInsight.Diagnostics;

/// <summary>One decoded 0x2F field with its role (controlState, controlEnableMask or controlStatus).</summary>
public sealed record IoControlValue(string Role, DiagnosticFieldDefinition Field, string Raw, double? Numeric, string Physical, string Meaning);

/// <summary>Shared 0x2F (InputOutputControlByIdentifier) decoding against catalog <see cref="DiagnosticIoControl"/>
/// definitions, used by <see cref="DiagnosticSymbolicDecoder"/> and <see cref="CatalogUdsInterpreter"/>. Nothing is
/// decoded unless the catalog declares a layout for the DID; the control parameter byte is never interpreted here.</summary>
public static class IoControlDecoding
{
    /// <summary>Unique definition of the DID for the ECU (same ECU rules as DIDs: a given ECU is a constraint, equal
    /// duplicates collapse, conflicting duplicates yield null).</summary>
    public static DiagnosticIoControl? Find(int did, IReadOnlyList<DidCatalog> catalogs, string? ecu)
    {
        var matches = catalogs.SelectMany(c => c.IoControls).Where(i => i.Did == did &&
            (string.IsNullOrWhiteSpace(ecu) || string.Equals(i.Ecu, ecu, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (matches.Length == 0) return null;
        if (matches.Select(m => m.Ecu).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1) return null;
        var first = matches[0];
        return matches.All(m => Same(m, first)) ? first : null;
    }

    private static bool Same(DiagnosticIoControl a, DiagnosticIoControl b) =>
        a.ControlStateFields.Select(f => (f.Name, f.BitOffset, f.BitLength)).SequenceEqual(b.ControlStateFields.Select(f => (f.Name, f.BitOffset, f.BitLength))) &&
        a.EnableMaskFields.Select(f => (f.Name, f.BitOffset, f.BitLength)).SequenceEqual(b.EnableMaskFields.Select(f => (f.Name, f.BitOffset, f.BitLength)));

    /// <summary>Bytes needed by the enable-mask record (0 when none is declared).</summary>
    public static int MaskBytes(DiagnosticIoControl io) =>
        io.EnableMaskFields.Count == 0 ? 0
            : (io.EnableMaskFields.Where(f => f.BitOffset >= 0).Select(f => f.BitOffset + f.BitLength).DefaultIfEmpty(0).Max() + 7) / 8;

    /// <summary>Decodes the bytes after SID + DID + controlParameter of a request. controlState is only present for
    /// shortTermAdjustment (0x03); when the definition has an enable mask its bytes are taken from the end.</summary>
    public static IReadOnlyList<IoControlValue> DecodeRequest(DiagnosticIoControl io, byte controlParameter, ReadOnlySpan<byte> tail)
    {
        var result = new List<IoControlValue>();
        var maskBytes = MaskBytes(io);
        var withMask = maskBytes > 0 && tail.Length >= maskBytes && (controlParameter != 0x03 || tail.Length > maskBytes || io.ControlStateFields.Count == 0);
        var stateTail = withMask ? tail[..^maskBytes] : tail;
        if (controlParameter == 0x03) AddFields(result, "controlState", io.ControlStateFields, stateTail);
        if (withMask) AddFields(result, "controlEnableMask", io.EnableMaskFields, tail[^maskBytes..]);
        return result;
    }

    /// <summary>Decodes the controlStatusRecord of a positive response (bytes after SID + DID + controlParameter).</summary>
    public static IReadOnlyList<IoControlValue> DecodeResponse(DiagnosticIoControl io, ReadOnlySpan<byte> tail)
    {
        var result = new List<IoControlValue>();
        AddFields(result, "controlStatus", io.ControlStateFields, tail);
        return result;
    }

    private static void AddFields(List<IoControlValue> result, string role, IReadOnlyList<DiagnosticFieldDefinition> fields, ReadOnlySpan<byte> data)
    {
        foreach (var field in fields)
            if (UdsServiceDecoder.TryDecodeField(data, field, out var raw, out var numeric, out var physical, out var meaning))
                result.Add(new IoControlValue(role, field, raw, numeric, physical, meaning));
    }
}
