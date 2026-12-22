using System.Xml.Linq;

namespace RbgCanInsight.DiagData;

/// <summary>
/// The structural part of the CDD model that goes beyond DID identity: decoded data-record layouts for
/// DIDs, routine input/output parameters, DTC snapshot / extended data records and the sessions and
/// security levels derived from the declared services. All results come from explicit source structure;
/// whatever cannot be resolved is left raw-only with the reason reported as an issue string.
/// </summary>
internal static class CddModelReader
{
    private static readonly HashSet<string> NonDataChildren =
        new(StringComparer.Ordinal) { "NAME", "DESC", "QUAL", "SPECDATAOBJ" };

    private static readonly byte[] IdentifierReadServices = [0x22, 0x21, 0x1A];

    /// <summary>The decoded record layout of a DID DIAGINST (a lone scalar included, so it decodes through the
    /// same verified field path), or null when the instance carries no data objects.</summary>
    public static CddRecordLayout? ReadDidRecord(
        XElement instance, IReadOnlyDictionary<string, XElement> byId)
    {
        var containers = instance.Elements().Where(e => e.Name.LocalName == "SIMPLECOMPCONT" &&
            Direction(e) is not (Dir.In)).ToArray();
        var objects = containers.SelectMany(c => c.Elements())
            .Where(e => !NonDataChildren.Contains(e.Name.LocalName)).ToArray();
        if (objects.Length == 0) return null;

        int? header = null;
        foreach (var service in instance.Elements().Where(e => e.Name.LocalName == "SERVICE"))
        {
            var structural = CddServiceStructureReader.Resolve(service, byId);
            if (structural is { } s && Array.IndexOf(IdentifierReadServices, s.ServiceId) >= 0)
            {
                header = CddTemplateResolver.ResponseHeaderBits(service, byId, s.ServiceId);
                break;
            }
        }
        var layout = CddRecordReader.Read(containers, byId, header);
        return layout.IsEmpty ? null : layout;
    }

    /// <summary>Adds input/output parameters to routines whose DIAGINST declares directional containers
    /// (dir="in" / dir="out"). The header of a RoutineControl PDU is SID + sub-function + routine id.</summary>
    public static Dictionary<int, DiagnosticRoutine> AttachRoutineParameters(
        XDocument document, IReadOnlyDictionary<string, XElement> byId,
        Dictionary<int, DiagnosticRoutine> routines)
    {
        foreach (var instance in document.Descendants().Where(e => e.Name.LocalName == "DIAGINST"))
        {
            var value = instance.Elements().FirstOrDefault(e => e.Name.LocalName == "STATICVALUE");
            var id = value is null ? null : CddCatalogReader.LongAttr(value, "v");
            if (id is not (>= 0 and <= 0xFFFF) || !routines.TryGetValue((int)id.Value, out var routine)) continue;
            var isRoutine = instance.Elements().Where(e => e.Name.LocalName == "SERVICE").Any(service =>
                CddServiceStructureReader.Resolve(service, byId) is { ServiceId: 0x31 });
            if (!isRoutine) continue;

            var containers = instance.Elements().Where(e => e.Name.LocalName == "SIMPLECOMPCONT").ToArray();
            var input = CddRecordReader.Read(containers.Where(c => Direction(c) == Dir.In), byId, 32);
            var output = CddRecordReader.Read(containers.Where(c => Direction(c) == Dir.Out), byId, 32);
            if (input.IsEmpty && output.IsEmpty) continue;
            routines[routine.Identifier] = routine with
            {
                InputDefinitions = input.Fields,
                OutputDefinitions = output.Fields
            };
        }
        return routines;
    }

    /// <summary>InputOutputControlByIdentifier (0x2F) layouts: a DIAGINST with an id (STATICVALUE) whose SERVICE
    /// resolves structurally to SID 0x2F. Containers dir="in" give controlState (also the controlStatus layout),
    /// dir="mask" the controlEnableMask; dir="out" is used for the state only when no "in" container exists. Record
    /// offsets start at bit 0 of their own record (header = SID + DID + controlParameter = 32 bits).</summary>
    public static IReadOnlyList<DiagnosticIoControl> ReadIoControls(
        XDocument document, IReadOnlyDictionary<string, XElement> byId, string ecu, string sourceFile, List<string> issues)
    {
        var result = new Dictionary<int, DiagnosticIoControl>();
        foreach (var instance in document.Descendants().Where(e => e.Name.LocalName == "DIAGINST"))
        {
            var value = instance.Elements().FirstOrDefault(e => e.Name.LocalName == "STATICVALUE");
            var id = value is null ? null : CddCatalogReader.LongAttr(value, "v");
            if (id is not (>= 0 and <= 0xFFFF)) continue;
            var isIo = instance.Elements().Where(e => e.Name.LocalName == "SERVICE").Any(service =>
                CddServiceStructureReader.Resolve(service, byId) is { ServiceId: 0x2F });
            if (!isIo) continue;
            var containers = instance.Elements().Where(e => e.Name.LocalName == "SIMPLECOMPCONT").ToArray();
            var inContainers = containers.Where(c => Direction(c) == Dir.In).ToArray();
            var state = CddRecordReader.Read(inContainers.Length > 0 ? inContainers : containers.Where(c => Direction(c) == Dir.Out), byId, 32);
            var mask = CddRecordReader.Read(containers.Where(c => Direction(c) == Dir.Mask), byId, 32);
            issues.AddRange(state.Issues);
            issues.AddRange(mask.Issues);
            var name = instance.Elements().FirstOrDefault(e => e.Name.LocalName == "QUAL")?.Value.Trim() ?? string.Empty;
            result.TryAdd((int)id.Value, new DiagnosticIoControl((int)id.Value, name, ecu, sourceFile, state.Fields, mask.Fields));
        }
        return result.Values.OrderBy(i => i.Did).ToArray();
    }

    private static readonly string[] SnapshotNames = ["SNAPSHOT", "SNAPSHOTREC", "FREEZEFRAME"];
    private static readonly string[] ExtendedNames = ["EXTDATA", "EXTENDEDDATA", "EXTDATAREC"];
    private static readonly string[] RecordNumberAttributes = ["rn", "recno", "recnum", "recordnumber", "number", "no"];

    /// <summary>Snapshot and extended-data record layouts of one DTC element. Record contents are laid out
    /// from bit 0 of the record body; the tuple keeps the first record of each kind (older callers), see
    /// <see cref="ReadAllDtcRecords"/> for every record.</summary>
    public static (IReadOnlyList<DiagnosticFieldDefinition> Snapshot, IReadOnlyList<DiagnosticFieldDefinition> Extended)
        ReadDtcRecords(XElement dtc, IReadOnlyDictionary<string, XElement> byId)
    {
        IReadOnlyList<DiagnosticFieldDefinition> Read(params string[] names)
        {
            var record = dtc.Elements().FirstOrDefault(e => names.Contains(e.Name.LocalName));
            return record is null ? [] : CddRecordReader.Read([record], byId, 0).Fields;
        }
        return (Read(SnapshotNames), Read(ExtendedNames));
    }

    /// <summary>All snapshot and extended-data records of one DTC, in document order, each with its record
    /// number (declared, else the ordinal per kind). A repeated record number keeps the first and reports
    /// the duplicate.</summary>
    public static (IReadOnlyList<DiagnosticDtcRecord> Records, IReadOnlyList<string> Issues)
        ReadAllDtcRecords(XElement dtc, IReadOnlyDictionary<string, XElement> byId)
    {
        var records = new List<DiagnosticDtcRecord>();
        var issues = new List<string>();
        void Collect(DtcLayoutKind kind, string[] names)
        {
            var ordinal = 0;
            foreach (var element in dtc.Elements().Where(e => names.Contains(e.Name.LocalName)))
            {
                ordinal++;
                var layout = CddRecordReader.Read([element], byId, 0);
                issues.AddRange(layout.Issues);
                if (layout.IsEmpty) continue;
                var declared = DeclaredRecordNumber(element);
                var number = declared ?? ordinal;
                if (records.Any(r => r.Kind == kind && r.RecordNumber == number))
                {
                    issues.Add($"Duplicate {kind.ToString().ToLowerInvariant()} record number 0x{number:X2}; the first layout is kept.");
                    continue;
                }
                records.Add(new DiagnosticDtcRecord(kind, number, declared is not null, layout.Fields));
            }
        }
        Collect(DtcLayoutKind.Snapshot, SnapshotNames);
        Collect(DtcLayoutKind.Extended, ExtendedNames);
        return (records, issues.Distinct(StringComparer.Ordinal).ToArray());
    }

    private static int? DeclaredRecordNumber(XElement element)
    {
        foreach (var attribute in element.Attributes())
        {
            if (!RecordNumberAttributes.Contains(attribute.Name.LocalName, StringComparer.OrdinalIgnoreCase)) continue;
            var number = CddTemplateResolver.ParseNumber((string?)attribute);
            if (number is >= 0 and <= 0xFF) return (int)number.Value;
        }
        return null;
    }

    public static (string Severity, int? StatusMask) ReadDtcAttributes(XElement dtc)
    {
        var severity = ((string?)dtc.Attribute("sev")) ??
            dtc.Elements().FirstOrDefault(e => e.Name.LocalName == "SEVERITY")?.Value ?? string.Empty;
        var maskText = ((string?)dtc.Attribute("mask")) ??
            (string?)dtc.Elements().FirstOrDefault(e => e.Name.LocalName == "STATUSMASK")?.Attribute("v");
        var mask = CddTemplateResolver.ParseNumber(maskText);
        return (severity.Trim(), mask is >= 0 and <= 0xFF ? (int)mask.Value : null);
    }

    public static IReadOnlyList<DiagnosticSessionDefinition> DeriveSessions(
        IReadOnlyList<DiagnosticServiceDefinition> services) =>
        services.Where(s => s is { ServiceId: 0x10, SubFunction: not null })
            .GroupBy(s => s.SubFunction!.Value)
            .Select(g => g.First())
            .OrderBy(s => s.SubFunction)
            .Select(s => new DiagnosticSessionDefinition(s.SubFunction!.Value, s.Name, s.Ecu, s.SourceFile))
            .ToArray();

    public static IReadOnlyList<DiagnosticSecurityLevelDefinition> DeriveSecurityLevels(
        IReadOnlyList<DiagnosticServiceDefinition> services)
    {
        var subs = services.Where(s => s is { ServiceId: 0x27, SubFunction: not null }).ToArray();
        var requests = subs.Where(s => s.SubFunction!.Value % 2 == 1)
            .GroupBy(s => s.SubFunction!.Value).Select(g => g.First()).OrderBy(s => s.SubFunction);
        var sendKeys = subs.Where(s => s.SubFunction!.Value % 2 == 0).Select(s => s.SubFunction!.Value).ToHashSet();
        return requests.Select(s =>
        {
            var key = (byte)(s.SubFunction!.Value + 1);
            return new DiagnosticSecurityLevelDefinition(
                s.SubFunction!.Value, sendKeys.Contains(key) ? key : null, s.Name, s.Ecu, s.SourceFile);
        }).ToArray();
    }

    private enum Dir { Unspecified, In, Out, Mask }

    private static Dir Direction(XElement container) =>
        ((string?)container.Attribute("dir"))?.Trim().ToLowerInvariant() switch
        {
            "in" or "req" or "request" => Dir.In,
            "out" or "res" or "response" => Dir.Out,
            "mask" or "enablemask" => Dir.Mask,
            _ => Dir.Unspecified
        };
}
