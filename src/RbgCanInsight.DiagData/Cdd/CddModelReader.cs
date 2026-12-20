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

    /// <summary>Snapshot and extended-data record layouts of one DTC element. Record contents are laid out
    /// from bit 0 of the record body; only the first record of each kind is kept.</summary>
    public static (IReadOnlyList<DiagnosticFieldDefinition> Snapshot, IReadOnlyList<DiagnosticFieldDefinition> Extended)
        ReadDtcRecords(XElement dtc, IReadOnlyDictionary<string, XElement> byId)
    {
        IReadOnlyList<DiagnosticFieldDefinition> Read(params string[] names)
        {
            var record = dtc.Elements().FirstOrDefault(e => names.Contains(e.Name.LocalName));
            return record is null ? [] : CddRecordReader.Read([record], byId, 0).Fields;
        }
        return (Read("SNAPSHOT", "SNAPSHOTREC", "FREEZEFRAME"), Read("EXTDATA", "EXTENDEDDATA", "EXTDATAREC"));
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

    private enum Dir { Unspecified, In, Out }

    private static Dir Direction(XElement container) =>
        ((string?)container.Attribute("dir"))?.Trim().ToLowerInvariant() switch
        {
            "in" or "req" or "request" => Dir.In,
            "out" or "res" or "response" => Dir.Out,
            _ => Dir.Unspecified
        };
}
