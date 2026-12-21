using System.Globalization;
using RbgCanInsight.DiagData;

namespace RbgCanInsight.Diagnostics;

/// <summary>One named value of a symbolically decoded diagnostic message (a DID field, a routine input/output
/// parameter, an IO-control state, a DTC).</summary>
public sealed record SymbolicParameter(string Path, string Name, string Raw, string Physical, string Unit, string Meaning)
{
    /// <summary>"Name = value unit" (or the raw bytes when no physical value exists).</summary>
    public string Text
    {
        get
        {
            var value = string.IsNullOrWhiteSpace(Physical) ? Raw : Physical;
            var unit = string.IsNullOrWhiteSpace(Unit) ? "" : " " + Unit;
            return $"{(string.IsNullOrWhiteSpace(Name) ? Path : Name)} = {value}{unit}";
        }
    }
}

/// <summary>A diagnostic message decoded with the catalog. <see cref="Line"/> is the single canonical one-line text
/// shared by the Conversations view, the Trace UDS column, reports and the AI export, so every surface shows the same
/// wording. Everything that the catalog cannot prove stays raw.</summary>
public sealed record SymbolicMessage(
    byte ServiceId,
    string Service,
    string Object,
    string Request,
    string Response,
    string Outcome,
    IReadOnlyList<SymbolicParameter> Parameters,
    IReadOnlyList<DecodedDtc> Dtcs,
    byte? Nrc,
    string NrcText)
{
    public string Line
    {
        get
        {
            var head = string.IsNullOrWhiteSpace(Request) ? Service : Request;
            var tail = string.IsNullOrWhiteSpace(Response) ? Outcome : Response;
            var parameters = Parameters.Count == 0 ? "" : " [" + string.Join("; ", Parameters.Select(p => p.Text)) + "]";
            return $"{head} → {tail}{parameters}";
        }
    }
}

/// <summary>One numeric sample of a DID field, ready to be plotted next to DBC signals.</summary>
public readonly record struct DidSeriesSample(long TimestampNanoseconds, double Value, int FrameIndex);

/// <summary>Numeric history of one DID field of one ECU.</summary>
public sealed record DidSeries(int Did, string Ecu, string Name, string Field, string Unit, IReadOnlyList<DidSeriesSample> Samples)
{
    /// <summary>Stable plot key distinguishing ECU, DID and field.</summary>
    public string Key => $"DID|{Ecu}|0x{Did:X4}|{Field}";
    public string DisplayName => string.IsNullOrWhiteSpace(Field) || Field == Name ? $"0x{Did:X4} {Name}".Trim() : $"0x{Did:X4} {Name}.{Field}";
}

/// <summary>
/// C5: the one decoder behind every symbolic rendering of diagnostic traffic. It builds on the service decoder
/// (DIDs, DTC names, sessions, NRCs) and adds what that decoder leaves as hex: routine input/output parameters,
/// written DID values and IO-control states, using the CDD/ODX field definitions.
/// </summary>
public static class DiagnosticSymbolicDecoder
{
    public static SymbolicMessage Decode(DiagnosticTransaction transaction, IReadOnlyList<DidCatalog> catalogs)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(catalogs);
        var d = transaction.Decoded;
        var ecu = transaction.Endpoint.Ecu;
        var parameters = d.Values.Select(v => new SymbolicParameter(v.Path, v.Name, v.Raw, v.Physical, v.Unit, v.Meaning)).ToList();
        var request = transaction.Request?.Payload ?? [];
        var response = transaction.Responses.LastOrDefault(r => r.Payload.Length > 0 && r.Payload[0] != 0x7F)?.Payload ?? [];
        var positive = transaction.Outcome == DiagnosticOutcome.Positive;

        switch (d.ServiceId)
        {
            case 0x2E when request.Length >= 4:
                AddDidRecord(parameters, request, 1, 3, catalogs, ecu, "write");
                break;
            case 0x2F when request.Length >= 4:
                AddIoControl(parameters, request, positive && response.Length > 0 && response[0] == 0x6F ? response : [], catalogs, ecu);
                break;
            case 0x31 when request.Length >= 4:
                {
                    var routine = UdsServiceDecoder.FindUniqueRoutine((request[2] << 8) | request[3], catalogs, ecu);
                    if (routine is not null)
                    {
                        if (request.Length > 4) AddFields(parameters, routine.InputFields, request[4..], "in");
                        if (positive && response.Length > 4 && response[0] == 0x71)
                            AddFields(parameters, routine.OutputFields, response[4..], "out");
                    }
                    break;
                }
        }

        return new SymbolicMessage(d.ServiceId, d.ServiceName, d.ObjectText, d.RequestSummary, d.ResponseSummary,
            transaction.Outcome.ToString(), parameters, d.Dtcs, d.NegativeResponseCode, d.NegativeResponseText);
    }

    /// <summary>The canonical one-line text of <paramref name="transaction"/>.</summary>
    public static string Line(DiagnosticTransaction transaction, IReadOnlyList<DidCatalog> catalogs) =>
        Decode(transaction, catalogs).Line;

    private static void AddDidRecord(List<SymbolicParameter> parameters, byte[] payload, int didOffset, int dataOffset,
        IReadOnlyList<DidCatalog> catalogs, string ecu, string prefix)
    {
        var did = (payload[didOffset] << 8) | payload[didOffset + 1];
        if (UdsServiceDecoder.FindUniqueDid(did, catalogs, ecu) is not { } definition || payload.Length <= dataOffset) return;
        var data = payload[dataOffset..];
        if (definition.Fields.Count > 0) AddFields(parameters, definition.Fields, data, prefix + ":" + definition.DidHex);
        else
        {
            var physical = UdsServiceDecoder.DecodePhysical(data, definition);
            parameters.Add(new SymbolicParameter($"{prefix}:{definition.DidHex}", definition.DisplayName,
                Convert.ToHexString(data), physical, definition.Unit, ""));
        }
    }

    private static void AddIoControl(List<SymbolicParameter> parameters, byte[] request, byte[] response,
        IReadOnlyList<DidCatalog> catalogs, string ecu)
    {
        var did = (request[1] << 8) | request[2];
        var control = request[3];
        var name = control switch
        {
            0x00 => "returnControlToECU", 0x01 => "resetToDefault", 0x02 => "freezeCurrentState",
            0x03 => "shortTermAdjustment", _ => $"controlParameter 0x{control:X2}"
        };
        parameters.Add(new SymbolicParameter($"io:0x{did:X4}", "Control", $"0x{control:X2}", name, "", ""));
        if (IoControlDecoding.Find(did, catalogs, ecu) is { } io)
        {
            foreach (var v in IoControlDecoding.DecodeRequest(io, control, request.AsSpan(4)))
                parameters.Add(new SymbolicParameter($"io:0x{did:X4}:{v.Role}:{v.Field.Name}", v.Field.DisplayName, v.Raw, v.Physical, v.Field.Unit, v.Meaning));
            if (response.Length > 4)
                foreach (var v in IoControlDecoding.DecodeResponse(io, response.AsSpan(4)))
                    parameters.Add(new SymbolicParameter($"io:0x{did:X4}:{v.Role}:{v.Field.Name}", v.Field.DisplayName, v.Raw, v.Physical, v.Field.Unit, v.Meaning));
            return;
        }
        if (control == 0x03 && request.Length > 4)
            AddDidRecord(parameters, [.. request[..3], .. request[4..]], 1, 3, catalogs, ecu, "io");
    }

    private static void AddFields(List<SymbolicParameter> parameters, IReadOnlyList<DiagnosticFieldDefinition> fields,
        byte[] data, string prefix)
    {
        foreach (var field in fields)
        {
            if (!UdsServiceDecoder.TryDecodeField(data, field, out var raw, out _, out var physical, out var meaning))
                continue;
            parameters.Add(new SymbolicParameter($"{prefix}:{field.Name}", field.DisplayName, raw, physical, field.Unit, meaning));
        }
    }

    /// <summary>Numeric DID values of all positive reads as per-field series (only values with a verified numeric
    /// conversion). Samples are ordered by time; series by ECU, DID and field. These can be plotted next to DBC
    /// signals; each sample cites the last frame of the response.</summary>
    public static IReadOnlyList<DidSeries> BuildDidSeries(IReadOnlyList<DiagnosticTransaction> transactions)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        var map = new Dictionary<(string Ecu, int Did, string Field), (string Name, string Unit, List<DidSeriesSample> Samples)>();
        foreach (var t in transactions.OrderBy(t => t.EndTimestampNanoseconds))
        {
            if (t.Outcome != DiagnosticOutcome.Positive || t.Decoded.ServiceId != 0x22 || t.FrameIndices.Count == 0) continue;
            foreach (var v in t.Decoded.Values)
            {
                if (v.Did is not { } did || v.NumericValue is not { } number || !double.IsFinite(number)) continue;
                var key = (t.Endpoint.Ecu, did, v.Path);
                if (!map.TryGetValue(key, out var entry)) map[key] = entry = (v.Name, v.Unit, []);
                entry.Samples.Add(new DidSeriesSample(t.EndTimestampNanoseconds, number, t.FrameIndices[^1]));
            }
        }
        return map.OrderBy(p => p.Key.Ecu, StringComparer.Ordinal).ThenBy(p => p.Key.Did).ThenBy(p => p.Key.Field, StringComparer.Ordinal)
            .Select(p => new DidSeries(p.Key.Did, p.Key.Ecu, p.Value.Name, p.Key.Field, p.Value.Unit, p.Value.Samples))
            .ToArray();
    }

}
