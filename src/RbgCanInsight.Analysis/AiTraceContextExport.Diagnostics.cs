using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Diagnostics.Obd;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis;

/// <summary>What the caller has loaded for the diagnostic sections: the CDD/ODX catalogs and the detector inputs
/// (<see cref="VehicleEventServices"/>, see <see cref="VehicleEventServicesComposer"/>). The sections are computed from the
/// frames when the document is built, so building the seed on the UI thread is cheap.</summary>
public sealed record AiDiagnosticsSeed(IReadOnlyList<DidCatalog> Catalogs, VehicleEventServices Services,
    DiagnosticPrescan? Prescan = null);

/// <summary>Everything the diagnostic sections of the AI document are written from. Use <see cref="Compute"/> to derive it
/// from the frames; tests may also construct it directly.</summary>
public sealed record AiDiagnosticsInput(
    IReadOnlyList<VehicleEvent> Events,
    IReadOnlyList<DiagnosticConversation> Conversations,
    IReadOnlyList<DtcStory> DtcStories,
    IReadOnlyList<EcuIdentity> EcuIdentities,
    IReadOnlyList<DidCatalog> Catalogs)
{
    public static AiDiagnosticsInput Compute(
        IReadOnlyList<CanFrame> frames, AiDiagnosticsSeed? seed = null, CancellationToken cancellationToken = default,
        DiagnosticPrescan? prescan = null)
    {
        ArgumentNullException.ThrowIfNull(frames);
        var catalogs = seed?.Catalogs ?? [];
        if (frames.Count == 0) return new AiDiagnosticsInput([], [], [], [], catalogs);
        var services = seed?.Services ?? VehicleEventServices.Empty;
        // One shared prescan: UDS pairing, OBD decoding, conversations and identities run once for the whole export
        // (and once for the whole session when the caller hands in its own prescan).
        prescan ??= seed?.Prescan;
        prescan = prescan is not null && prescan.IsFor(frames, catalogs) ? prescan : new DiagnosticPrescan(frames, catalogs);
        if (!services.Has<DiagnosticPrescan>()) services = services.With(prescan);
        var conversations = prescan.Conversations(cancellationToken);
        var events = VehicleEventPipeline.Default.Run(new VehicleEventContext(
            frames, conversations, null, VehicleEventContext.DefaultGapThresholdNanoseconds, services), cancellationToken);
        var stories = prescan.DtcStories(cancellationToken);
        var identities = prescan.Identities(cancellationToken);
        return new AiDiagnosticsInput(events, conversations, stories, identities, catalogs);
    }
}

public static partial class AiTraceContextExport
{
    private readonly record struct DiagContext(
        long T0,
        long WinLo,
        long WinHi,
        AiTraceContextOptions Options,
        List<string> Notes,
        CancellationToken CancellationToken = default)
    {
        public double Sec(long ns) => (ns - T0) / 1e9;
        public bool InWindow(long ns) => ns >= WinLo && ns <= WinHi;
        public string Time(long ns) => FormatNumber(Sec(ns));
    }

    private static void WriteE2eSummary(StringBuilder sb, IReadOnlyList<VehicleEvent> e2eEvents, DiagContext c)
    {
        c.CancellationToken.ThrowIfCancellationRequested();
        sb.AppendLine("### E2E / Counter & Checksum summary").AppendLine();
        var ordered = Ordered(e2eEvents).ToList();
        var crcErrors = ordered.Count(e => e.KindId == E2eEventDetector.CrcKind);
        var counterAnomalies = ordered.Count(e => e.KindId is
            E2eEventDetector.CounterJumpKind or E2eEventDetector.CounterRepeatKind or
            E2eEventDetector.InvalidCounterKind or E2eEventDetector.FramesLostKind);
        var timeouts = ordered.Count(e => e.KindId == E2eEventDetector.TimeoutKind);
        var other = ordered.Count - crcErrors - counterAnomalies - timeouts;
        var streams = ordered.Select(e => e.Source).Distinct(StringComparer.Ordinal).Count();
        sb.AppendLine($"- E2E events in scope: {ordered.Count:N0} across {streams:N0} stream(s) " +
                      $"(CRC errors: {crcErrors:N0}, counter anomalies: {counterAnomalies:N0}, timeouts: {timeouts:N0}, other: {other:N0}).")
          .AppendLine();
        var groups = ordered
            .GroupBy(e => (e.Source, e.KindId), (key, items) => (key.Source, key.KindId, Items: items.ToList()))
            .OrderBy(g => g.Source, StringComparer.Ordinal)
            .ThenBy(g => g.KindId, StringComparer.Ordinal)
            .ToArray();
        sb.AppendLine("| Stream | Kind | Severity | Events | First at s | Frame | Sample description |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var g in groups.Take(c.Options.MaxDiagnosticRows))
        {
            var first = g.Items[0];
            var severity = g.Items.Max(e => e.Severity);
            sb.AppendLine($"| {Md(g.Source)} | {Md(g.KindId)} | {severity} | {g.Items.Count:N0} | " +
                          $"{c.Time(first.TimestampNanoseconds)} | {(first.PrimaryFrameIndex >= 0 ? (first.PrimaryFrameIndex + 1).ToString(Inv) : "-")} | {Md(first.Description)} |");
        }
        sb.AppendLine();
        if (groups.Length > c.Options.MaxDiagnosticRows)
            c.Notes.Add($"E2E summary lists {c.Options.MaxDiagnosticRows} of {groups.Length} stream/kind groups.");
    }

    private static void WriteDiagnostics(StringBuilder sb, AiDiagnosticsInput d, DiagContext c)
    {
        c.CancellationToken.ThrowIfCancellationRequested();
        WriteEventTimeline(sb, d, c);
        c.CancellationToken.ThrowIfCancellationRequested();
        WriteConversationSummary(sb, d, c);
        c.CancellationToken.ThrowIfCancellationRequested();
        WriteDtcStories(sb, d, c);
        c.CancellationToken.ThrowIfCancellationRequested();
        WriteEcuIdentity(sb, d, c);
        c.CancellationToken.ThrowIfCancellationRequested();
        WriteConformanceFindings(sb, d, c);
        c.CancellationToken.ThrowIfCancellationRequested();
        WriteCatalogSummary(sb, d);
    }

    // ------------------------------------------------------------------------------------ vehicle events

    private static string SlotTitle(string detectorId) =>
        string.IsNullOrEmpty(detectorId) ? "Unassigned" : VehicleEventSlots.Find(detectorId)?.Title ?? detectorId;

    private static IOrderedEnumerable<VehicleEvent> Ordered(IEnumerable<VehicleEvent> events) =>
        events.OrderBy(e => e.TimestampNanoseconds).ThenBy(e => e.KindId, StringComparer.Ordinal)
            .ThenBy(e => e.Source, StringComparer.Ordinal).ThenBy(e => e.Description, StringComparer.Ordinal)
            .ThenBy(e => e.PrimaryFrameIndex);

    private static void WriteEventTimeline(StringBuilder sb, AiDiagnosticsInput d, DiagContext c)
    {
        sb.AppendLine("## Vehicle events timeline").AppendLine();
        var events = Ordered(d.Events.Where(e => c.InWindow(e.TimestampNanoseconds))).ToList();
        if (events.Count == 0) { sb.AppendLine("No vehicle events were detected in scope.").AppendLine(); return; }
        sb.AppendLine("Events detected offline from the recorded frames, grouped by detector. Times are seconds from trace start. " +
                      "\"Inferred\" or \"Hypothetical\" events are not direct observations; their description says why. Frame is the 1-based index of the first frame that justifies the event.").AppendLine();

        var slotOrder = VehicleEventSlots.All.Select((s, i) => (s.Id, i)).ToDictionary(x => x.Id, x => x.i, StringComparer.Ordinal);
        var groups = events.GroupBy(e => e.DetectorId ?? "", StringComparer.Ordinal)
            .OrderBy(g => slotOrder.TryGetValue(g.Key, out var i) ? i : int.MaxValue).ThenBy(g => g.Key, StringComparer.Ordinal)
            .ToArray();

        sb.AppendLine("| Detector | Events | Errors | Warnings | Info |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var g in groups)
            sb.AppendLine($"| {Md(SlotTitle(g.Key))} | {g.Count():N0} | {g.Count(e => e.Severity == VehicleEventSeverity.Error):N0} | " +
                          $"{g.Count(e => e.Severity == VehicleEventSeverity.Warning):N0} | {g.Count(e => e.Severity == VehicleEventSeverity.Info):N0} |");
        sb.AppendLine();

        foreach (var g in groups)
        {
            var list = g.ToList();
            sb.AppendLine($"### {Md(SlotTitle(g.Key))}").AppendLine();
            var picked = EvenSample(list, c.Options.MaxDiagnosticRows);
            if (picked.Count < list.Count)
            {
                sb.AppendLine($"SAMPLED evenly: {picked.Count:N0} of {list.Count:N0} events are shown.").AppendLine();
                c.Notes.Add($"Vehicle events ({SlotTitle(g.Key)}) show {picked.Count:N0} of {list.Count:N0} events (evenly sampled, max {c.Options.MaxDiagnosticRows}).");
            }
            sb.AppendLine("| Time s | Severity | Event | Source | Confidence | Description | Frame |");
            sb.AppendLine("|---|---|---|---|---|---|---|");
            foreach (var e in picked)
                sb.AppendLine($"| {c.Time(e.TimestampNanoseconds)} | {e.Severity} | {Md(e.KindId)} | {Md(e.Source)} | {e.Confidence} | {Md(e.Description)} | {(e.PrimaryFrameIndex >= 0 ? (e.PrimaryFrameIndex + 1).ToString(Inv) : "-")} |");
            sb.AppendLine();
        }
    }

    // ------------------------------------------------------------------------------------ conversations

    private static void WriteConversationSummary(StringBuilder sb, AiDiagnosticsInput d, DiagContext c)
    {
        sb.AppendLine("## Diagnostic conversations").AppendLine();
        var list = d.Conversations.Where(x => c.InWindow(x.TimestampNanoseconds)).ToList();
        if (list.Count == 0) { sb.AppendLine("No diagnostic conversations (UDS, OBD, J1939 DM) were recognised in scope.").AppendLine(); return; }
        sb.AppendLine($"- Conversations: {list.Count:N0} (a request with its response, or a broadcast message)");
        sb.AppendLine("- Outcomes: " + string.Join(", ", list.GroupBy(x => x.OutcomeKind).OrderBy(g => g.Key)
            .Select(g => $"{g.Key} {g.Count():N0}")));
        sb.AppendLine("- Protocols: " + string.Join(", ", list.GroupBy(x => x.Protocol).OrderBy(g => g.Key)
            .Select(g => $"{g.Key} {g.Count():N0}"))).AppendLine();

        var rows = list.GroupBy(x => (x.Ecu ?? "", x.Protocol, x.Service ?? ""))
            .OrderBy(g => g.Key.Item1, StringComparer.Ordinal).ThenBy(g => g.Key.Protocol).ThenBy(g => g.Key.Item3, StringComparer.Ordinal)
            .ToArray();
        sb.AppendLine("| ECU | Protocol | Service | Count | OK | Negative | No response | Other |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var g in rows.Take(c.Options.MaxDiagnosticRows))
            sb.AppendLine($"| {Md(g.Key.Item1)} | {g.Key.Protocol} | {Md(g.Key.Item3)} | {g.Count():N0} | " +
                          $"{g.Count(x => x.OutcomeKind == ConversationOutcomeKind.Ok):N0} | {g.Count(x => x.OutcomeKind == ConversationOutcomeKind.Negative):N0} | " +
                          $"{g.Count(x => x.OutcomeKind == ConversationOutcomeKind.NoResponse):N0} | " +
                          $"{g.Count(x => x.OutcomeKind is not (ConversationOutcomeKind.Ok or ConversationOutcomeKind.Negative or ConversationOutcomeKind.NoResponse)):N0} |");
        sb.AppendLine();
        if (rows.Length > c.Options.MaxDiagnosticRows)
            c.Notes.Add($"Conversation summary lists {c.Options.MaxDiagnosticRows} of {rows.Length} ECU/service groups.");

        var nrcs = list.Where(x => x.NegativeResponseCode is not null)
            .GroupBy(x => (x.NegativeResponseCode!.Value, x.NegativeResponseName ?? "")).OrderBy(g => g.Key.Item1).ToArray();
        if (nrcs.Length > 0)
        {
            sb.AppendLine("| NRC | Name | Count | ECUs |");
            sb.AppendLine("|---|---|---|---|");
            foreach (var g in nrcs)
                sb.AppendLine($"| 0x{g.Key.Item1:X2} | {Md(g.Key.Item2)} | {g.Count():N0} | {g.Select(x => x.Ecu).Distinct(StringComparer.Ordinal).Count():N0} |");
            sb.AppendLine();
        }

        var notable = list.Where(x => x.OutcomeKind != ConversationOutcomeKind.Ok)
            .OrderBy(x => x.TimestampNanoseconds).ThenBy(x => x.Sequence).ToList();
        if (notable.Count > 0)
        {
            var picked = EvenSample(notable, c.Options.MaxDiagnosticRows);
            sb.AppendLine(picked.Count < notable.Count
                ? $"Conversations that were not OK (SAMPLED evenly: {picked.Count:N0} of {notable.Count:N0}):"
                : "Conversations that were not OK:").AppendLine();
            if (picked.Count < notable.Count)
                c.Notes.Add($"Not-OK conversation list shows {picked.Count:N0} of {notable.Count:N0} (evenly sampled).");
            var withCatalog = picked.Any(x => x.CatalogText.Length > 0);
            sb.AppendLine(withCatalog ? "| Time s | ECU | Service | Subject | Outcome | Catalog reading |" : "| Time s | ECU | Service | Subject | Outcome |");
            sb.AppendLine(withCatalog ? "|---|---|---|---|---|---|" : "|---|---|---|---|---|");
            foreach (var x in picked)
                sb.AppendLine($"| {c.Time(x.TimestampNanoseconds)} | {Md(x.Ecu)} | {Md(x.Service)} | {Md(x.Subject)} | {Md(x.OutcomeText)} |" +
                              (withCatalog ? $" {Md(CatalogReading(x, c.Options))} |" : ""));
            sb.AppendLine();
        }
        WriteCatalogReadings(sb, list, c);
    }

    /// <summary>The names, decoded values, NRC meanings and session / security-level names that the loaded CDD/ODX files
    /// gave to the conversations, each item tagged with its source. Omitted without a catalog.</summary>
    /// <summary>The catalog reading of a conversation. With identifier redaction on, the decoded value of an identification
    /// DID (0xF180-0xF19F: VIN, serial numbers) is replaced, whatever name the catalog gives the field.</summary>
    internal static string CatalogReading(DiagnosticConversation x, AiTraceContextOptions o) =>
        CatalogReading(x, o.RedactIdentifiers);

    internal static string CatalogReading(DiagnosticConversation x, bool redactIdentifiers) =>
        CatalogReading(x.CatalogText, redactIdentifiers);

    internal static string CatalogReading(string text, bool redactIdentifiers)
    {
        if (!redactIdentifiers || !text.Contains("DID 0xF18", StringComparison.Ordinal) && !text.Contains("DID 0xF19", StringComparison.Ordinal))
            return text;
        return System.Text.RegularExpressions.Regex.Replace(
            text, @" = [^\u00B7\[]*?(?= \[source:| \u00B7|$)", " = [redacted]",
            RegexOptions.None, TimeSpan.FromSeconds(1));
    }

    private static void WriteCatalogReadings(StringBuilder sb, IReadOnlyList<DiagnosticConversation> list, DiagContext c)
    {
        var groups = list.Where(x => x.CatalogText.Length > 0)
            .GroupBy(x => CatalogReading(x, c.Options), StringComparer.Ordinal)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).ToArray();
        if (groups.Length == 0) return;
        sb.AppendLine("Catalog-sourced interpretation (from the loaded CDD/ODX files; every item carries its source tag, and an item tagged ISO comes from ISO 14229, not from a catalog):").AppendLine();
        sb.AppendLine("| Count | First at s | Interpretation |");
        sb.AppendLine("|---|---|---|");
        foreach (var g in groups.Take(c.Options.MaxDiagnosticRows))
            sb.AppendLine($"| {g.Count():N0} | {c.Time(g.Min(x => x.TimestampNanoseconds))} | {Md(g.Key)} |");
        sb.AppendLine();
        if (groups.Length > c.Options.MaxDiagnosticRows)
            c.Notes.Add($"Catalog interpretation lists {c.Options.MaxDiagnosticRows} of {groups.Length} distinct readings.");
        var jobs = list.SelectMany(x => x.PossibleJobs).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (jobs.Length > 0)
            sb.AppendLine("- Possible ECU jobs (observed service sequences equal their declared sequence; not proof that a tester ran them) [source: ODX]: "
                          + string.Join(", ", jobs.Take(20).Select(Md))).AppendLine();
    }

    // ------------------------------------------------------------------------------------ DTC stories

    private static void WriteDtcStories(StringBuilder sb, AiDiagnosticsInput d, DiagContext c)
    {
        sb.AppendLine("## DTC stories").AppendLine();
        var stories = d.DtcStories.Where(s => s.LastSeenNanoseconds >= c.WinLo && s.FirstSeenNanoseconds <= c.WinHi)
            .OrderBy(s => s.FirstSeenNanoseconds).ThenBy(s => s.Ecu, StringComparer.Ordinal)
            .ThenBy(s => s.CodeText, StringComparer.Ordinal).ThenBy(s => s.Protocol).ToList();
        if (stories.Count == 0) { sb.AppendLine("No diagnostic trouble codes were read or cleared in scope.").AppendLine(); return; }
        sb.AppendLine("What the trace shows about each DTC of each ECU. \"Cleared\" means a clear command was acknowledged, not that the fault is gone.").AppendLine();
        if (stories.Count > c.Options.MaxDtcStories)
            c.Notes.Add($"DTC stories list {c.Options.MaxDtcStories} of {stories.Count} DTCs (earliest first).");
        var catalogInterpreter = d.Catalogs.Count > 0 ? new CatalogUdsInterpreter(d.Catalogs) : null;
        foreach (var s in stories.Take(c.Options.MaxDtcStories))
        {
            sb.AppendLine($"### {Md(s.CodeText)} on {Md(s.Ecu)} ({(s.Protocol == DtcProtocol.Kwp ? "KWP2000" : s.Protocol.ToString())})").AppendLine();
            sb.AppendLine($"- Summary: {Md(s.Summary)}");
            if (s.Protocol == DtcProtocol.Uds && catalogInterpreter?.DtcText(s.Code) is { IsCatalog: true } dtcText)
                sb.AppendLine($"- Catalog description: {Md(dtcText.Tagged)}");
            sb.AppendLine($"- First seen: {c.Time(s.FirstSeenNanoseconds)} s; last seen: {c.Time(s.LastSeenNanoseconds)} s");
            if (s.LastStatus is { } status) sb.AppendLine($"- Last reported status byte: 0x{status:X2}");
            sb.AppendLine();
            sb.AppendLine("| Time s | Step | Detail | Frame |");
            sb.AppendLine("|---|---|---|---|");
            const int maxSteps = 12;
            foreach (var step in s.Steps.OrderBy(x => x.TimestampNanoseconds).Take(maxSteps))
                sb.AppendLine($"| {c.Time(step.TimestampNanoseconds)} | {step.Kind} | {Md(step.Text)} | {(step.FrameIndices.Count > 0 ? (step.FrameIndices[0] + 1).ToString(Inv) : "-")} |");
            sb.AppendLine();
            if (s.Steps.Count > maxSteps)
                c.Notes.Add($"DTC {s.CodeText} on {s.Ecu}: {maxSteps} of {s.Steps.Count} steps listed.");
        }
    }

    // ------------------------------------------------------------------------------------ ECU identity

    private static void WriteEcuIdentity(StringBuilder sb, AiDiagnosticsInput d, DiagContext c)
    {
        sb.AppendLine("## ECU identity").AppendLine();
        if (d.EcuIdentities.Count == 0) { sb.AppendLine("No identification DIDs (0xF180-0xF19F) were read in the trace.").AppendLine(); return; }
        sb.AppendLine(c.Options.RedactIdentifiers
            ? $"Identification values read with service 0x22. Redaction is ON: a VIN keeps only its last {VinKeep(c.Options)} characters and serial-number-like values are replaced by [redacted serial]."
            : "Identification values read with service 0x22. Redaction is OFF: this section may contain a VIN and serial numbers; review before sharing.").AppendLine();
        sb.AppendLine("| ECU | DID | Name | Value | Reads | Note |");
        sb.AppendLine("|---|---|---|---|---|---|");
        var catalogInterpreter = d.Catalogs.Count > 0 ? new CatalogUdsInterpreter(d.Catalogs) : null;
        foreach (var ecu in d.EcuIdentities.OrderBy(e => e.Channel).ThenBy(e => e.ResponseIdentifier).ThenBy(e => e.IsExtended))
            foreach (var entry in ecu.Entries.Values.OrderBy(e => e.Did))
            {
                var values = string.Join("; ", entry.Values.Select(v => IdentityText(v, c.Options)));
                var note = entry.Changed ? $"Value changed between reads ({entry.Values.Count} distinct values)" : "";
                var name = catalogInterpreter?.DidName(entry.Did) is { IsCatalog: true } named
                    ? named.Tagged : entry.Name;
                sb.AppendLine($"| {Md(ecu.Label)} | 0x{entry.Did:X4} | {Md(name)} | {Md(values)} | {entry.ReadCount:N0} | {Md(note)} |");
            }
        sb.AppendLine();
    }

    private static int VinKeep(AiTraceContextOptions o) => Math.Clamp(o.VinVisibleCharacters, 0, 17);

    private static string IdentityText(StandardDidValue v, AiTraceContextOptions o)
    {
        var text = v.Text ?? "";
        if (!o.RedactIdentifiers) return text;
        if (o.Redactor is { } redactor) return redactor.RedactIdentifier(v.Did, v.Name ?? "", text, v.IsSensitive);
        if (v.Did == StandardDidTable.Vin || LooksLikeVin(text)) return MaskKeepingEnd(text, VinKeep(o));
        if (v.IsSensitive || (v.Name ?? "").Contains("serial", StringComparison.OrdinalIgnoreCase) ||
            (v.Encoding == StandardDidEncoding.Ascii && LooksLikeSerial(text)))
            return "[redacted serial]";
        return text;
    }

    /// <summary>Mask character of masked VINs. A bullet is not a Markdown special character, so <see cref="Md"/> never
    /// escapes it (an asterisk would show up as <c>\*</c> in tables).</summary>
    public const char MaskCharacter = '\u2022';

    public static string MaskKeepingEnd(string text, int keep)
    {
        text = text.Trim();
        if (text.Length == 0) return text;
        keep = Math.Min(keep, text.Length > 6 ? text.Length - 1 : 0);
        return new string(MaskCharacter, text.Length - keep) + text[^keep..];
    }

    private static readonly Regex VinPattern = new(
        "(?<![A-Za-z0-9])(?=[A-HJ-NPR-Z0-9]*[0-9])(?=[A-HJ-NPR-Z0-9]*[A-Z])[A-HJ-NPR-Z0-9]{17}(?![A-Za-z0-9])",
        RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(5));

    public static bool LooksLikeVin(string text) => VinPattern.IsMatch((text ?? "").Trim()) && text!.Trim().Length == 17;

    /// <summary>An ASCII value that is one alphanumeric token of 8+ characters mixing letters and digits (4+ digits).</summary>
    public static bool LooksLikeSerial(string text)
    {
        var t = (text ?? "").Trim();
        if (t.Length < 8 || t.Length > 40) return false;
        int digits = 0, letters = 0;
        foreach (var ch in t)
        {
            if (ch is >= '0' and <= '9') digits++;
            else if (char.IsAsciiLetter(ch)) letters++;
            else if (ch != '-') return false;
        }
        return digits >= 4 && letters >= 2;
    }

    /// <summary>Masks every VIN-shaped token of the document, keeping its last characters.</summary>
    internal static string RedactVins(string document, AiTraceContextOptions options)
    {
        var keep = VinKeep(options);
        return VinPattern.Replace(document, m => new string(MaskCharacter, 17 - keep) + m.Value[^keep..]);
    }

    // ------------------------------------------------------------------------------------ conformance

    private static void WriteConformanceFindings(StringBuilder sb, AiDiagnosticsInput d, DiagContext c)
    {
        sb.AppendLine("## Conformance findings").AppendLine();
        sb.AppendLine("Structural observations of the recorded traffic against UDS (ISO 14229), ISO-TP (ISO 15765-2) and the loaded CDD/ODX specification. " +
                      "Each finding cites frames; it describes what the trace shows and is not a verdict on the ECU. Count is the number of reported findings of that rule.").AppendLine();
        var inScope = d.Events.Where(e => c.InWindow(e.TimestampNanoseconds)).ToList();
        (string Slot, string Title, string? Absent)[] parts =
        [
            (VehicleEventSlots.UdsConformance, "UDS protocol conformance", null),
            (VehicleEventSlots.IsoTpConformance, "ISO-TP transport conformance", null),
            (VehicleEventSlots.SpecConformance, "Specification conformance (CDD/ODX)",
                d.Catalogs.Count == 0 ? "No CDD/ODX catalog was loaded, so the specification was not checked." : null)
        ];
        foreach (var (slot, title, absent) in parts)
        {
            sb.AppendLine($"### {title}").AppendLine();
            var findings = inScope.Where(e => e.DetectorId == slot).ToList();
            if (findings.Count == 0)
            {
                sb.AppendLine(absent ?? "No findings.").AppendLine();
                continue;
            }
            sb.AppendLine("| Rule | Severity | Count | First at s | Frame | First finding |");
            sb.AppendLine("|---|---|---|---|---|---|");
            var groups = findings.GroupBy(e => e.KindId, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).ToArray();
            foreach (var g in groups.Take(c.Options.MaxDiagnosticRows))
            {
                var first = Ordered(g).First();
                var rule = g.Key[(g.Key.LastIndexOf('.') + 1)..].ToUpperInvariant();
                var severity = g.Max(e => e.Severity);
                sb.AppendLine($"| {Md(rule)} | {severity} | {g.Count():N0} | {c.Time(first.TimestampNanoseconds)} | {(first.PrimaryFrameIndex >= 0 ? (first.PrimaryFrameIndex + 1).ToString(Inv) : "-")} | {Md(first.Description)} |");
            }
            sb.AppendLine();
            if (groups.Length > c.Options.MaxDiagnosticRows)
                c.Notes.Add($"{title}: {c.Options.MaxDiagnosticRows} of {groups.Length} rules are listed.");
        }
    }

    // ------------------------------------------------------------------------------------ catalogs

    private static void WriteCatalogSummary(StringBuilder sb, AiDiagnosticsInput d)
    {
        sb.AppendLine("## Diagnostic catalogs (CDD/ODX)").AppendLine();
        if (d.Catalogs.Count == 0) { sb.AppendLine("No CDD/ODX diagnostic description was loaded.").AppendLine(); return; }
        sb.AppendLine("Names and counts only; no file paths and no catalog contents are included.").AppendLine();
        sb.AppendLine("| Name | Kind | ECU | DIDs | DTCs | Routines | Services | Connections | Variants | Sessions | Security levels |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var cat in d.Catalogs.OrderBy(x => x.Name, StringComparer.Ordinal).ThenBy(x => x.Ecu, StringComparer.Ordinal))
            sb.AppendLine($"| {Md(FileNameOnly(cat.Name))} | {CatalogKind(cat.SourcePath)} | {Md(cat.Ecu)} | {cat.Parameters.Count:N0} | {cat.DtcDefinitions.Count:N0} | " +
                          $"{cat.RoutineDefinitions.Count:N0} | {cat.ServiceDefinitions.Count:N0} | {cat.ConnectionDefinitions.Count:N0} | " +
                          $"{cat.VariantDefinitions.Count:N0} | {cat.SessionDefinitions.Count:N0} | {cat.SecurityLevelDefinitions.Count:N0} |");
        sb.AppendLine();
    }

    private static string CatalogKind(string? sourcePath)
    {
        var ext = Path.GetExtension(FileNameOnly(sourcePath ?? "")).ToLowerInvariant();
        return ext switch
        {
            ".cdd" => "CDD",
            ".odx" or ".pdx" or ".odx-d" or ".odx-c" or ".odx-e" or ".odx-v" or ".odx-f" => "ODX",
            _ => "unknown"
        };
    }
}
