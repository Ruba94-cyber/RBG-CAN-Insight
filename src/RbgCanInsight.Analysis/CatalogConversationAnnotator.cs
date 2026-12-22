using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis;

/// <summary>
/// Adds the catalog-driven reading of the loaded CDD/ODX files (<see cref="CatalogUdsInterpreter"/>) to the unified
/// conversation list: service, DID and routine names with decoded values, DTC texts, the per-service NRC meaning,
/// session / security-level names and the ECU jobs whose declared service sequence was observed. Every item carries
/// a "[source: ...]" tag. Pure; conversations of other protocols and a list without catalogs pass through unchanged.
/// </summary>
public static class CatalogConversationAnnotator
{
    private const int MaxJobWindow = 8;
    private const int MaxDidsListed = 4;

    public static IReadOnlyList<DiagnosticConversation> Annotate(
        IReadOnlyList<DiagnosticConversation> conversations, IReadOnlyList<DidCatalog>? catalogs)
    {
        ArgumentNullException.ThrowIfNull(conversations);
        if (catalogs is null || catalogs.Count == 0 || conversations.Count == 0) return conversations;
        var interpreter = new CatalogUdsInterpreter(catalogs);
        var result = new DiagnosticConversation[conversations.Count];
        for (var i = 0; i < result.Length; i++)
        {
            var c = conversations[i];
            result[i] = c.Transaction is { } t ? Annotate(c, t, interpreter) : c;
        }
        AddJobs(result, catalogs, interpreter);
        return result;
    }

    /// <summary>The ECU name to scope catalog lookups with: only a catalog-confirmed endpoint constrains it.</summary>
    internal static string? ScopeEcu(DiagnosticTransaction t) =>
        t.Endpoint.Evidence == DiagnosticEvidence.Confirmed ? t.Endpoint.Ecu : null;

    private static DiagnosticConversation Annotate(DiagnosticConversation c, DiagnosticTransaction t, CatalogUdsInterpreter interpreter)
    {
        var parts = Describe(t, interpreter);
        if (parts.Count == 0) return c;
        return c with { CatalogText = Join(parts), CatalogSources = DistinctSources(parts) };
    }

    /// <summary>The tagged parts of one UDS transaction (empty when nothing is known).</summary>
    public static IReadOnlyList<CatalogText> Describe(DiagnosticTransaction t, CatalogUdsInterpreter interpreter)
    {
        var parts = new List<CatalogText>();
        var request = t.Request?.Payload ?? [];
        var response = t.Responses.LastOrDefault(r => r.Payload.Length > 0 && r.Payload[0] != 0x7F)?.Payload ??
                       t.Responses.LastOrDefault()?.Payload ?? [];
        var ecu = ScopeEcu(t);
        var sid = t.Decoded.ServiceId;
        byte? sub = request.Length > 1 && HasSubFunction(sid) ? (byte)(request[1] & 0x7F) : null;
        if (request.Length == 0 && response.Length > 1 && response[0] != 0x7F && HasSubFunction(sid))
            sub = (byte)(response[1] & 0x7F);

        var service = interpreter.ServiceName(sid, sub, ecu);
        parts.Add(service with { Text = $"service {service.Text}" });

        switch (sid)
        {
            case 0x10 when sub is { } session:
                parts.Add(Prefixed("session", interpreter.SessionName(session, ecu)));
                break;
            case 0x27 when sub is { } level:
                parts.Add(Prefixed("security", interpreter.SecurityLevelName(level, ecu)));
                break;
            case 0x22 or 0x2E or 0x2F or 0x24:
                AddDids(parts, sid, request, response, ecu, interpreter);
                break;
            case 0x31 when request.Length >= 4:
            {
                var id = (request[2] << 8) | request[3];
                var name = interpreter.RoutineName(id, ecu);
                if (name.IsCatalog) parts.Add(name with { Text = $"routine 0x{id:X4} {name.Text}" });
                break;
            }
        }

        foreach (var dtc in t.Decoded.Dtcs.Take(MaxDidsListed))
        {
            var text = interpreter.DtcText(dtc.Code, ecu);
            if (text.IsCatalog) parts.Add(text with { Text = $"DTC 0x{dtc.Code:X6} {text.Text}" });
        }

        if (t.Decoded.NegativeResponseCode is { } nrc)
        {
            var meaning = interpreter.NrcMeaning(sid, nrc, ecu);
            parts.Add(meaning with { Text = $"NRC 0x{nrc:X2} {meaning.Text}" });
        }
        return parts;
    }

    private static CatalogText Prefixed(string label, CatalogText text) =>
        text with { Text = $"{label} {text.Text}" };

    private static bool HasSubFunction(byte sid) =>
        sid is 0x10 or 0x11 or 0x27 or 0x28 or 0x29 or 0x31 or 0x3E or 0x83 or 0x85 or 0x86 or 0x87 or 0x19;

    private static void AddDids(List<CatalogText> parts, byte sid, byte[] request, byte[] response, string? ecu,
        CatalogUdsInterpreter interpreter)
    {
        var dids = new List<int>();
        if (sid == 0x22)
            for (var i = 1; i + 1 < request.Length && dids.Count < MaxDidsListed; i += 2)
                dids.Add((request[i] << 8) | request[i + 1]);
        else if (request.Length >= 3)
            dids.Add((request[1] << 8) | request[2]);
        foreach (var did in dids)
        {
            var name = interpreter.DidName(did, ecu);
            if (!name.IsCatalog) continue;
            parts.Add(name with { Text = $"DID 0x{did:X4} {name.Text}" });
        }
        // A single-DID positive read has an unambiguous record: decode and scale it.
        if (sid == 0x22 && dids.Count == 1 && response.Length > 3 && response[0] == 0x62 &&
            ((response[1] << 8) | response[2]) == dids[0])
        {
            var values = interpreter.DecodeDid(dids[0], response.AsSpan(3), ecu);
            foreach (var v in values.Take(8))
            {
                var shown = v.Meaning.Length > 0 ? v.Meaning : $"{v.Physical}{(v.Unit.Length > 0 ? " " + v.Unit : "")}".Trim();
                if (shown.Length == 0) shown = v.Raw;
                parts.Add(new CatalogText($"{v.Name} = {shown}", v.Source));
            }
        }
    }

    private static void AddJobs(DiagnosticConversation[] list, IReadOnlyList<DidCatalog> catalogs, CatalogUdsInterpreter interpreter)
    {
        var maxJob = catalogs.SelectMany(c => c.Jobs).Select(j => j.DiagCommNames.Count).DefaultIfEmpty(0).Max();
        if (maxJob < 2) return;
        var window = Math.Min(maxJob, MaxJobWindow);
        foreach (var group in Enumerable.Range(0, list.Length)
                     .Where(i => list[i].Transaction is not null && list[i].Protocol == RecognitionProtocol.Uds)
                     .GroupBy(i => list[i].Ecu))
        {
            var indices = group.ToArray();
            var found = new Dictionary<int, HashSet<string>>();
            for (var length = 2; length <= window; length++)
                for (var start = 0; start + length <= indices.Length; start++)
                {
                    var slice = indices.Skip(start).Take(length).ToArray();
                    var observed = slice.Select(i => Observation(list[i].Transaction!)).ToArray();
                    foreach (var match in interpreter.PossibleJobs(observed, ScopeEcu(list[slice[0]].Transaction!)))
                        foreach (var i in slice)
                        {
                            if (!found.TryGetValue(i, out var set)) found[i] = set = [];
                            set.Add(match.Job.DisplayName);
                        }
                }
            foreach (var (i, jobs) in found)
                list[i] = list[i] with { PossibleJobs = jobs.OrderBy(j => j, StringComparer.OrdinalIgnoreCase).ToArray() };
        }
    }

    private static (byte ServiceId, int? Identifier) Observation(DiagnosticTransaction t)
    {
        var p = t.Request?.Payload ?? [];
        var sid = t.Decoded.ServiceId;
        int? id = sid switch
        {
            0x22 or 0x2E or 0x2F when p.Length >= 3 => (p[1] << 8) | p[2],
            0x31 when p.Length >= 4 => (p[2] << 8) | p[3],
            _ => null
        };
        return (sid, id);
    }

    /// <summary>One line with every part, each carrying its source tag.</summary>
    public static string Join(IEnumerable<CatalogText> parts) =>
        string.Join(" \u00B7 ", parts.Where(p => p.Text.Length > 0).Select(p => p.Tagged));

    public static string DistinctSources(IEnumerable<CatalogText> parts) =>
        string.Join(", ", parts.Select(p => p.Source).Where(s => s != CatalogSources.None).Distinct());
}
