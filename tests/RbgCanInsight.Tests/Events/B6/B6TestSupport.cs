using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;

namespace RbgCanInsight.Tests.Events.B6;

internal static class B6TestSupport
{
    public const uint Req = 0x7E0, Resp = 0x7E8, Req2 = 0x7E1, Resp2 = 0x7E9;

    public static DidParameter Did(int did, int? bits = 16, string name = "", double? min = null, double? max = null,
        IReadOnlyList<DiagnosticFieldDefinition>? fields = null, string unit = "", string ecu = "SYN") =>
        new(did, name.Length > 0 ? name : "Did" + did.ToString("X"), "", "", unit, min, max, 1, 0, "A_UINT32", bits,
            ecu, "fixture", fields);

    public static DiagnosticFieldDefinition Field(string name, int offset, int length, double? min = null,
        double? max = null, IReadOnlyList<DiagnosticEnumValue>? values = null) =>
        new(name, "", "", offset, length, "A_UINT32", "", min, max, 1, 0, false, "BIG-ENDIAN", values);

    public static DidCatalog Catalog(IReadOnlyList<DidParameter>? dids = null,
        IReadOnlyList<DiagnosticRoutine>? routines = null,
        IReadOnlyList<DiagnosticServiceDefinition>? services = null,
        IReadOnlyList<DiagnosticServiceCondition>? conditions = null,
        string ecu = "SYN", DiagnosticTimingLimits? timing = null,
        IReadOnlyList<DiagnosticNrcDeclaration>? nrcs = null,
        IReadOnlyList<DiagnosticVariantMatch>? matches = null,
        IReadOnlyList<DiagnosticConnection>? connections = null, string name = "cat") =>
        new(name, ecu, name + ".odx", dids ?? [], null, routines, services, connections, null, conditions)
        {
            Timing = timing,
            DeclaredNegativeResponses = nrcs ?? [],
            VariantMatches = matches ?? []
        };

    public static DiagnosticServiceDefinition Service(byte sid) =>
        new(sid, null, null, "svc" + sid.ToString("X2"), "", "", "SYN", "fixture");

    public static DiagnosticRoutine Routine(int id, string session = "", string security = "") =>
        new(id, "Rt" + id.ToString("X"), "", "", "SYN", "fixture", null, null, session, security);

    public static DiagnosticServiceCondition Condition(byte sid, int? id, DiagnosticConditionKind kind, string state) =>
        new(sid, id, "svc", kind, kind.ToString(), state, "SYN", "fixture");

    public static TraceBuilder Session(TraceBuilder t, byte session) =>
        t.UdsExchange(Req, Resp, [0x10, session], [0x50, session, 0x00, 0x32, 0x01, 0xF4]);

    public static TraceBuilder Unlock(TraceBuilder t, byte level) =>
        t.UdsExchange(Req, Resp, [0x27, level], [0x67, level, 0x11, 0x22])
         .UdsExchange(Req, Resp, [0x27, (byte)(level + 1), 0x99], [0x67, (byte)(level + 1)]);

    public static IReadOnlyList<DiagnosticTransaction> Analyze(TraceBuilder trace, params DidCatalog[] catalogs) =>
        UdsTransactionAnalyzer.Analyze(trace.ToFrames(), catalogs);

    public static SpecConformanceReport Check(TraceBuilder trace, params DidCatalog[] catalogs) =>
        SpecConformanceChecker.Check(Analyze(trace, catalogs), catalogs);
}
