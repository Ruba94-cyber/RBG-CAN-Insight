using System.Globalization;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis.Reports;

/// <summary>Builds the <see cref="DiagnosticReportModel"/> from decoded analyses. Pure and deterministic: the same input
/// yields the same model (ordering is explicit, nothing depends on the clock or the machine).</summary>
public static class DiagnosticReportBuilder
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static string N(long v) => v.ToString("N0", Inv);
    private static string Sec(long ns) => (ns / 1_000_000_000d).ToString("F6", Inv);
    private static string Frame(int index) => index >= 0 ? (index + 1).ToString(Inv) : "-";

    public static DiagnosticReportModel Build(DiagnosticReportInput input, DiagnosticReportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        options ??= new DiagnosticReportOptions();
        var r = options.EffectiveRedactor;
        var limit = options.RowLimit;
        var data = input.Data ?? DiagnosticReportData.Empty;

        ReportTableModel Table(string caption, string[] headers, IEnumerable<string[]> rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var all = rows.ToList();
            var shown = all.Take(limit).Select(row => (IReadOnlyList<string>)row.Select(cell => r.Redact(cell ?? "")).ToArray()).ToArray();
            return new ReportTableModel(caption, headers, shown, all.Count);
        }

        var redacted = options.Redact || options.Redactor is not null;
        var sections = options.DtcOnly ? new List<ReportSection>
        {
            Summary(input, data, options, Table, r),
            Identity(data, Table, r),
            DtcStories(data, Table, compact: true),
            SignalsAroundDtcs(input, data, Table, cancellationToken),
            DtcExchanges(data, Table),
            Appendix(input, options, Table, r)
        } : new List<ReportSection>
        {
            Summary(input, data, options, Table, r),
            Identity(data, Table, r),
            Conversations(data, Table, !ReferenceEquals(r, NullRedactor.Instance)),
            DtcStories(data, Table),
            Events(data, Table),
            Conformance(data, Table, !ReferenceEquals(r, NullRedactor.Instance)),
            Transfers(data, Table),
            Security(data, Table),
            Annotations(input, Table, r),
            Appendix(input, options, Table, r)
        };
        return new DiagnosticReportModel(r.Redact(options.Title), options.GeneratedText ?? "", redacted, sections);
    }

    private delegate ReportTableModel TableFactory(string caption, string[] headers, IEnumerable<string[]> rows);

    private static ReportSection Section(string id, string title, string[] paragraphs, params ReportTableModel[] tables) =>
        new(id, title, paragraphs, tables);

    // ---------------------------------------------------------------------------------------------- summary

    private static ReportSection Summary(DiagnosticReportInput input, DiagnosticReportData data, DiagnosticReportOptions options,
        TableFactory table, IRedactor r)
    {
        var frames = input.Frames;
        var overview = new List<string[]>
        {
            new[] { "Trace", r.Redact(Path.GetFileName(input.TraceName ?? "")) },
            new[] { "Frames", N(frames.Count) }
        };
        if (frames.Count > 0)
        {
            long first = long.MaxValue, last = long.MinValue, errors = 0;
            var channels = new SortedDictionary<int, (long Frames, long Errors)>();
            foreach (var f in frames)
            {
                if (f.TimestampNanoseconds < first) first = f.TimestampNanoseconds;
                if (f.TimestampNanoseconds > last) last = f.TimestampNanoseconds;
                channels.TryGetValue(f.Channel, out var c);
                channels[f.Channel] = (c.Frames + 1, c.Errors + (f.Flags.HasFlag(CanFrameFlags.Error) ? 1 : 0));
                if (f.Flags.HasFlag(CanFrameFlags.Error)) errors++;
            }
            overview.Add(["Time range [s]", $"{Sec(first)} .. {Sec(last)}"]);
            overview.Add(["Duration [s]", ((last - first) / 1e9).ToString("F3", Inv)]);
            overview.Add(["Error frames", N(errors)]);
            overview.Add(["Channels", N(channels.Count)]);
            var channelTable = table("Frames per channel", ["Channel", "Frames", "Error frames"],
                channels.Select(c => new[] { c.Key.ToString(Inv), N(c.Value.Frames), N(c.Value.Errors) }));
            return SummarySection(input, data, overview, table, channelTable);
        }
        return SummarySection(input, data, overview, table, null);
    }

    private static ReportSection SummarySection(DiagnosticReportInput input, DiagnosticReportData data, List<string[]> overview,
        TableFactory table, ReportTableModel? channels)
    {
        var events = data.Insight.Events;
        overview.Add(["Diagnostic conversations", N(data.Conversations.Count)]);
        overview.Add(["Conversations with problems", N(data.Conversations.Count(c => DiagnosticConversationRows.IsProblem(c.OutcomeKind)))]);
        overview.Add(["DTC stories", N(data.Insight.DtcStories.Count)]);
        overview.Add(["Vehicle events (error / warning / info)",
            $"{events.Count(e => e.Severity == VehicleEventSeverity.Error)} / {events.Count(e => e.Severity == VehicleEventSeverity.Warning)} / {events.Count(e => e.Severity == VehicleEventSeverity.Info)}"]);
        overview.Add(["Conformance findings", N(data.Insight.StructuralConformance.Count + data.SpecFindings.Count)]);
        var tables = new List<ReportTableModel> { table("Overview", ["Item", "Value"], overview) };
        if (channels is not null) tables.Add(channels);
        var paragraphs = new List<string>
        {
            "Read-only analysis of the recorded traffic. Nothing in this report was transmitted to a vehicle, and findings describe what the trace shows, not a verdict on an ECU."
        };
        if (input.ImportHealth is { Count: > 0 } health)
            tables.Add(table("Import health", ["Item", "Value"], health.Select(h => new[] { h.Key, h.Value })));
        else
            paragraphs.Add("No import health information was supplied.");
        return Section("summary", "Summary and import health", paragraphs.ToArray(), tables.ToArray());
    }

    // ---------------------------------------------------------------------------------------------- identity

    private static ReportSection Identity(DiagnosticReportData data, TableFactory table, IRedactor r)
    {
        var ids = data.Insight.Identities;
        if (ids.Count == 0)
            return Section("identity", "ECU identity", ["No identification DIDs (0xF180-0xF19F) were read in the trace."]);
        var rows = new List<string[]>();
        foreach (var ecu in ids.OrderBy(e => e.Channel).ThenBy(e => e.ResponseIdentifier).ThenBy(e => e.IsExtended))
            foreach (var entry in ecu.Entries.Values.OrderBy(e => e.Did))
            {
                var values = string.Join("; ", entry.Values.Select(v => r.RedactIdentifier(v.Did, v.Name, v.Text ?? "", v.IsSensitive)));
                rows.Add([ecu.Label, "0x" + entry.Did.ToString("X4", Inv),
                    data.Insight.Catalog.DidText(entry.Did) is { Length: > 0 } catalogName ? catalogName : entry.Name, values, N(entry.ReadCount),
                    entry.Changed ? $"Value changed between reads ({entry.Values.Count} distinct values)" : ""]);
            }
        return Section("identity", "ECU identity", ["Identification values read with service 0x22."],
            table("Identification DIDs", ["ECU", "DID", "Name", "Value", "Reads", "Note"], rows));
    }

    // ---------------------------------------------------------------------------------------------- conversations

    private static ReportSection Conversations(DiagnosticReportData data, TableFactory table, bool redact)
    {
        var list = data.Conversations;
        if (list.Count == 0)
            return Section("conversations", "Diagnostic conversations", ["No diagnostic conversations (UDS, OBD, J1939 DM) were recognised."]);
        var groups = list.GroupBy(x => (Ecu: x.Ecu ?? "", x.Protocol, Service: x.Service ?? ""))
            .OrderBy(g => g.Key.Ecu, StringComparer.Ordinal).ThenBy(g => g.Key.Protocol).ThenBy(g => g.Key.Service, StringComparer.Ordinal);
        var summary = table("By ECU and service", ["ECU", "Protocol", "Service", "Count", "OK", "Negative", "No response", "Other"],
            groups.Select(g => new[]
            {
                g.Key.Ecu, DiagnosticConversationRows.ProtocolName(g.Key.Protocol), g.Key.Service, N(g.Count()),
                N(g.Count(x => x.OutcomeKind == ConversationOutcomeKind.Ok)),
                N(g.Count(x => x.OutcomeKind == ConversationOutcomeKind.Negative)),
                N(g.Count(x => x.OutcomeKind == ConversationOutcomeKind.NoResponse)),
                N(g.Count(x => x.OutcomeKind is not (ConversationOutcomeKind.Ok or ConversationOutcomeKind.Negative or ConversationOutcomeKind.NoResponse)))
            }));
        var notable = table("Conversations that were not OK", ["Time [s]", "ECU", "Service", "Subject", "Outcome", "What it means", "Frame"],
            list.Where(x => x.OutcomeKind != ConversationOutcomeKind.Ok).OrderBy(x => x.TimestampNanoseconds).ThenBy(x => x.Sequence)
                .Select(x => new[] { Sec(x.TimestampNanoseconds), x.Ecu, x.Service, x.Subject, x.OutcomeText, Explanation(x), Frame(x.FrameIndices.Count > 0 ? x.FrameIndices[0] : -1) }));
        var readings = list.Where(x => x.CatalogText.Length > 0)
            .GroupBy(x => AiTraceContextExport.CatalogReading(x, redact), StringComparer.Ordinal)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
        if (readings.Count == 0)
            return Section("conversations", "Diagnostic conversations",
                [$"{N(list.Count)} conversations (a request with its response, or a broadcast message)."], summary, notable);
        // Names, decoded values and NRC meanings of the loaded CDD/ODX files, each item tagged with its source.
        var catalogTable = table("Catalog-sourced interpretation (CDD/ODX; ISO items come from ISO 14229)", ["Count", "First at [s]", "Interpretation"],
            readings.Select(g => new[] { N(g.Count()), Sec(g.Min(x => x.TimestampNanoseconds)), g.Key }));
        return Section("conversations", "Diagnostic conversations",
            [$"{N(list.Count)} conversations (a request with its response, or a broadcast message)."], summary, notable, catalogTable);
    }

    private const int MaxDtcsWithSignals = 30;
    private const int MaxSignalsPerDtc = 10;

    private static ReportSection SignalsAroundDtcs(DiagnosticReportInput input, DiagnosticReportData data, TableFactory table,
        CancellationToken cancellationToken)
    {
        const string title = "Signals around the first report of each DTC";
        if (data.Insight.DtcStories.Count == 0)
            return Section("dtc-signals", title, ["No diagnostic trouble codes, so there is nothing to compare."]);
        if (input.Signals.Count == 0)
            return Section("dtc-signals", title, ["No signals were decoded (no DBC loaded), so changes cannot be listed."]);
        var stories = data.Insight.DtcStories.OrderBy(s => s.FirstSeenNanoseconds).ThenBy(s => s.CodeText, StringComparer.Ordinal).ToList();
        var rows = new List<string[]>();
        foreach (var story in stories.Take(MaxDtcsWithSignals))
        {
            var frame = DtcStoryRow.Build([story])[0].FirstFrameIndex;
            if (frame < 0 || frame >= input.Frames.Count) continue;
            foreach (var hit in NearbySignalChangeFinder.FindAround(input.Signals, input.SourceAt?.Invoke(frame),
                         input.Frames[frame].Channel, story.FirstSeenNanoseconds, maximumResults: MaxSignalsPerDtc,
                         cancellationToken: cancellationToken))
                rows.Add([story.CodeText, story.Ecu, Sec(story.FirstSeenNanoseconds),
                    $"CAN {hit.Timeline.Channel + 1} · {hit.Timeline.Message.Name}.{hit.Timeline.Signal.Name}",
                    $"{hit.Before.Value.ToString("G6", Inv)} -> {hit.After.Value.ToString("G6", Inv)} {hit.Timeline.Signal.Unit}".TrimEnd(),
                    (hit.OffsetNanoseconds / 1e9).ToString("+0.000;-0.000;0.000", Inv), Frame(hit.After.FrameIndex)]);
        }
        var paragraphs = new List<string>
        {
            "Decoded signals that changed value within 5 s of the first report, nearest first. The first report is when the recording first shows the code, which may be later than the fault. A change close in time is not a proven cause."
        };
        if (stories.Count > MaxDtcsWithSignals)
            paragraphs.Add($"Only the first {MaxDtcsWithSignals} of {stories.Count} DTCs are listed.");
        return Section("dtc-signals", title, paragraphs.ToArray(),
            table("Signal changes", ["DTC", "ECU", "First report [s]", "Signal", "Change", "Offset [s]", "Frame"], rows));
    }

    private static ReportSection DtcExchanges(DiagnosticReportData data, TableFactory table)
    {
        const string title = "Diagnostic exchanges about DTCs";
        // J1939 DM broadcasts repeat every second; their history is in the DTC section.
        var list = data.Conversations.Where(c => c.Protocol != RecognitionProtocol.J1939Dm &&
                (c.Service.Contains("DTC", StringComparison.OrdinalIgnoreCase) ||
                 c.Service.Contains("TroubleCodes", StringComparison.OrdinalIgnoreCase) ||
                 c.Service.Contains("DiagnosticInformation", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(c => c.TimestampNanoseconds).ThenBy(c => c.Sequence).ToList();
        if (list.Count == 0)
            return Section("dtc-exchanges", title, ["No request to read or clear DTCs was recorded."]);
        return Section("dtc-exchanges", title, ["Requests to read or clear trouble codes and their answers."],
            table("DTC requests", ["Time [s]", "ECU", "Service", "Subject", "Outcome", "What it means", "Frame"],
                list.Select(c => new[] { Sec(c.TimestampNanoseconds), c.Ecu, c.Service, c.Subject, c.OutcomeText, Explanation(c),
                    Frame(c.FrameIndices.Count > 0 ? c.FrameIndices[0] : -1) })));
    }

    private static string Explanation(DiagnosticConversation c) => string.Join(". ",
        new[] { DiagnosticConversationRows.NrcMeaning(c), DiagnosticConversationRows.PendingText(c) }.Where(t => t.Length > 0));

    // ---------------------------------------------------------------------------------------------- DTC stories

    private static ReportSection DtcStories(DiagnosticReportData data, TableFactory table, bool compact = false)
    {
        var stories = data.Insight.DtcStories;
        if (stories.Count == 0)
            return Section("dtc", "DTC stories", ["No diagnostic trouble codes were read or cleared."]);
        var ordered = stories.OrderBy(s => s.FirstSeenNanoseconds).ThenBy(s => s.Ecu, StringComparer.Ordinal)
            .ThenBy(s => s.CodeText, StringComparer.Ordinal).ThenBy(s => s.Protocol).ToList();
        // Catalog text, or the J1939-73 failure mode of a J1939 code.
        var descriptions = DtcStoryRow.Build(ordered, null, data.Insight.Catalog)
            .ToDictionary(row => row.Story, row => row.DescriptionText, ReferenceEqualityComparer.Instance as IEqualityComparer<DtcStory>);
        var catalog = descriptions.Values.Any(text => text.Length > 0);
        var description = data.Insight.Catalog.IsEmpty ? "Description" : "Catalog description";
        // The DTC report keeps the table narrow enough to print: long texts get a table of their own.
        var headers = new List<string> { "ECU", "DTC", "Protocol", "First seen [s]", "Last seen [s]", "Clears", "Reappeared", "Last status" };
        if (!compact) headers.Add("Summary");
        if (!compact && catalog) headers.Add(description);
        var overview = table("DTCs", headers.ToArray(), ordered.Select(s =>
        {
            var cells = new List<string>
            {
                s.Ecu, s.CodeText, s.Protocol == DtcProtocol.Kwp ? "KWP2000" : s.Protocol.ToString(), Sec(s.FirstSeenNanoseconds),
                Sec(s.LastSeenNanoseconds), N(s.ClearCount), N(s.ReappearCount),
                s.LastStatus is { } st ? "0x" + st.ToString("X2", Inv) : "n/a"
            };
            if (!compact) cells.Add(s.Summary);
            if (!compact && catalog) cells.Add(descriptions[s]);
            return cells.ToArray();
        }));
        var steps = table("DTC lifecycle steps", ["DTC", "ECU", "Time [s]", "Step", "Detail", "Frame"],
            ordered.SelectMany(s => s.Steps.OrderBy(x => x.TimestampNanoseconds).Select(x => new[]
            {
                s.CodeText, s.Ecu, Sec(x.TimestampNanoseconds), x.Kind.ToString(), DtcStoryRow.Parts(x.Text), Frame(x.FrameIndices.Count > 0 ? x.FrameIndices[0] : -1)
            })));
        return Section("dtc", "DTC stories",
            ["What the trace shows about each DTC of each ECU. \"Cleared\" means a clear command was acknowledged, not that the fault is gone."],
            compact && catalog
                ? [overview, table("DTC descriptions", ["DTC", "ECU", description],
                    ordered.Where(s => descriptions[s].Length > 0).Select(s => new[] { s.CodeText, s.Ecu, descriptions[s] })), steps]
                : [overview, steps]);
    }

    // ---------------------------------------------------------------------------------------------- events

    private static string DetectorTitle(string id) =>
        string.IsNullOrEmpty(id) ? "Core" : VehicleEventSlots.Find(id)?.Title ?? id;

    private static ReportSection Events(DiagnosticReportData data, TableFactory table)
    {
        var events = data.Insight.Events;
        if (events.Count == 0)
            return Section("events", "Vehicle events", ["No vehicle events were detected."]);
        var ordered = events.OrderBy(e => e.TimestampNanoseconds).ThenBy(e => e.KindId, StringComparer.Ordinal)
            .ThenBy(e => e.Source, StringComparer.Ordinal).ThenBy(e => e.Description, StringComparer.Ordinal).ThenBy(e => e.PrimaryFrameIndex).ToList();
        var byDetector = table("Events per detector", ["Detector", "Events", "Errors", "Warnings", "Info"],
            ordered.GroupBy(e => e.DetectorId ?? "", StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new[]
            {
                DetectorTitle(g.Key), N(g.Count()), N(g.Count(e => e.Severity == VehicleEventSeverity.Error)),
                N(g.Count(e => e.Severity == VehicleEventSeverity.Warning)), N(g.Count(e => e.Severity == VehicleEventSeverity.Info))
            }));
        var list = table("Event timeline", ["Time [s]", "Severity", "Detector", "Event", "Source", "Confidence", "Description", "Frame"],
            ordered.Select(e => new[]
            {
                Sec(e.TimestampNanoseconds), e.Severity.ToString(), DetectorTitle(e.DetectorId ?? ""), e.KindId, e.Source,
                e.Confidence.ToString(), e.Description, Frame(e.PrimaryFrameIndex)
            }));
        return Section("events", "Vehicle events",
            ["Events detected offline from the recorded frames. \"Inferred\" or \"Hypothetical\" events are not direct observations; their description says why. Frame is the 1-based index of the first frame that justifies the event."],
            byDetector, list);
    }

    // ---------------------------------------------------------------------------------------------- conformance

    private static ReportSection Conformance(DiagnosticReportData data, TableFactory table, bool redact)
    {
        var rows = data.Insight.StructuralConformance.Concat(data.SpecFindings)
            .OrderBy(c => c.Source).ThenBy(c => c.RuleId, StringComparer.Ordinal).ThenBy(c => c.TimestampNanoseconds)
            .ThenBy(c => c.Ecu, StringComparer.Ordinal).ToList();
        var paragraphs = new List<string>
        {
            "Structural observations of the recorded traffic against UDS (ISO 14229), ISO-TP (ISO 15765-2) and the loaded CDD/ODX specification. Each finding cites frames; it describes what the trace shows and is not a verdict on the ECU."
        };
        if (data.Catalogs.Count == 0)
            paragraphs.Add("No CDD/ODX catalog was loaded, so the specification was not checked.");
        if (rows.Count == 0)
        {
            paragraphs.Add("No findings.");
            return Section("conformance", "Conformance findings", paragraphs.ToArray());
        }
        var catalog = !data.Insight.Catalog.IsEmpty;
        var t = table("Findings",
            catalog
                ? ["Source", "Rule", "Severity", "ECU", "Time [s]", "Count", "Frames", "Message", "Catalog reading"]
                : ["Source", "Rule", "Severity", "ECU", "Time [s]", "Count", "Frames", "Message"],
            rows.Select(c => catalog
                ? new[] { c.SourceText, c.RuleGroup, c.SeverityText, c.Ecu, c.TimeText, N(c.Count), c.FirstFramesText, c.Message, AiTraceContextExport.CatalogReading(c.CatalogText, redact) }
                : new[] { c.SourceText, c.RuleGroup, c.SeverityText, c.Ecu, c.TimeText, N(c.Count), c.FirstFramesText, c.Message }));
        return Section("conformance", "Conformance findings", paragraphs.ToArray(), t);
    }

    // ---------------------------------------------------------------------------------------------- flash transfers

    private static ReportSection Transfers(DiagnosticReportData data, TableFactory table)
    {
        var report = data.Insight.Transfers;
        if (report.Sessions.Count == 0 && report.Findings.Count == 0)
            return Section("transfers", "Flash and data transfers", ["No download or upload sequences (UDS 0x34/0x35/0x36/0x37) were recorded."]);
        var sessions = table("Transfers", ["ECU", "Direction", "Start [s]", "End [s]", "Address", "Size", "Blocks", "Retries", "Bytes", "Outcome", "Reason"],
            report.Sessions.OrderBy(s => s.StartTimestampNanoseconds).Select(s => new[]
            {
                s.Ecu, s.Direction.ToString(), Sec(s.StartTimestampNanoseconds), Sec(s.EndTimestampNanoseconds),
                s.MemoryAddress is { } a ? "0x" + a.ToString("X", Inv) : "n/a", s.MemorySize is { } z ? N((long)Math.Min(z, long.MaxValue)) : "n/a",
                N(s.AcceptedBlocks), N(s.Retries), N(s.BytesTransferred), s.Outcome.ToString(), s.OutcomeReason
            }));
        var findings = table("Transfer findings", ["Rule", "Severity", "ECU", "Time [s]", "Message"],
            report.Findings.OrderBy(f => f.TimestampNanoseconds).Select(f => new[]
            {
                f.RuleId, f.Severity.ToString(), f.Ecu, Sec(f.TimestampNanoseconds), f.Message
            }));
        return Section("transfers", "Flash and data transfers",
            ["Counters, sizes and timing are reported as observed, never as a verdict about the transferred software."], sessions, findings);
    }

    // ---------------------------------------------------------------------------------------------- security

    private static ReportSection Security(DiagnosticReportData data, TableFactory table)
    {
        var report = data.Insight.Security;
        if (report.Attempts.Count == 0 && report.Findings.Count == 0)
            return Section("security", "Security access", ["No SecurityAccess (0x27) traffic was recorded."]);
        var summary = table("Per ECU and level", ["ECU", "Level", "Seed requests", "Key attempts", "Unlocks", "Invalid keys", "Lockouts", "Delay refusals", "Max consecutive failures"],
            report.Summaries.OrderBy(s => s.Ecu, StringComparer.Ordinal).ThenBy(s => s.Level).Select(s => new[]
            {
                s.Ecu, s.Level.ToString(Inv), N(s.SeedRequests), N(s.KeyAttempts), N(s.Unlocks), N(s.InvalidKeys), N(s.Lockouts), N(s.DelayRefusals),
                N(s.MaxConsecutiveFailures)
            }));
        var attempts = table("Attempts", ["Time [s]", "ECU", "Level", "Outcome", "Seed length", "Key length", "Consecutive failures"],
            report.Attempts.OrderBy(a => a.SeedTimestampNanoseconds).Select(a => new[]
            {
                Sec(a.SeedTimestampNanoseconds), a.Ecu, a.Level.ToString(Inv), a.Outcome.ToString(), a.SeedLength.ToString(Inv),
                a.KeyLength?.ToString(Inv) ?? "-", a.ConsecutiveFailures.ToString(Inv)
            }));
        var findings = table("Security findings", ["Rule", "Severity", "ECU", "Time [s]", "Message"],
            report.Findings.OrderBy(f => f.TimestampNanoseconds).Select(f => new[] { f.RuleId, f.Severity.ToString(), f.Ecu, Sec(f.TimestampNanoseconds), f.Message }));
        return Section("security", "Security access",
            ["Seeds and keys are never shown: only lengths, outcomes and timing."], summary, attempts, findings);
    }

    // ---------------------------------------------------------------------------------------------- annotations

    private static ReportSection Annotations(DiagnosticReportInput input, TableFactory table, IRedactor r)
    {
        var markers = input.Markers ?? [];
        var notes = input.Annotations ?? [];
        if (markers.Count == 0 && notes.Count == 0)
            return Section("annotations", "Annotations and markers", ["No markers or annotations were attached."]);
        var tables = new List<ReportTableModel>();
        if (markers.Count > 0)
            tables.Add(table("Markers", ["Time [s]", "Frame", "Category", "Text"],
                markers.OrderBy(m => m.TimestampSeconds).ThenBy(m => m.FrameIndex).Select(m => new[]
                {
                    m.TimestampSeconds.ToString("F6", Inv), (m.FrameIndex + 1).ToString(Inv), m.Category ?? "", m.Text ?? ""
                })));
        if (notes.Count > 0)
            tables.Add(table("Annotations", ["Range", "Title", "Note", "Tags", "Author"],
                notes.OrderBy(a => a.StartSeconds ?? double.MaxValue).ThenBy(a => a.Id, StringComparer.Ordinal).Select(a => new[]
                {
                    RangeText(a), a.Title ?? "", a.Note ?? "", string.Join(", ", a.Tags ?? []), r.RedactPerson(a.Author ?? "")
                })));
        return Section("annotations", "Annotations and markers", ["Text written by the analyst; nothing in this section is generated."], tables.ToArray());
    }

    private static string RangeText(ProjectAnnotation a)
    {
        if (a.StartSeconds is { } s)
            return a.EndSeconds is { } e ? $"{s.ToString("F6", Inv)} .. {e.ToString("F6", Inv)} s" : $"{s.ToString("F6", Inv)} s";
        if (a.StartFrame is { } f)
            return a.EndFrame is { } g ? $"frames {f + 1} .. {g + 1}" : $"frame {f + 1}";
        return "";
    }

    // ---------------------------------------------------------------------------------------------- appendix

    private static ReportSection Appendix(DiagnosticReportInput input, DiagnosticReportOptions options, TableFactory table, IRedactor r)
    {
        var settings = new List<string[]>
        {
            new[] { "Redaction", options.Redact || options.Redactor is not null ? "on (VIN, serial numbers, file paths and authors are masked)" : "off" },
            new[] { "Rows per table limit", options.RowLimit.ToString(Inv) }
        };
        foreach (var s in input.Settings ?? [])
            settings.Add([s.Key, s.Value]);
        if (data(input).Catalogs.Count > 0)
            settings.Add(["Diagnostic catalogs", string.Join("; ", data(input).Catalogs.Select(c => $"{Path.GetFileName(c.Name ?? "")} (ECU {c.Ecu})").OrderBy(x => x, StringComparer.Ordinal))]);
        return Section("appendix", "Appendix: settings",
            ["Settings the report was produced with. Tables are limited to the number of rows above; the totals are shown under each table."],
            table("Settings", ["Setting", "Value"], settings));

        static DiagnosticReportData data(DiagnosticReportInput i) => i.Data ?? DiagnosticReportData.Empty;
    }
}
