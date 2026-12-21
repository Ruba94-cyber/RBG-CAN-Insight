using System.Globalization;
using RbgCanInsight.DiagData;

namespace RbgCanInsight.Diagnostics;

/// <summary>Where a piece of interpretation text came from.</summary>
public static class CatalogSources
{
    public const string Cdd = "CDD";
    public const string Odx = "ODX";
    public const string Table = "DTC table";
    public const string Iso = "ISO";
    /// <summary>Nothing in the catalogs or the ISO tables explains the value.</summary>
    public const string None = "none";

    public static string Of(string sourcePath) => Path.GetExtension(sourcePath).ToLowerInvariant() switch
    {
        ".cdd" => Cdd,
        ".odx" or ".odx-d" or ".pdx" or ".xml" => Odx,
        ".csv" or ".tsv" or ".xlsx" => Table,
        _ => None
    };
}

/// <summary>Interpreted text with its provenance tag ("CDD", "ODX", "DTC table", "ISO" or "none").</summary>
public sealed record CatalogText(string Text, string Source, string SourceFile = "")
{
    public bool IsCatalog => Source is CatalogSources.Cdd or CatalogSources.Odx or CatalogSources.Table;
    public string Tagged => Text.Length == 0 ? string.Empty : $"{Text} [source: {Source}]";
}

/// <summary>One decoded field of a DID or DTC record with its provenance.</summary>
public sealed record CatalogDecodedValue(
    string Path, string Name, string Raw, string Physical, string Unit, string Meaning, double? Numeric, string Source);

/// <summary>
/// The single entry point for catalog-driven UDS interpretation: service names, DID and routine names with decoded
/// and scaled values, DTC texts with snapshot / extended data, per-service NRC meanings and session / security-level
/// names. Every answer carries a source tag; catalog text always wins over the ISO 14229 fallback, and an ECU that
/// is given never borrows another ECU's definition. Wraps the existing decoding code, adds no second decoder.
/// </summary>
public sealed class CatalogUdsInterpreter(IReadOnlyList<DidCatalog> catalogs)
{
    private readonly IReadOnlyList<DidCatalog> _catalogs = catalogs ?? throw new ArgumentNullException(nameof(catalogs));

    private static readonly IReadOnlyDictionary<byte, string> IsoServices = new Dictionary<byte, string>
    {
        [0x10] = "DiagnosticSessionControl", [0x11] = "ECUReset", [0x14] = "ClearDiagnosticInformation",
        [0x19] = "ReadDTCInformation", [0x22] = "ReadDataByIdentifier", [0x23] = "ReadMemoryByAddress",
        [0x24] = "ReadScalingDataByIdentifier", [0x27] = "SecurityAccess", [0x28] = "CommunicationControl",
        [0x29] = "Authentication", [0x2A] = "ReadDataByPeriodicIdentifier", [0x2C] = "DynamicallyDefineDataIdentifier",
        [0x2E] = "WriteDataByIdentifier", [0x2F] = "InputOutputControlByIdentifier", [0x31] = "RoutineControl",
        [0x34] = "RequestDownload", [0x35] = "RequestUpload", [0x36] = "TransferData", [0x37] = "RequestTransferExit",
        [0x38] = "RequestFileTransfer", [0x3D] = "WriteMemoryByAddress", [0x3E] = "TesterPresent",
        [0x83] = "AccessTimingParameter", [0x84] = "SecuredDataTransmission", [0x85] = "ControlDTCSetting",
        [0x86] = "ResponseOnEvent", [0x87] = "LinkControl"
    };

    private static readonly IReadOnlyDictionary<byte, string> IsoSessions = new Dictionary<byte, string>
    {
        [0x01] = "defaultSession", [0x02] = "programmingSession", [0x03] = "extendedDiagnosticSession",
        [0x04] = "safetySystemDiagnosticSession"
    };

    private IEnumerable<DidCatalog> For(string? ecu) => string.IsNullOrWhiteSpace(ecu)
        ? _catalogs : _catalogs.Where(c => string.Equals(c.Ecu, ecu, StringComparison.OrdinalIgnoreCase));

    private static CatalogText Pick(IEnumerable<(string Text, DidCatalog Catalog)> candidates)
    {
        var found = candidates.Where(c => !string.IsNullOrWhiteSpace(c.Text)).ToArray();
        // Conflicting texts of different catalogs are not resolved by load order.
        if (found.Select(c => c.Text.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1)
            return new CatalogText(string.Empty, CatalogSources.None);
        return new CatalogText(found[0].Text.Trim(), CatalogSources.Of(found[0].Catalog.SourcePath), found[0].Catalog.SourcePath);
    }

    // ------------------------------------------------------------------ services

    /// <summary>Catalog service name (long name preferred) or the ISO 14229 service name.</summary>
    public CatalogText ServiceName(byte serviceId, byte? subFunction = null, string? ecu = null)
    {
        var services = For(ecu).SelectMany(c => c.ServiceDefinitions.Select(s => (Service: s, Catalog: c)))
            .Where(x => x.Service.ServiceId == serviceId && x.Service.Source != DiagnosticServiceIdSource.NameHeuristic).ToArray();
        var exact = subFunction is { } sub ? services.Where(x => x.Service.SubFunction == sub).ToArray() : [];
        var chosen = exact.Length > 0 ? exact : services.Where(x => x.Service.SubFunction is null && x.Service.Identifier is null).ToArray();
        var named = Pick(chosen.Select(x => (x.Service.LongName.Length > 0 ? x.Service.LongName : x.Service.Name, x.Catalog)));
        if (named.IsCatalog) return named;
        return IsoServices.TryGetValue(serviceId, out var iso)
            ? new CatalogText(iso, CatalogSources.Iso)
            : new CatalogText($"service 0x{serviceId:X2}", CatalogSources.None);
    }

    // ----------------------------------------------------------------- DID / routine

    public CatalogText DidName(int did, string? ecu = null)
    {
        var definition = UdsServiceDecoder.FindUniqueDid(did, For(ecu).ToArray(), ecu);
        if (definition is null) return new CatalogText($"DID 0x{did:X4}", CatalogSources.None);
        var catalog = _catalogs.FirstOrDefault(c => c.Parameters.Contains(definition));
        return new CatalogText(definition.DisplayName, CatalogSources.Of(definition.SourceFile), definition.SourceFile) with
        {
            Source = catalog is null ? CatalogSources.Of(definition.SourceFile) : CatalogSources.Of(catalog.SourcePath)
        };
    }

    /// <summary>Decodes and scales the record of a DID read response (bytes after the DID). Structured ODX layouts
    /// (MUX, TABLE, repeated fields) are walked with <see cref="OdxStructuredDecoder"/>.</summary>
    public IReadOnlyList<CatalogDecodedValue> DecodeDid(int did, ReadOnlySpan<byte> record, string? ecu = null)
    {
        var definition = UdsServiceDecoder.FindUniqueDid(did, For(ecu).ToArray(), ecu);
        if (definition is null || definition.EngineeringIssues.Count > 0) return [];
        var source = CatalogSources.Of(definition.SourceFile);
        var values = new List<CatalogDecodedValue>();
        if (definition.Fields.Count > 0 && definition.Fields.All(f => f.BitOffset >= 0))
        {
            foreach (var field in definition.Fields)
                if (UdsServiceDecoder.TryDecodeField(record, field, out var raw, out var numeric, out var physical, out var meaning))
                    values.Add(new CatalogDecodedValue($"DID 0x{did:X4}/{field.Name}", field.DisplayName, raw, physical, field.Unit, meaning, numeric, source));
            return values;
        }
        if (definition.DynamicLayout is { } layout)
        {
            var result = OdxStructuredDecoder.Decode(layout, record);
            return result.Values.Select(v => new CatalogDecodedValue(
                $"DID 0x{did:X4}/{v.Path}", v.Name, v.Raw, v.Physical, v.Unit, v.Meaning, v.Numeric, source)).ToArray();
        }
        return values;
    }

    /// <summary>Decodes the record of a 0x2F request (<paramref name="isResponse"/> false: controlState and
    /// controlEnableMask after the control parameter) or of a positive response (controlStatus), using the catalog's IO
    /// definition of the DID. Empty when the catalog declares none.</summary>
    public IReadOnlyList<CatalogDecodedValue> DecodeIoControl(int did, byte controlParameter, ReadOnlySpan<byte> record, bool isResponse, string? ecu = null)
    {
        var io = IoControlDecoding.Find(did, For(ecu).ToArray(), ecu);
        if (io is null) return [];
        var source = CatalogSources.Of(io.SourceFile);
        var values = isResponse ? IoControlDecoding.DecodeResponse(io, record) : IoControlDecoding.DecodeRequest(io, controlParameter, record);
        return values.Select(v => new CatalogDecodedValue($"IO 0x{did:X4}/{v.Role}/{v.Field.Name}", v.Field.DisplayName,
            v.Raw, v.Physical, v.Field.Unit, v.Meaning, v.Numeric, source)).ToArray();
    }

    public CatalogText RoutineName(int id, string? ecu = null) =>
        Pick(For(ecu).SelectMany(c => c.RoutineDefinitions.Where(r => r.Identifier == id).Select(r => (r.DisplayName, c))))
            is { IsCatalog: true } found ? found : new CatalogText($"routine 0x{id:X4}", CatalogSources.None);

    // ------------------------------------------------------------------------ DTC

    public CatalogText DtcText(int code, string? ecu = null)
    {
        var dtc = UdsServiceDecoder.FindUniqueDtc(code, For(ecu).ToArray(), ecu);
        if (dtc is null) return new CatalogText($"DTC 0x{code:X6}", CatalogSources.None);
        return new CatalogText(dtc.DisplayName, CatalogSources.Of(dtc.SourceFile), dtc.SourceFile);
    }

    /// <summary>Decodes the data of one DTC snapshot / extended-data record with the layout declared for its record
    /// number. Falls back to the first declared layout of that kind only when the source declares no numbers.</summary>
    public IReadOnlyList<CatalogDecodedValue> DecodeDtcRecord(
        int code, DtcLayoutKind kind, int recordNumber, ReadOnlySpan<byte> data, string? ecu = null)
    {
        var dtc = UdsServiceDecoder.FindUniqueDtc(code, For(ecu).ToArray(), ecu);
        if (dtc is null) return [];
        // Only a declared record number matches a trace record number. Without any declared number a single layout
        // applies to every record; several undeclared layouts are positions, so none is chosen (stays raw).
        var layout = dtc.FindRecord(kind, recordNumber);
        var ofKind = dtc.Records.Where(r => r.Kind == kind).ToArray();
        var fields = layout?.Fields ?? (ofKind.Length == 0
            ? (kind == DtcLayoutKind.Snapshot ? dtc.SnapshotFields : dtc.ExtendedDataFields)
            : ofKind.Length == 1 && !ofKind[0].NumberDeclared ? ofKind[0].Fields : []);
        var source = CatalogSources.Of(dtc.SourceFile);
        var values = new List<CatalogDecodedValue>();
        foreach (var field in fields)
            if (field.BitOffset >= 0 && UdsServiceDecoder.TryDecodeField(data, field, out var raw, out var numeric, out var physical, out var meaning))
                values.Add(new CatalogDecodedValue($"DTC 0x{code:X6}/{kind} 0x{recordNumber:X2}/{field.Name}", field.DisplayName, raw, physical, field.Unit, meaning, numeric, source));
        return values;
    }

    // ------------------------------------------------------------------------- NRC

    /// <summary>NRC meaning for a service: the catalog's service-specific declaration, then a catalog global one,
    /// then the ISO 14229 name. The ISO name is always appended in the text of a catalog declaration.</summary>
    public CatalogText NrcMeaning(byte serviceId, byte nrc, string? ecu = null)
    {
        var declarations = For(ecu).SelectMany(c => c.DeclaredNegativeResponses.Select(d => (Declaration: d, Catalog: c)))
            .Where(x => x.Declaration.Nrc == nrc && x.Declaration.Name.Length > 0).ToArray();
        var specific = declarations.Where(x => x.Declaration.ServiceId == serviceId).ToArray();
        var chosen = specific.Length > 0 ? specific : declarations.Where(x => x.Declaration.ServiceId is null).ToArray();
        var named = Pick(chosen.Select(x => (x.Declaration.Name, x.Catalog)));
        var iso = UdsServiceDecoder.NrcName(nrc);
        return named.IsCatalog
            ? named with { Text = $"{named.Text} ({iso})" }
            : new CatalogText(iso, CatalogSources.Iso);
    }

    // ----------------------------------------------------------- session / security

    public CatalogText SessionName(byte session, string? ecu = null)
    {
        var named = Pick(For(ecu).SelectMany(c => c.SessionDefinitions.Where(s => s.Id == session).Select(s => (s.Name, c))));
        if (named.IsCatalog) return named;
        return IsoSessions.TryGetValue(session, out var iso)
            ? new CatalogText(iso, CatalogSources.Iso)
            : new CatalogText($"session 0x{session:X2}", CatalogSources.None);
    }

    /// <summary>Name of a security level given its request-seed (odd) or send-key (even) sub-function.</summary>
    public CatalogText SecurityLevelName(byte subFunction, string? ecu = null)
    {
        var seed = (byte)(subFunction % 2 == 1 ? subFunction : subFunction - 1);
        var named = Pick(For(ecu).SelectMany(c => c.SecurityLevelDefinitions.Where(l => l.RequestSeedSubFunction == seed).Select(l => (l.Name, c))));
        if (named.IsCatalog) return named;
        var level = (seed + 1) / 2;
        return new CatalogText($"security level {level.ToString(CultureInfo.InvariantCulture)} ({(subFunction % 2 == 1 ? "requestSeed" : "sendKey")} 0x{subFunction:X2})", CatalogSources.Iso);
    }

    /// <summary>Probable ECU jobs whose declared service sequence equals the observed one (observed evidence only).</summary>
    public IReadOnlyList<DiagnosticJobMatch> PossibleJobs(IReadOnlyList<(byte ServiceId, int? Identifier)> observed, string? ecu = null) =>
        For(ecu).SelectMany(c => DiagnosticJobMatcher.Match(c, observed)).ToArray();
}
