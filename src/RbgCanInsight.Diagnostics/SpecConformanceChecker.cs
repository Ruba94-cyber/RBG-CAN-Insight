using System.Globalization;
using System.Text;
using RbgCanInsight.DiagData;

namespace RbgCanInsight.Diagnostics;

/// <summary>Documented spec-conformance rule. IDs are stable (SPC-0xx) so reports and CI can reference them.</summary>
public sealed record SpecConformanceRule(
    string Id, string Title, DiagnosticTimingSeverity DefaultSeverity, string Description);

/// <summary>One aggregated spec-versus-trace observation. Identical observations (same rule, ECU, identifier and
/// detail) are merged: <see cref="Count"/> says how often, <see cref="FrameIndices"/> proves the first ones.</summary>
public sealed record SpecConformanceFinding(
    SpecConformanceRule Rule,
    DiagnosticTimingSeverity Severity,
    string Ecu,
    string Identifier,
    string Message,
    long TimestampNanoseconds,
    int Count,
    IReadOnlyList<int> FrameIndices,
    int TransactionSequence,
    string Caveat)
{
    public string RuleId => Rule.Id;
}

/// <summary>Per-ECU roll-up of a conformance run.</summary>
public sealed record SpecConformanceEcuSummary(
    string Ecu, int Transactions, int Findings, int Occurrences, int Errors, int Warnings, int Infos,
    string Variant);

public sealed record SpecConformanceReport(
    IReadOnlyList<SpecConformanceFinding> Findings,
    IReadOnlyList<SpecConformanceEcuSummary> Ecus,
    IReadOnlyList<string> NotEvaluated,
    int TransactionsAnalyzed,
    int TransactionsEvaluated,
    string Limitations)
{
    public static string Csv(string? value)
    {
        var text = value ?? "";
        // Neutralise spreadsheet formula injection and quote when needed.
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@') text = "'" + text;
        return text.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
    }

    /// <summary>One row per finding.</summary>
    public string ToCsv()
    {
        var sb = new StringBuilder("rule,severity,ecu,identifier,count,time_ms,message,frames,caveat\n");
        foreach (var f in Findings)
            sb.Append(string.Join(',', Csv(f.RuleId), f.Severity.ToString(), Csv(f.Ecu), Csv(f.Identifier),
                f.Count.ToString(CultureInfo.InvariantCulture),
                (f.TimestampNanoseconds / 1e6).ToString("F3", CultureInfo.InvariantCulture), Csv(f.Message),
                Csv(string.Join(' ', f.FrameIndices)), Csv(f.Caveat))).Append('\n');
        return sb.ToString();
    }

    /// <summary>One row per ECU.</summary>
    public string ToSummaryCsv()
    {
        var sb = new StringBuilder("ecu,transactions,findings,occurrences,errors,warnings,infos,variant\n");
        foreach (var e in Ecus)
            sb.Append(string.Join(',', Csv(e.Ecu), e.Transactions.ToString(CultureInfo.InvariantCulture),
                e.Findings.ToString(CultureInfo.InvariantCulture), e.Occurrences.ToString(CultureInfo.InvariantCulture),
                e.Errors.ToString(CultureInfo.InvariantCulture), e.Warnings.ToString(CultureInfo.InvariantCulture),
                e.Infos.ToString(CultureInfo.InvariantCulture), Csv(e.Variant))).Append('\n');
        return sb.ToString();
    }
}

/// <summary>
/// Spec-vs-trace conformance (C4): every observed request/response is judged against the loaded CDD/ODX model.
/// Only what both the catalog and the recorded bytes show is reported; whatever cannot be evaluated (no matching
/// catalog, unparseable prerequisite, unknown layout, unknown state) is listed in
/// <see cref="SpecConformanceReport.NotEvaluated"/> and never guessed. The active ECU variant is selected from the
/// identification DIDs read in the trace (<see cref="VariantResolver"/>); when it cannot be selected every variant
/// of the ECU stays in force and a SPC-011 note says so.
/// </summary>
public static class SpecConformanceChecker
{
    private const int MaxFramesPerFinding = 20;

    /// <summary>Upper bound of distinct findings; a trace with a different out-of-range value in every record would
    /// otherwise keep one finding per record in memory.</summary>
    internal const int MaxDistinctFindings = 5000;

    public static readonly SpecConformanceRule UndefinedService = new("SPC-001", "Service not defined in the specification",
        DiagnosticTimingSeverity.Warning, "A request used a service the active catalog does not define.");
    public static readonly SpecConformanceRule UndefinedDid = new("SPC-002", "DID not defined in the specification",
        DiagnosticTimingSeverity.Warning, "A DID was read, written or controlled that the active catalog does not define.");
    public static readonly SpecConformanceRule UndefinedRoutine = new("SPC-003", "Routine not defined in the specification",
        DiagnosticTimingSeverity.Warning, "A routine identifier was used that the active catalog does not define.");
    public static readonly SpecConformanceRule SessionPrecondition = new("SPC-004", "Session precondition not met",
        DiagnosticTimingSeverity.Warning, "The recorded session differs from the session the catalog requires for the service.");
    public static readonly SpecConformanceRule SecurityPrecondition = new("SPC-005", "Security precondition not met",
        DiagnosticTimingSeverity.Warning, "The recorded security level differs from the level the catalog requires for the service.");
    public static readonly SpecConformanceRule LengthMismatch = new("SPC-006", "Data length differs from the record layout",
        DiagnosticTimingSeverity.Warning, "A DID payload is shorter or longer than its declared record layout.");
    public static readonly SpecConformanceRule ValueOutOfSpec = new("SPC-007", "Value outside the specified range",
        DiagnosticTimingSeverity.Warning, "A decoded field value lies outside its declared limits or enumeration.");
    public static readonly SpecConformanceRule NrcNotDeclared = new("SPC-008", "NRC not declared by the specification",
        DiagnosticTimingSeverity.Information, "A negative response code is not among the codes the catalog declares for the service.");
    public static readonly SpecConformanceRule TimingExceeded = new("SPC-009", "Response timing exceeds the specified P2/P2*",
        DiagnosticTimingSeverity.Warning, "A response arrived later than the P2 / P2* limit declared by the catalog.");
    public static readonly SpecConformanceRule VariantUnresolved = new("SPC-011", "ECU variant not resolved",
        DiagnosticTimingSeverity.Information, "Several catalog variants apply and the identification DIDs in the trace do not select one.");

    public static readonly IReadOnlyList<SpecConformanceRule> Rules =
    [
        UndefinedService, UndefinedDid, UndefinedRoutine, SessionPrecondition, SecurityPrecondition,
        LengthMismatch, ValueOutOfSpec, NrcNotDeclared, TimingExceeded, VariantUnresolved
    ];

    public const string StandardLimitations =
        "Observed bytes are compared with the loaded catalogs only; a finding means trace and specification differ, " +
        "not which of the two is wrong (catalogs can be partial or describe another variant). Session/security state " +
        "is reconstructed from positive responses in this capture; limits whose unit or source is not declared are " +
        "not evaluated, and NRC declarations are checked only when a catalog carries them.";

    private static readonly HashSet<byte> StateRefusals = [0x22, 0x33, 0x7E, 0x7F, 0x24];

    private sealed class Aggregate
    {
        public required SpecConformanceRule Rule;
        public required DiagnosticTimingSeverity Severity;
        public required string Ecu;
        public required string Identifier;
        public required string Message;
        public required string Caveat;
        public long Time;
        public int Sequence;
        public int Count;
        public List<int> Frames = [];
    }

    private sealed record DidSegment(int Did, byte[] Data, DidParameter? Definition, int? ExpectedBytes, bool Truncated);

    public static SpecConformanceReport Check(
        IReadOnlyList<DiagnosticTransaction> transactions,
        IReadOnlyList<DidCatalog> catalogs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        ArgumentNullException.ThrowIfNull(catalogs);
        var aggregates = new Dictionary<(string, string, string, string), Aggregate>();
        var notEvaluated = new SortedSet<string>(StringComparer.Ordinal);
        var perEcuTransactions = new Dictionary<string, int>(StringComparer.Ordinal);
        var perEcuVariant = new Dictionary<string, string>(StringComparer.Ordinal);
        var tracker = DiagnosticSessionStateTracker.Reconstruct(transactions);
        var effectiveCache = new Dictionary<(string, uint, bool), (IReadOnlyList<DidCatalog> Catalogs, string Variant)>();
        var evaluated = 0;

        void Add(SpecConformanceRule rule, DiagnosticTransaction t, string identifier, string detail,
            string message, string caveat = "", DiagnosticTimingSeverity? severity = null)
        {
            var key = (rule.Id, t.Endpoint.Ecu, identifier, detail);
            if (!aggregates.TryGetValue(key, out var agg))
            {
                if (aggregates.Count >= MaxDistinctFindings)
                {
                    notEvaluated.Add($"More than {MaxDistinctFindings} distinct findings; further distinct findings are not listed.");
                    return;
                }
                aggregates[key] = agg = new Aggregate
                {
                    Rule = rule, Severity = severity ?? rule.DefaultSeverity, Ecu = t.Endpoint.Ecu,
                    Identifier = identifier, Message = message, Caveat = caveat,
                    Time = t.StartTimestampNanoseconds, Sequence = t.Sequence
                };
            }
            agg.Count++;
            if (agg.Frames.Count < MaxFramesPerFinding)
                foreach (var frame in t.FrameIndices.Where(f => !agg.Frames.Contains(f)))
                {
                    if (agg.Frames.Count >= MaxFramesPerFinding) break;
                    agg.Frames.Add(frame);
                }
        }

        foreach (var t in transactions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (t.Request is not { Payload.Length: > 0 } request) continue;
            if (IsFunctional(request)) continue;
            var ecu = t.Endpoint.Ecu;
            perEcuTransactions[ecu] = perEcuTransactions.GetValueOrDefault(ecu) + 1;

            var applicable = Applicable(catalogs, t, request);
            if (applicable.Count == 0)
            {
                notEvaluated.Add($"{ecu}: no loaded catalog is attributable to this ECU.");
                continue;
            }
            var cacheKey = (ecu, request.Identifier, request.IsExtended);
            if (!effectiveCache.TryGetValue(cacheKey, out var effective))
            {
                effective = ResolveEffective(applicable, transactions, ecu, request, catalogs);
                effectiveCache[cacheKey] = effective;
                perEcuVariant[ecu] = effective.Variant;
                if (effective.Variant.StartsWith("unresolved", StringComparison.Ordinal))
                    AddNote(aggregates, ecu, effective.Variant, t);
            }
            var cats = effective.Catalogs;
            evaluated++;
            var req = request.Payload;
            var sid = req[0];

            CheckDefinitions(t, req, sid, cats, Add);
            CheckPreconditions(t, req, sid, cats, tracker, Add, notEvaluated);
            CheckLayoutAndValues(t, req, sid, cats, Add, notEvaluated);
            CheckNrcs(t, sid, cats, Add);
            CheckTiming(t, request, cats, Add);
        }

        var findings = aggregates.Values
            .OrderBy(a => a.Time).ThenBy(a => a.Rule.Id, StringComparer.Ordinal)
            .ThenBy(a => a.Ecu, StringComparer.Ordinal).ThenBy(a => a.Identifier, StringComparer.Ordinal)
            .Select(a => new SpecConformanceFinding(a.Rule, a.Severity, a.Ecu, a.Identifier, a.Message, a.Time,
                a.Count, a.Frames.OrderBy(f => f).ToArray(), a.Sequence, a.Caveat))
            .ToArray();
        var ecus = perEcuTransactions.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p =>
            {
                var own = findings.Where(f => f.Ecu == p.Key).ToArray();
                return new SpecConformanceEcuSummary(p.Key, p.Value, own.Length, own.Sum(f => f.Count),
                    own.Count(f => f.Severity == DiagnosticTimingSeverity.Error),
                    own.Count(f => f.Severity == DiagnosticTimingSeverity.Warning),
                    own.Count(f => f.Severity == DiagnosticTimingSeverity.Information),
                    perEcuVariant.GetValueOrDefault(p.Key, ""));
            }).ToArray();
        return new SpecConformanceReport(findings, ecus, [.. notEvaluated], transactions.Count, evaluated,
            StandardLimitations);
    }

    private static void AddNote(Dictionary<(string, string, string, string), Aggregate> aggregates, string ecu,
        string variant, DiagnosticTransaction t)
    {
        aggregates[(VariantUnresolved.Id, ecu, "variant", variant)] = new Aggregate
        {
            Rule = VariantUnresolved, Severity = VariantUnresolved.DefaultSeverity, Ecu = ecu, Identifier = "variant",
            Message = variant, Caveat = "Findings are evaluated against all candidate variants together.",
            Time = t.StartTimestampNanoseconds, Sequence = t.Sequence, Count = 1, Frames = [.. t.FrameIndices.Take(MaxFramesPerFinding)]
        };
    }

    private static bool IsFunctional(IsoTpMessage request) =>
        request.IsExtended ? DiagnosticIdClassifier.IsFunctional29Bit(request.Identifier) : request.Identifier == 0x7DF;

    /// <summary>Catalogs tied to the ECU of the transaction by connection identifiers or ECU name; catalogs without
    /// any connection are unattributed and apply to everything when nothing is tied.</summary>
    private static IReadOnlyList<DidCatalog> Applicable(
        IReadOnlyList<DidCatalog> catalogs, DiagnosticTransaction t, IsoTpMessage request)
    {
        var matched = catalogs.Where(c =>
            c.ConnectionDefinitions.Any(cn => cn.RequestIdentifier == request.Identifier &&
                                              cn.IsExtendedIdentifier == request.IsExtended) ||
            (c.Ecu.Length > 0 && string.Equals(c.Ecu, t.Endpoint.Ecu, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (matched.Length > 0) return matched;
        return catalogs.Where(c => c.ConnectionDefinitions.Count == 0).ToArray();
    }

    // ------------------------------------------------------------------------------------------ variants

    private static (IReadOnlyList<DidCatalog>, string) ResolveEffective(
        IReadOnlyList<DidCatalog> applicable, IReadOnlyList<DiagnosticTransaction> transactions, string ecu,
        IsoTpMessage request, IReadOnlyList<DidCatalog> all)
    {
        var withPatterns = applicable.Where(c => c.VariantMatches.Count > 0).ToArray();
        if (withPatterns.Length == 0) return (applicable, "");
        var observed = ObservedIdentification(transactions, ecu, applicable);
        var resolution = VariantResolver.Resolve(withPatterns, observed);
        var patternless = applicable.Where(c => c.VariantMatches.Count == 0).ToArray();
        if (resolution is { Status: VariantResolutionStatus.Resolved, Selected: { } selected })
            return ([.. patternless, selected], selected.Ecu.Length > 0 ? selected.Ecu : selected.Name);
        return (applicable, $"unresolved: {resolution.Explanation}");
    }

    /// <summary>Identification values read in the trace by one ECU: data bytes following the DID in positive 0x62
    /// responses (single-DID reads, or multi-DID reads whose preceding lengths are declared).</summary>
    public static IReadOnlyList<ObservedDidData> ObservedIdentification(
        IReadOnlyList<DiagnosticTransaction> transactions, string ecu, IReadOnlyList<DidCatalog> catalogs)
    {
        var result = new List<ObservedDidData>();
        foreach (var t in transactions.OrderBy(t => t.StartTimestampNanoseconds))
        {
            if (!string.Equals(t.Endpoint.Ecu, ecu, StringComparison.Ordinal)) continue;
            if (t.Outcome != DiagnosticOutcome.Positive || t.Request is null) continue;
            var response = t.Responses.LastOrDefault(r => r.Payload.Length > 0 && r.Payload[0] == 0x62);
            if (response is null || t.Request.Payload.Length < 3 || t.Request.Payload[0] != 0x22) continue;
            foreach (var segment in Segment(response.Payload, t.Request.Payload, catalogs))
                if (!segment.Truncated && segment.Data.Length > 0 && (segment.ExpectedBytes is not null ||
                    (t.Request.Payload.Length - 1) / 2 == 1))
                    result.Add(new ObservedDidData(segment.Did, segment.Data));
        }
        return result;
    }

    // ------------------------------------------------------------------------------------------ definitions

    private static IEnumerable<int> RequestedDids(byte sid, byte[] req)
    {
        if (sid == 0x22)
            for (var o = 1; o + 1 < req.Length; o += 2) yield return (req[o] << 8) | req[o + 1];
        else if (sid is 0x2E or 0x2F && req.Length >= 3) yield return (req[1] << 8) | req[2];
    }

    private static HashSet<byte> DeclaredServices(IReadOnlyList<DidCatalog> cats)
    {
        var set = new HashSet<byte> { 0x3E };
        foreach (var c in cats)
        {
            foreach (var s in c.ServiceDefinitions) set.Add(s.ServiceId);
            if (c.Parameters.Count > 0) { set.Add(0x22); set.Add(0x2E); }
            if (c.RoutineDefinitions.Count > 0) set.Add(0x31);
            if (c.DtcDefinitions.Count > 0) { set.Add(0x19); set.Add(0x14); }
            if (c.SessionDefinitions.Count > 0) set.Add(0x10);
            if (c.SecurityLevelDefinitions.Count > 0) set.Add(0x27);
        }
        return set;
    }

    private static void CheckDefinitions(DiagnosticTransaction t, byte[] req, byte sid,
        IReadOnlyList<DidCatalog> cats, Action<SpecConformanceRule, DiagnosticTransaction, string, string, string, string, DiagnosticTimingSeverity?> add)
    {
        var variantNote = "The catalog may be partial or describe another ECU variant.";
        if (cats.Any(c => c.ServiceDefinitions.Count > 0) && !DeclaredServices(cats).Contains(sid))
            add(UndefinedService, t, $"SID 0x{sid:X2}", "", $"Service 0x{sid:X2} is used but not defined by the catalog.",
                variantNote, null);

        if (sid is 0x22 or 0x2E or 0x2F && cats.Any(c => c.Parameters.Count > 0))
        {
            var known = cats.SelectMany(c => c.Parameters).Select(p => p.Did).ToHashSet();
            foreach (var did in RequestedDids(sid, req).Distinct().Where(d => !known.Contains(d)))
                add(UndefinedDid, t, $"0x{did:X4}", $"sid{sid:X2}",
                    $"DID 0x{did:X4} (service 0x{sid:X2}) is not defined by the catalog.", variantNote, null);
        }

        if (sid == 0x31 && req.Length >= 4 && cats.Any(c => c.RoutineDefinitions.Count > 0))
        {
            var rid = (req[2] << 8) | req[3];
            if (!cats.SelectMany(c => c.RoutineDefinitions).Any(r => r.Identifier == rid))
                add(UndefinedRoutine, t, $"0x{rid:X4}", "", $"Routine 0x{rid:X4} is not defined by the catalog.",
                    variantNote, null);
        }
    }

    // ------------------------------------------------------------------------------------------ preconditions

    private static void CheckPreconditions(DiagnosticTransaction t, byte[] req, byte sid,
        IReadOnlyList<DidCatalog> cats, DiagnosticSessionStateTracker tracker,
        Action<SpecConformanceRule, DiagnosticTransaction, string, string, string, string, DiagnosticTimingSeverity?> add,
        SortedSet<string> notEvaluated)
    {
        var ids = sid switch
        {
            0x22 or 0x2E or 0x2F => RequestedDids(sid, req).Distinct().Select(d => (int?)d).ToArray(),
            0x31 when req.Length >= 4 => new int?[] { (req[2] << 8) | req[3] },
            _ => new int?[] { null }
        };
        foreach (var id in ids)
        {
            var sessions = new List<string>();
            var levels = new List<string>();
            foreach (var cat in cats)
                foreach (var cond in cat.ConditionDefinitions.Where(c => c.ServiceId == sid &&
                             (c.Identifier is null || c.Identifier == id)))
                    (cond.Kind == DiagnosticConditionKind.Session ? sessions :
                        cond.Kind == DiagnosticConditionKind.Security ? levels : []).Add(cond.State);
            if (sid == 0x31 && id is { } rid)
                foreach (var routine in cats.SelectMany(c => c.RoutineDefinitions).Where(r => r.Identifier == rid))
                {
                    if (routine.RequiredSession.Length > 0) sessions.Add(routine.RequiredSession);
                    if (routine.RequiredSecurityLevel.Length > 0) levels.Add(routine.RequiredSecurityLevel);
                }
            var requiredSession = ParseAll(sessions, DiagnosticSpecTraceChecker.ParseSession);
            var requiredLevel = ParseAll(levels, DiagnosticSpecTraceChecker.ParseSecurityLevel);
            if (requiredSession is null && requiredLevel is null)
            {
                if (sessions.Count + levels.Count > 0)
                    notEvaluated.Add($"{t.Endpoint.Ecu}: a declared prerequisite of 0x{sid:X2} cannot be parsed.");
                continue;
            }

            var state = tracker.StateAt(t.Endpoint.Ecu, t.Request!.StartTimestampNanoseconds);
            var label = id is { } v ? $"0x{v:X4}" : $"SID 0x{sid:X2}";
            if (t.Outcome == DiagnosticOutcome.Negative && t.Decoded.NegativeResponseCode is { } nrc &&
                StateRefusals.Contains(nrc)) continue; // refusal in the wrong state is what the spec predicts
            var outcome = t.Outcome == DiagnosticOutcome.Positive ? "accepted" :
                t.Outcome == DiagnosticOutcome.NoResponse ? "unanswered" : t.Outcome.ToString().ToLowerInvariant();

            if (requiredSession is { } sessionSet)
            {
                if (!state.Known || state.Session is null)
                    notEvaluated.Add($"{t.Endpoint.Ecu}: session before {label} is not recorded in the capture.");
                else if (!sessionSet.Contains(state.Session.Value))
                    add(SessionPrecondition, t, label, $"{state.Session}>{string.Join('/', sessionSet)}",
                        $"{label} was requested in recorded session 0x{state.Session:X2} but the catalog requires " +
                        $"{DiagnosticSpecTraceChecker.Hex(sessionSet)} (request {outcome}).",
                        "State is reconstructed from positive responses in this capture only.", null);
            }
            if (requiredLevel is { } levelSet)
            {
                if (!state.Known || state.SecurityLevel is null)
                    notEvaluated.Add($"{t.Endpoint.Ecu}: security state before {label} is not recorded in the capture.");
                else if (!levelSet.Contains(state.SecurityLevel.Value))
                    add(SecurityPrecondition, t, label, $"{state.SecurityLevel}>{string.Join('/', levelSet)}",
                        $"{label} was requested with {(state.SecurityLevel == 0 ? "security locked" : $"recorded security level 0x{state.SecurityLevel:X2}")} " +
                        $"but the catalog requires {DiagnosticSpecTraceChecker.Hex(levelSet)} (request {outcome}).",
                        "State is reconstructed from positive responses in this capture only.", null);
            }
        }
    }

    private static int[]? ParseAll(List<string> texts, Func<string, int?> parse)
    {
        if (texts.Count == 0) return null;
        var values = new List<int>();
        foreach (var text in texts)
        {
            var parsed = DiagnosticSpecTraceChecker.ParseSet(text, parse);
            if (parsed is null) return null;
            values.AddRange(parsed);
        }
        return [.. values.Distinct()];
    }

    // ------------------------------------------------------------------------------------------ layout and values

    /// <summary>Declared payload width in bytes, following the rule the DID decoder uses: the extent of the declared
    /// fields when all positions are known, otherwise the declared coded length. Null = unknown / variable.</summary>
    internal static int? ExpectedBytes(DidParameter definition)
    {
        if (definition.EngineeringIssues.Count > 0) return null;
        int? bits = definition.Fields.Count > 0
            ? definition.Fields.All(f => f.BitOffset >= 0 && f.BitLength > 0 && (long)f.BitOffset + f.BitLength <= int.MaxValue)
                ? definition.Fields.Max(f => f.BitOffset + f.BitLength)
                : null
            : definition.BitLength;
        return bits is > 0 ? (bits.Value + 7) / 8 : null;
    }

    private static DidParameter? Unique(int did, IReadOnlyList<DidCatalog> cats)
    {
        var defs = cats.SelectMany(c => c.Parameters).Where(p => p.Did == did).ToArray();
        if (defs.Length == 0) return null;
        var widths = defs.Select(ExpectedBytes).Distinct().ToArray();
        return widths.Length == 1 && defs.All(d => d.EngineeringIssues.Count == 0) ? defs[0] : null;
    }

    private static List<DidSegment> Segment(byte[] response, byte[] request, IReadOnlyList<DidCatalog> cats)
    {
        var segments = new List<DidSegment>();
        var requested = request.Length >= 3 && request[0] == 0x22 ? (request.Length - 1) / 2 : 0;
        var offset = 1;
        while (offset + 1 < response.Length)
        {
            var did = (response[offset] << 8) | response[offset + 1];
            var definition = Unique(did, cats);
            var expected = definition is null ? null : ExpectedBytes(definition);
            var available = response.Length - (offset + 2);
            if (expected is null)
            {
                if (requested == 1 && offset == 1)
                    segments.Add(new DidSegment(did, response[(offset + 2)..], definition, null, false));
                break;
            }
            if (requested == 1 && offset == 1)
            {
                // A single-DID answer owns the whole remainder: a difference to the layout is a finding.
                segments.Add(new DidSegment(did, response[(offset + 2)..], definition, expected, available < expected));
                break;
            }
            if (available < expected)
            {
                segments.Add(new DidSegment(did, response[(offset + 2)..], definition, expected, true));
                break;
            }
            segments.Add(new DidSegment(did, response[(offset + 2)..(offset + 2 + expected.Value)], definition, expected, false));
            offset += 2 + expected.Value;
        }
        return segments;
    }

    private static void CheckLayoutAndValues(DiagnosticTransaction t, byte[] req, byte sid,
        IReadOnlyList<DidCatalog> cats,
        Action<SpecConformanceRule, DiagnosticTransaction, string, string, string, string, DiagnosticTimingSeverity?> add,
        SortedSet<string> notEvaluated)
    {
        const string caveat = "The record layout comes from the catalog; the ECU may implement another variant.";
        if (sid == 0x2E && req.Length >= 4)
        {
            var did = (req[1] << 8) | req[2];
            if (Unique(did, cats) is { } definition)
                CheckPayload(t, did, definition, req[3..], "write request", add, caveat, single: true);
            return;
        }
        if (sid != 0x22 || t.Outcome != DiagnosticOutcome.Positive) return;
        var response = t.Responses.LastOrDefault(r => r.Payload.Length > 0 && r.Payload[0] == 0x62);
        if (response is null) return;
        var segments = Segment(response.Payload, req, cats);
        foreach (var segment in segments.Where(s => s.Definition is not null))
            CheckPayload(t, segment.Did, segment.Definition!, segment.Data, "response", add, caveat, single: true);
        var requested = RequestedDids(sid, req).Count();
        if (requested > 1 && segments.Count < requested && segments.All(s => s.Definition is not null && !s.Truncated))
            notEvaluated.Add($"{t.Endpoint.Ecu}: DIDs after an unknown-length record in a multi-DID read are not checked.");
    }

    private static void CheckPayload(DiagnosticTransaction t, int did, DidParameter definition, byte[] data,
        string what,
        Action<SpecConformanceRule, DiagnosticTransaction, string, string, string, string, DiagnosticTimingSeverity?> add,
        string caveat, bool single)
    {
        var expected = ExpectedBytes(definition);
        var id = $"0x{did:X4}";
        if (expected is { } e && data.Length != e)
        {
            add(LengthMismatch, t, id, $"{what}:{data.Length}/{e}",
                $"DID {id} {what} carries {data.Length} data byte(s) but the catalog layout declares {e}.", caveat, null);
            if (data.Length < e) return; // values of a truncated record are not judged
        }
        foreach (var problem in ValueProblems(definition, data))
            add(ValueOutOfSpec, t, id, problem, $"DID {id} {what}: {problem}", caveat, null);
    }

    private static IEnumerable<string> ValueProblems(DidParameter definition, byte[] data)
    {
        if (definition.Fields.Count > 0)
        {
            foreach (var field in definition.Fields)
            {
                if (field.BitOffset < 0 || field.BitLength <= 0) continue;
                if (!UdsServiceDecoder.TryDecodeField(data, field, out var rawText, out var numeric, out _, out _))
                    continue;
                if (field.Odx is null && field.EnumValues.Count > 0 && TryRaw(rawText, field, out var rawValue) &&
                    field.EnumValues.All(v => v.Value != rawValue))
                {
                    yield return $"field '{field.DisplayName}' value {rawValue} is not in the declared enumeration";
                    continue;
                }
                if (field.Odx is null && field.SupportsPhysicalConversion && numeric is { } value)
                {
                    if (field.Minimum is { } min && value < min - 1e-9)
                        yield return $"field '{field.DisplayName}' = {Num(value)} is below the minimum {Num(min)}";
                    else if (field.Maximum is { } max && value > max + 1e-9)
                        yield return $"field '{field.DisplayName}' = {Num(value)} is above the maximum {Num(max)}";
                }
            }
            yield break;
        }
        if (definition.Minimum is null && definition.Maximum is null) yield break;
        var physical = UdsServiceDecoder.DecodePhysical(data, definition);
        if (!double.TryParse(physical, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) yield break;
        if (definition.Minimum is { } lo && number < lo - 1e-9)
            yield return $"value {Num(number)} is below the minimum {Num(lo)}";
        else if (definition.Maximum is { } hi && number > hi + 1e-9)
            yield return $"value {Num(number)} is above the maximum {Num(hi)}";
    }

    private static string Num(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static bool TryRaw(string rawText, DiagnosticFieldDefinition field, out long value)
    {
        value = 0;
        if (!rawText.StartsWith("0x", StringComparison.Ordinal) ||
            !ulong.TryParse(rawText.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var raw) ||
            field.BitLength > 63) return false;
        value = field.IsSigned && (raw & (1UL << (field.BitLength - 1))) != 0
            ? unchecked((long)(raw | (ulong.MaxValue << field.BitLength)))
            : (long)raw;
        return true;
    }

    // ------------------------------------------------------------------------------------------ NRC and timing

    private static void CheckNrcs(DiagnosticTransaction t, byte sid, IReadOnlyList<DidCatalog> cats,
        Action<SpecConformanceRule, DiagnosticTransaction, string, string, string, string, DiagnosticTimingSeverity?> add)
    {
        var declared = cats.SelectMany(c => c.DeclaredNegativeResponses)
            .Where(d => d.ServiceId is null || d.ServiceId == sid).Select(d => d.Nrc).ToHashSet();
        if (declared.Count == 0) return;
        foreach (var response in t.Responses)
        {
            if (response.Payload is not [0x7F, var echoed, var nrc, ..] || echoed != sid || nrc == 0x78) continue;
            if (declared.Contains(nrc)) continue;
            add(NrcNotDeclared, t, $"SID 0x{sid:X2} / NRC 0x{nrc:X2}", "",
                $"NRC 0x{nrc:X2} ({UdsServiceDecoder.NrcName(nrc)}) answers service 0x{sid:X2} but the catalog declares " +
                $"{string.Join(", ", declared.Order().Select(n => $"0x{n:X2}"))}.",
                "Catalogs often list only the service-specific codes; generic codes may be implied.", null);
        }
    }

    private static void CheckTiming(DiagnosticTransaction t, IsoTpMessage request, IReadOnlyList<DidCatalog> cats,
        Action<SpecConformanceRule, DiagnosticTransaction, string, string, string, string, DiagnosticTimingSeverity?> add)
    {
        var timing = cats.Select(c => c.Timing).FirstOrDefault(x => x is { HasAny: true });
        if (timing is null || t.Responses.Count == 0) return;
        var sid = request.Payload[0];
        var caveat = "Limits come from the catalog communication parameters; the measured time is frame to frame.";
        var first = t.Responses[0];
        if (timing.P2ServerMaxMs is { } p2)
        {
            var ms = (first.StartTimestampNanoseconds - request.EndTimestampNanoseconds) / 1e6;
            if (ms > p2)
                add(TimingExceeded, t, $"SID 0x{sid:X2} P2", "p2",
                    $"First response to service 0x{sid:X2} took {ms:F1} ms; the catalog declares P2 max {p2:F0} ms.", caveat, null);
        }
        if (timing.P2StarServerMaxMs is { } p2Star)
            for (var i = 1; i < t.Responses.Count; i++)
            {
                var previous = t.Responses[i - 1];
                if (previous.Payload is not [0x7F, _, 0x78, ..]) continue;
                var ms = (t.Responses[i].StartTimestampNanoseconds - previous.EndTimestampNanoseconds) / 1e6;
                if (ms > p2Star)
                    add(TimingExceeded, t, $"SID 0x{sid:X2} P2*", "p2star",
                        $"Response after pending (0x78) to service 0x{sid:X2} took {ms:F1} ms; the catalog declares P2* max {p2Star:F0} ms.",
                        caveat, null);
            }
    }
}
