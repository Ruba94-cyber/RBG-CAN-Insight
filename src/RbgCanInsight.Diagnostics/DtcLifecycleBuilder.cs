using System.Globalization;
using RbgCanInsight.Diagnostics.Obd;

namespace RbgCanInsight.Diagnostics;

/// <summary>Protocol a DTC observation came from.</summary>
public enum DtcProtocol
{
    Uds,
    Obd,
    J1939,
    /// <summary>KWP2000 (ISO 14230-3); its status byte is shown as recorded and never interpreted.</summary>
    Kwp
}

/// <summary>What a single observation says about a DTC (or about a clear command).</summary>
public enum DtcObservationKind
{
    /// <summary>A report of the DTC with an optional UDS status byte (0x19 list, OBD mode 03/07/0A list).</summary>
    Reported,
    /// <summary>The DTC is listed as currently active (J1939 DM1 broadcast).</summary>
    Active,
    /// <summary>The DTC was active before and is no longer listed (J1939 DM1 broadcast without it).</summary>
    Inactive,
    /// <summary>A clear command that the ECU acknowledged (UDS 0x14 positive response, OBD mode 04 0x44, J1939 DM3/DM11 ACK).</summary>
    ClearAcknowledged,
    /// <summary>A clear command that was answered negatively.</summary>
    ClearRejected,
    /// <summary>A clear command without any observed answer: the result is unknown.</summary>
    ClearUnanswered
}

/// <summary>One protocol-neutral statement about a DTC; the unit the story builder consumes.</summary>
/// <param name="Code">Numeric key: 24-bit UDS DTC, (A &lt;&lt; 8 | B) for OBD, (SPN &lt;&lt; 5 | FMI) for J1939.
/// For clear commands: the group of DTC (UDS) or -1 for "everything this protocol clears".</param>
public sealed record DtcObservation(
    long TimestampNanoseconds,
    DtcProtocol Protocol,
    string Ecu,
    DtcObservationKind Kind,
    int Code,
    string CodeText,
    byte? Status,
    string Detail,
    IReadOnlyList<int> FrameIndices,
    int Sequence = 0)
{
    /// <summary>OBD / J1939 variants of "which memory": mode 03 stored, 07 pending, 0A permanent, DM1 active, DM2 previous.</summary>
    public string Memory { get; init; } = string.Empty;
    /// <summary>A question about one code (KWP2000 0x17): it updates a known story and never starts or revives one.</summary>
    public bool QueryOnly { get; init; }
    /// <summary>Logger and CAN channel of the recording (J1939); a clear never reaches a code of another bus.</summary>
    public string Bus { get; init; } = string.Empty;
    public int SnapshotRecords { get; init; }
    public int ExtendedRecords { get; init; }
}

public enum DtcStoryStepKind
{
    FirstSeen,
    StatusChanged,
    Active,
    Deactivated,
    Cleared,
    /// <summary>A clear command that the story cannot confirm (no response or negative response).</summary>
    ClearUnconfirmed,
    Reappeared,
    Reported,
    RecordsRead
}

public sealed record DtcStoryStep(
    long TimestampNanoseconds,
    DtcStoryStepKind Kind,
    byte? Status,
    string Text,
    IReadOnlyList<int> FrameIndices);

/// <summary>Everything the trace shows about one DTC of one ECU / protocol. A story is observed evidence only:
/// "cleared" means a clear command was acknowledged, not that the fault is gone.</summary>
public sealed record DtcStory(
    DtcProtocol Protocol,
    string Ecu,
    int Code,
    string CodeText,
    long FirstSeenNanoseconds,
    long LastSeenNanoseconds,
    IReadOnlyList<DtcStoryStep> Steps,
    int ClearCount,
    int ReappearCount,
    bool ClearResultUnknown,
    byte? LastStatus)
{
    /// <summary>The memory the code was last listed in: "DM1" / "DM2" / "DM12" / "DM4" for J1939, OBD mode text otherwise; empty when unknown.</summary>
    public string Memory { get; init; } = string.Empty;
    public IReadOnlyList<int> FrameIndices => Steps.SelectMany(step => step.FrameIndices).Distinct().OrderBy(i => i).ToArray();
    public bool ReappearedAfterClear => ReappearCount > 0;
    /// <summary>First 0.2 s of context before and 1 s after the story, for a CAN window around the fault.</summary>
    public long ContextStartNanoseconds => FirstSeenNanoseconds - 1_000_000_000L;
    public long ContextEndNanoseconds => LastSeenNanoseconds + 1_000_000_000L;

    public string Summary
    {
        get
        {
            var parts = new List<string> { $"{(Protocol == DtcProtocol.Kwp ? "KWP2000" : Protocol.ToString())} {CodeText} on {Ecu}" };
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{Steps.Count} step(s)"));
            if (ClearCount > 0) parts.Add(string.Create(CultureInfo.InvariantCulture, $"cleared {ClearCount}x"));
            if (ReappearCount > 0) parts.Add(string.Create(CultureInfo.InvariantCulture, $"reappeared {ReappearCount}x"));
            if (ClearResultUnknown) parts.Add("clear result unknown");
            return string.Join(" · ", parts);
        }
    }
}

public sealed record DtcStoryReport(
    IReadOnlyList<DtcStory> Stories,
    IReadOnlyList<DtcObservation> UnmatchedClears)
{
    public static DtcStoryReport Empty { get; } = new([], []);
}

/// <summary>Builds <see cref="DtcStory"/> objects from observations of UDS 0x19/0x14, OBD modes 03/07/0A/04 and
/// J1939 DM1/DM2/DM3/DM11. Stories are isolated per (protocol, ECU, DTC) so two ECUs that report the same
/// number never mix. Pure and deterministic.</summary>
public static class DtcLifecycleBuilder
{
    /// <summary>Status bits that mean the fault is present or was recently present: testFailed, failedThisCycle,
    /// pending, confirmed, warningIndicator.</summary>
    public const byte PresentMask = 0x8F;

    /// <summary>Endpoint label the UDS transaction analyzer gives to a request sent to the functional address.</summary>
    public const string BroadcastEcu = "Functional broadcast";

    private sealed class Builder(DtcProtocol protocol, string ecu, int code, string codeText)
    {
        public DtcProtocol Protocol { get; } = protocol;
        public string Bus = string.Empty;
        public string Ecu { get; } = ecu;
        public int Code { get; } = code;
        public string CodeText { get; set; } = codeText;
        public List<DtcStoryStep> Steps { get; } = [];
        public byte? LastStatus;
        /// <summary>The memories that currently list the DTC (J1939 DM1, DM12, ...): one of them dropping it
        /// does not deactivate the story while another still lists it.</summary>
        public HashSet<string> ActiveIn { get; } = new(StringComparer.Ordinal);
        public bool WasActive => ActiveIn.Count > 0;
        public bool ClearedSinceLastReport;
        public bool ClearUnknown;
        public int Clears;
        public int Reappears;
        public long First = long.MaxValue;
        public long Last = long.MinValue;
        public string LastMemory = string.Empty;
        public bool Seen => Steps.Count > 0;

        public void Touch(long time)
        {
            First = Math.Min(First, time);
            Last = Math.Max(Last, time);
        }
    }

    public static DtcStoryReport Build(IEnumerable<DtcObservation> observations, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(observations);
        var ordered = observations
            .Select((o, i) => (O: o, I: i))
            .OrderBy(x => x.O.TimestampNanoseconds)
            .ThenBy(x => x.O.Sequence)
            .ThenBy(x => x.I)
            .Select(x => x.O)
            .ToArray();

        var stories = new Dictionary<(DtcProtocol, string, int), Builder>();
        var unmatched = new List<DtcObservation>();
        var counter = 0;

        foreach (var o in ordered)
        {
            if ((++counter & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            switch (o.Kind)
            {
                case DtcObservationKind.ClearAcknowledged or DtcObservationKind.ClearRejected or DtcObservationKind.ClearUnanswered:
                    ApplyClear(stories, o, unmatched);
                    break;
                default:
                    ApplyReport(stories, o);
                    break;
            }
        }

        var result = stories.Values
            .Where(b => b.Seen)
            .OrderBy(b => b.First).ThenBy(b => b.Protocol).ThenBy(b => b.Ecu, StringComparer.Ordinal).ThenBy(b => b.Code)
            .Select(b => new DtcStory(b.Protocol, b.Ecu, b.Code, b.CodeText, b.First, b.Last, b.Steps.ToArray(),
                b.Clears, b.Reappears, b.ClearUnknown, b.LastStatus) { Memory = b.LastMemory })
            .ToArray();
        return new DtcStoryReport(result, unmatched);
    }

    private static void ApplyReport(Dictionary<(DtcProtocol, string, int), Builder> stories, DtcObservation o)
    {
        var key = (o.Protocol, o.Ecu, o.Code);
        if (o.QueryOnly)
        {
            if (!stories.TryGetValue(key, out var known) || o.Status is not { } asked) return;
            known.Touch(o.TimestampNanoseconds);
            if (known.LastStatus is { } last && last != asked)
                known.Steps.Add(new DtcStoryStep(o.TimestampNanoseconds, DtcStoryStepKind.StatusChanged, asked,
                    string.Create(CultureInfo.InvariantCulture, $"Status 0x{last:X2} -> 0x{asked:X2} (KWP2000, not interpreted)"), o.FrameIndices));
            known.LastStatus = asked;
            return;
        }
        if (!stories.TryGetValue(key, out var b))
        {
            b = new Builder(o.Protocol, o.Ecu, o.Code, o.CodeText);
            stories[key] = b;
        }
        b.CodeText = o.CodeText;
        b.Bus = o.Bus;
        b.Touch(o.TimestampNanoseconds);
        var frames = o.FrameIndices;

        if (o.Kind == DtcObservationKind.Inactive)
        {
            if (b.ActiveIn.Remove(o.Memory) && !b.WasActive)
                b.Steps.Add(new DtcStoryStep(o.TimestampNanoseconds, DtcStoryStepKind.Deactivated, o.Status, o.Detail, frames));
            return;
        }

        var present = o.Kind == DtcObservationKind.Active || o.Protocol == DtcProtocol.Uds && o.Status is { } s && (s & PresentMask) != 0 ||
                      o.Protocol == DtcProtocol.J1939 && o.Status is { } j && (j & PresentMask) != 0 ||
                      o.Protocol is DtcProtocol.Obd or DtcProtocol.Kwp && o.Kind == DtcObservationKind.Reported;
        var first = !b.Seen;
        if (first)
        {
            b.Steps.Add(new DtcStoryStep(o.TimestampNanoseconds, DtcStoryStepKind.FirstSeen, o.Status, o.Detail, frames));
        }
        else if (b.ClearedSinceLastReport && present)
        {
            b.Reappears++;
            b.ClearedSinceLastReport = false;
            b.Steps.Add(new DtcStoryStep(o.TimestampNanoseconds, DtcStoryStepKind.Reappeared, o.Status,
                "Reported again after an acknowledged clear. " + o.Detail, frames));
        }
        else if (b.ClearedSinceLastReport)
        {
            // Listed again but without any "present" bit: not a reappearance.
            b.ClearedSinceLastReport = false;
            b.Steps.Add(new DtcStoryStep(o.TimestampNanoseconds, DtcStoryStepKind.Reported, o.Status, o.Detail, frames));
        }
        else if (o.Kind == DtcObservationKind.Active && !b.WasActive)
        {
            b.Steps.Add(new DtcStoryStep(o.TimestampNanoseconds, DtcStoryStepKind.Active, o.Status,
                "Active again. " + o.Detail, frames));
        }
        else if (o.Status is { } status && b.LastStatus is { } previous && status != previous)
        {
            b.Steps.Add(new DtcStoryStep(o.TimestampNanoseconds, DtcStoryStepKind.StatusChanged, status,
                o.Protocol == DtcProtocol.Kwp
                    ? string.Create(CultureInfo.InvariantCulture, $"Status 0x{previous:X2} -> 0x{status:X2} (KWP2000, not interpreted)")
                    : DescribeStatusChange(previous, status), frames));
        }
        else if (o.Status is null && !string.IsNullOrEmpty(o.Memory) && o.Memory != b.LastMemory && b.LastMemory.Length > 0)
        {
            b.Steps.Add(new DtcStoryStep(o.TimestampNanoseconds, DtcStoryStepKind.Reported, o.Status,
                $"Now listed in {o.Memory}. {o.Detail}", frames));
        }
        else if (o.SnapshotRecords + o.ExtendedRecords > 0)
        {
            b.Steps.Add(new DtcStoryStep(o.TimestampNanoseconds, DtcStoryStepKind.RecordsRead, o.Status, o.Detail, frames));
        }

        if (o.Kind == DtcObservationKind.Active) b.ActiveIn.Add(o.Memory);
        if (o.Status is not null) b.LastStatus = o.Status;
        if (o.Memory.Length > 0) b.LastMemory = o.Memory;
        b.ClearedSinceLastReport = false;
    }

    private enum ClearCoverage { None, Certain, Possible }

    /// <summary>Whether a clear command covers a story. Exact code, -1 and 0xFFFFFF (all groups) are certain. UDS
    /// ISO 14229-1 Annex D.1 functional groups (0xFFFF33 emissions-related, 0xFFFFD0 safety-related) and group
    /// values with 0x0000 low bytes (matched against the DTC high byte) are only "possible": membership depends on
    /// the ECU's DTC-to-group assignment, which a trace does not show, so they never count as a confirmed clear.</summary>
    private static ClearCoverage Coverage(Builder b, DtcObservation clear)
    {
        if (clear.Protocol != b.Protocol) return ClearCoverage.None;
        if (clear.Bus.Length > 0 && clear.Bus != b.Bus) return ClearCoverage.None;
        // DM3 clears only previously active codes (SAE J1939-73): never one that DM1 or DM12 still lists.
        if (b.Protocol == DtcProtocol.J1939 && clear.Memory == "DM3" && b.WasActive) return ClearCoverage.None;
        // A mode 04 clear never touches permanent DTCs (SAE J1979).
        if (b.Protocol == DtcProtocol.Obd && b.LastMemory.Contains("permanent", StringComparison.Ordinal)) return ClearCoverage.None;
        var broadcast = clear.Ecu.Length == 0 || string.Equals(clear.Ecu, BroadcastEcu, StringComparison.Ordinal);
        if (!broadcast && !string.Equals(clear.Ecu, b.Ecu, StringComparison.OrdinalIgnoreCase)) return ClearCoverage.None;
        if (clear.Code is -1 or 0xFFFFFF || clear.Code == b.Code) return ClearCoverage.Certain;
        // ISO 14230-3 names one group per system (top two bits of the code); what any other group holds is up to the ECU.
        if (b.Protocol == DtcProtocol.Kwp)
            return clear.Code is 0x0000 or 0x4000 or 0x8000 or 0xC000 && (b.Code & 0xC000) != clear.Code
                ? ClearCoverage.None : ClearCoverage.Possible;
        if (b.Protocol != DtcProtocol.Uds) return ClearCoverage.None;
        // 0xFFFF33 / 0xFFFFD0 are the named functional groups; any other 0xFFFF00..0xFFFFFE value is a group this
        // trace cannot resolve, so it possibly covers every DTC (never proven, never ruled out).
        if (clear.Code is 0xFFFF33 or 0xFFFFD0 || (clear.Code & 0xFFFF00) == 0xFFFF00 && clear.Code != 0xFFFFFF)
            return ClearCoverage.Possible;
        // Range-style groups: a code that only fixes the leading bytes (low 16 bits zero, or low byte zero) is a range
        // of DTC numbers. ISO 14229-1 leaves the group-to-DTC assignment to the ECU, so a matching prefix is "possibly".
        if (clear.Code > 0 && (clear.Code & 0xFFFF) == 0 && (clear.Code >> 16) == (b.Code >> 16))
            return ClearCoverage.Possible;
        if (clear.Code > 0xFF && (clear.Code & 0xFF) == 0 && (clear.Code >> 8) == (b.Code >> 8))
            return ClearCoverage.Possible;
        return ClearCoverage.None;
    }

    private static void ApplyClear(Dictionary<(DtcProtocol, string, int), Builder> stories, DtcObservation o,
        List<DtcObservation> unmatched)
    {
        var targets = stories.Values.Select(b => (Story: b, Coverage: b.Seen ? Coverage(b, o) : ClearCoverage.None))
            .Where(x => x.Coverage != ClearCoverage.None).ToArray();
        if (targets.Length == 0)
        {
            unmatched.Add(o);
            return;
        }
        foreach (var (b, coverage) in targets)
        {
            b.Touch(o.TimestampNanoseconds);
            switch (o.Kind)
            {
                case DtcObservationKind.ClearAcknowledged when coverage == ClearCoverage.Possible:
                    b.ClearUnknown = true;
                    b.Steps.Add(new DtcStoryStep(o.TimestampNanoseconds, DtcStoryStepKind.ClearUnconfirmed, b.LastStatus,
                        "Clear acknowledged for a DTC group; this DTC possibly is covered (group membership is not visible in the trace). " + o.Detail,
                        o.FrameIndices));
                    break;
                case DtcObservationKind.ClearAcknowledged:
                    b.Clears++;
                    b.ClearedSinceLastReport = true;
                    b.ClearUnknown = false;
                    b.ActiveIn.Clear();
                    b.Steps.Add(new DtcStoryStep(o.TimestampNanoseconds, DtcStoryStepKind.Cleared, 0, o.Detail, o.FrameIndices));
                    break;
                case DtcObservationKind.ClearRejected:
                    b.Steps.Add(new DtcStoryStep(o.TimestampNanoseconds, DtcStoryStepKind.ClearUnconfirmed, b.LastStatus,
                        "Clear command rejected: " + o.Detail, o.FrameIndices));
                    break;
                default:
                    b.ClearUnknown = true;
                    b.Steps.Add(new DtcStoryStep(o.TimestampNanoseconds, DtcStoryStepKind.ClearUnconfirmed, b.LastStatus,
                        "Clear command without an observed response; result unknown. " + o.Detail, o.FrameIndices));
                    break;
            }
        }
    }

    public static string DescribeStatusChange(byte previous, byte current)
    {
        var set = new List<string>();
        var cleared = new List<string>();
        for (var bit = 0; bit < 8; bit++)
        {
            var was = DtcStatusBits.IsSet(previous, bit);
            var now = DtcStatusBits.IsSet(current, bit);
            if (now && !was) set.Add(DtcStatusBits.Names[bit]);
            if (was && !now) cleared.Add(DtcStatusBits.Names[bit]);
        }
        var parts = new List<string>();
        if (set.Count > 0) parts.Add("set: " + string.Join(", ", set));
        if (cleared.Count > 0) parts.Add("cleared: " + string.Join(", ", cleared));
        var tail = parts.Count > 0 ? " (" + string.Join("; ", parts) + ")" : string.Empty;
        return string.Create(CultureInfo.InvariantCulture, $"Status 0x{previous:X2} -> 0x{current:X2}{tail}");
    }
}

/// <summary>Turns decoded transactions into <see cref="DtcObservation"/>s.</summary>
public static class DtcObservationSources
{
    /// <summary>UDS ReadDTCInformation (0x19) responses and ClearDiagnosticInformation (0x14). The DTC format
    /// an ECU announced in a count response (sub-functions 01/07/11/12) is used to render later code text.</summary>
    public static IReadOnlyList<DtcObservation> FromUds(IReadOnlyList<DiagnosticTransaction> transactions)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        var result = new List<DtcObservation>();
        var formats = new Dictionary<(int Channel, uint Identifier, bool Extended), DtcFormat>();
        var ordered = transactions.OrderBy(t => t.EndTimestampNanoseconds).ThenBy(t => t.Sequence).ToArray();
        foreach (var t in ordered)
        {
            var ecu = t.Endpoint.Ecu;
            var sid = t.Decoded.ServiceId;
            if (t.Recognition?.Protocol == RecognitionProtocol.Kwp)
            {
                AddKwp(result, t);
                continue;
            }
            if (sid == 0x19)
            {
                var response = t.Responses.LastOrDefault(r => r.Payload.Length > 0 && r.Payload[0] == 0x59);
                if (response is not null && t.Outcome == DiagnosticOutcome.Positive &&
                    DtcReportParser.Parse(response.Payload) is { } report)
                {
                    if (report.Kind == DtcResponseKind.Count && report.FormatIdentifier is { } id)
                        formats[UdsTransactionAnalyzer.DtcResponder(t.Responses)!.Value] = DtcFormats.FromIdentifier(id);
                    else if (report.FormatIdentifier is { } listFormat && report.Kind == DtcResponseKind.StatusList)
                        formats[UdsTransactionAnalyzer.DtcResponder(t.Responses)!.Value] = DtcFormats.FromIdentifier(listFormat);
                }
                DtcFormat? known = UdsTransactionAnalyzer.DtcResponder(t.Responses) is { } responder &&
                    formats.TryGetValue(responder, out var format) ? format : null;
                foreach (var dtc in t.Decoded.Dtcs)
                {
                    var records = t.Decoded.DtcRecords.Where(r => r.Code == dtc.Code).ToArray();
                    result.Add(new DtcObservation(t.EndTimestampNanoseconds, DtcProtocol.Uds, ecu,
                        DtcObservationKind.Reported, dtc.Code, DtcFormats.Render(dtc.Code, known), dtc.Status,
                        dtc.Status is { } s ? DtcStatusMask.Describe(s) : dtc.StatusText,
                        t.FrameIndices, t.Sequence)
                    {
                        Memory = t.Decoded.ObjectText,
                        SnapshotRecords = records.Count(r => r.Kind == DtcRecordKind.Snapshot),
                        ExtendedRecords = records.Count(r => r.Kind == DtcRecordKind.ExtendedData)
                    });
                }
            }
            else if (sid == 0x14 && t.Request?.Payload is { Length: >= 4 } request)
            {
                var group = (request[1] << 16) | (request[2] << 8) | request[3];
                var text = $"ClearDiagnosticInformation group 0x{group:X6}";
                var kind = t.Outcome switch
                {
                    DiagnosticOutcome.Positive => DtcObservationKind.ClearAcknowledged,
                    DiagnosticOutcome.Negative => DtcObservationKind.ClearRejected,
                    _ => DtcObservationKind.ClearUnanswered
                };
                if (kind == DtcObservationKind.ClearRejected && t.Decoded.NegativeResponseText.Length > 0)
                    text += " · " + t.Decoded.NegativeResponseText;
                result.Add(new DtcObservation(t.EndTimestampNanoseconds, DtcProtocol.Uds, ecu, kind, group,
                    DtcFormats.Hex(group), null, text, t.FrameIndices, t.Sequence));
            }
        }
        return result;
    }

    /// <summary>KWP2000 (ISO 14230-3) 0x18 and 0x13 code lists, 0x17 single code and 0x14 clear. Only layouts the
    /// standard fixes are read: anything of another length is left to the conversation list.</summary>
    private static void AddKwp(List<DtcObservation> result, DiagnosticTransaction t)
    {
        if (t.Request?.Payload is not { Length: > 0 } request) return;
        var sid = request[0];
        // 0x18 with mode 1 or 3 asks which codes the ECU supports, not which faults it has.
        if (sid == 0x18 && request.Length > 1 && request[1] is 1 or 3) return;
        if (sid == 0x14)
        {
            if (request.Length < 3) return;
            var group = (request[1] << 8) | request[2];
            var kind = t.Outcome switch
            {
                DiagnosticOutcome.Positive => DtcObservationKind.ClearAcknowledged,
                DiagnosticOutcome.Negative => DtcObservationKind.ClearRejected,
                _ => DtcObservationKind.ClearUnanswered
            };
            var text = string.Create(CultureInfo.InvariantCulture, $"KWP2000 ClearDiagnosticInformation group 0x{group:X4}");
            if (kind == DtcObservationKind.ClearRejected && t.Decoded.NegativeResponseText.Length > 0)
                text += " · " + t.Decoded.NegativeResponseText;
            // 0xFF00 is "all DTCs".
            result.Add(new DtcObservation(t.EndTimestampNanoseconds, DtcProtocol.Kwp, t.Endpoint.Ecu, kind,
                group == 0xFF00 ? -1 : group, $"0x{group:X4}", null, text, t.FrameIndices, t.Sequence));
            return;
        }
        if (sid is not (0x13 or 0x17 or 0x18) || t.Outcome != DiagnosticOutcome.Positive) return;
        var p = t.Responses.LastOrDefault(r => r.IsComplete && r.Payload.Length >= 2 && r.Payload[0] == sid + 0x40)?.Payload;
        if (p is null) return;
        int count = p[1];
        // 0x13 lists codes alone, 0x18 code and status; 0x17 answers one code, then data only the maker defines.
        var size = sid == 0x13 ? 2 : 3;
        if (sid == 0x17)
        {
            if (count != 1 || p.Length < 5 || request.Length < 3 || p[2] != request[1] || p[3] != request[2]) return;
        }
        else if (p.Length != 2 + count * size) return;
        for (var i = 0; i < count; i++)
        {
            var at = 2 + i * size;
            var code = (p[at] << 8) | p[at + 1];
            byte? status = size == 3 ? p[at + 2] : null;
            var detail = status is { } s
                ? string.Create(CultureInfo.InvariantCulture, $"KWP2000 service 0x{sid:X2} · status 0x{s:X2} (not interpreted)")
                : string.Create(CultureInfo.InvariantCulture, $"KWP2000 service 0x{sid:X2} · listed without a status byte");
            result.Add(new DtcObservation(t.EndTimestampNanoseconds, DtcProtocol.Kwp, t.Endpoint.Ecu,
                DtcObservationKind.Reported, code, $"0x{code:X4}", status, detail, t.FrameIndices, t.Sequence) { QueryOnly = sid == 0x17 });
        }
    }

    /// <summary>OBD mode 03 (stored), 07 (pending), 0A (permanent) lists and mode 04 clears. Mode 04 does not
    /// clear permanent DTCs, so permanent entries are never touched by an acknowledged clear.</summary>
    public static IReadOnlyList<DtcObservation> FromObd(IReadOnlyList<ObdTransaction> transactions)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        var result = new List<DtcObservation>();
        foreach (var t in transactions)
        {
            if (t.Mode is 0x03 or 0x07 or 0x0A)
            {
                var memory = t.Mode switch { 0x03 => "stored DTCs (mode 03)", 0x07 => "pending DTCs (mode 07)", _ => "permanent DTCs (mode 0A)" };
                foreach (var response in t.Responses.Where(r => !r.IsPending && !r.IsNegative))
                    foreach (var dtc in response.Dtcs)
                    {
                        var code = dtc.Raw.Length >= 2 ? (dtc.Raw[0] << 8) | dtc.Raw[1] : 0;
                        result.Add(new DtcObservation(response.TimestampNanoseconds, DtcProtocol.Obd, EcuOf(response),
                            DtcObservationKind.Reported, code, dtc.Code, null, $"{dtc.Code} in {memory}",
                            response.FrameIndices, t.Sequence) { Memory = memory });
                    }
            }
            else if (t.Mode == 0x04)
            {
                var finals = t.Responses.Where(r => !r.IsPending).ToArray();
                if (finals.Length == 0)
                {
                    if (t.Request is not null)
                        result.Add(new DtcObservation(t.EndTimestampNanoseconds, DtcProtocol.Obd, string.Empty,
                            DtcObservationKind.ClearUnanswered, -1, "all", null, "OBD mode 04 clear request",
                            t.FrameIndices, t.Sequence));
                    continue;
                }
                foreach (var response in finals)
                    result.Add(new DtcObservation(response.EndTimestampNanoseconds, DtcProtocol.Obd, EcuOf(response),
                        response.IsNegative ? DtcObservationKind.ClearRejected : DtcObservationKind.ClearAcknowledged,
                        -1, "all", null,
                        response.IsNegative ? "OBD mode 04 clear: " + response.NegativeResponseName : "OBD mode 04 clear",
                        t.FrameIndices, t.Sequence));
            }
        }
        return result;
    }

    private static string EcuOf(ObdResponse response) =>
        string.Create(CultureInfo.InvariantCulture, $"ECU 0x{response.ResponderId:X}");
}
