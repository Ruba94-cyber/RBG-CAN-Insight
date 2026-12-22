using System.Globalization;
using System.Text;
using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Batch;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Analysis.Reports;
using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Cli;

/// <summary>Scripting-oriented commands: decoded diagnostic tables (<c>conversations</c>, <c>events</c>, <c>dtc-story</c>,
/// <c>conformance</c>, <c>identity</c>), <c>--assert</c> checks and the <c>batch</c> runner.</summary>
public static partial class CliCommands
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Resolves <c>--j1939-uds-pgns</c>: absent or <c>auto</c> uses the Probable candidates found in the trace,
    /// <c>none</c> turns J1939 UDS off, otherwise a list of hexadecimal PGNs the analyst confirmed.</summary>
    internal static IReadOnlyList<uint> ResolveJ1939UdsPgns(IReadOnlyList<RbgCanInsight.Domain.CanFrame> frames, Dictionary<string, List<string>> opts)
    {
        var value = opts.TryGetValue("--j1939-uds-pgns", out var v) ? v[0].Trim() : "auto";
        if (value.Equals("none", StringComparison.OrdinalIgnoreCase)) return [];
        if (value.Equals("auto", StringComparison.OrdinalIgnoreCase) || value.Length == 0)
            return J1939UdsRecognizer.Analyze(frames).EffectivePgns;
        var (pgns, errors) = J1939UdsPgnList.Parse(value);
        if (errors.Count > 0) throw new UsageException("--j1939-uds-pgns: " + errors[0]);
        return pgns;
    }

    private static DiagnosticReportData ComputeWithJ1939Uds(LoadedTrace trace, Dictionary<string, List<string>> opts, CancellationToken ct)
    {
        var services = ComposeServices(trace);
        var pgns = ResolveJ1939UdsPgns(trace.Frames, opts);
        if (pgns.Count == 0)
            return DiagnosticReportData.Compute(trace.Frames, trace.Catalogs, services, ct);
        var messages = J1939UdsAdapter.ToIsoTpMessages(J1939TransportAnalyzer.Reassemble(trace.Frames, null), pgns);
        if (messages.Count == 0)
            return DiagnosticReportData.Compute(trace.Frames, trace.Catalogs, services, ct);
        var extraTransactions = UdsTransactionAnalyzer.AnalyzeMessages(messages, trace.Catalogs, ct)
            .Select(t => t with { Endpoint = t.Endpoint with { Ecu = J1939UdsDiagnostics.LabelEcu(t.Endpoint.Ecu) } })
            .ToArray();
        if (extraTransactions.Length == 0)
            return DiagnosticReportData.Compute(trace.Frames, trace.Catalogs, services, ct);
        var prescan = new DiagnosticPrescan(trace.Frames, trace.Catalogs);
        var baseTransactions = prescan.UdsTransactions(ct);
        var baseConversations = prescan.Conversations(ct);
        var extraConversations = DiagnosticConversationBuilder.Build([], extraTransactions, null, ct, null, trace.Catalogs)
            .Select(c => c with { Ecu = J1939UdsDiagnostics.LabelEcu(c.Ecu) })
            .ToArray();
        var mergedConversations = J1939UdsDiagnostics.Merge(baseConversations, extraConversations);
        var mergedTransactions = baseTransactions.Concat(extraTransactions)
            .OrderBy(t => t.StartTimestampNanoseconds)
            .Select((t, i) => t with { Sequence = i + 1 })
            .ToArray();
        var allMessages = IsoTpReassembler.Reassemble(trace.Frames, ct).Concat(messages).ToArray();
        var identities = EcuIdentityBuilder.Build(allMessages);
        var insight = DiagnosticInsightBuilder.Build(trace.Frames, mergedConversations, mergedTransactions,
            services, ct, prescan.ObdTransactions(ct), identities, trace.Catalogs);
        var spec = DiagnosticInsightBuilder.SpecRows(mergedTransactions, trace.Catalogs, ct, insight.Catalog);
        return new DiagnosticReportData(mergedConversations, insight, spec, trace.Catalogs);
    }

    private static async Task<int> WorkflowAsync(string command, string[] rest, TextWriter o, CancellationToken ct)
    {
        var (pos, opts) = Parse(rest, 2, 2,
            ["--dbc", "--catalog", "--project", "--assert", "--steps", "--fail-on", "--redact", "--xlsx", "--j1939-uds-pgns"],
            multi: ["--dbc", "--catalog", "--assert"], flags: ["--steps", "--redact"]);
        if (command != "dtc-story" && opts.ContainsKey("--steps")) throw new UsageException("--steps only applies to 'dtc-story'.");
        if (command != "conformance" && opts.ContainsKey("--fail-on")) throw new UsageException("--fail-on only applies to 'conformance'.");
        if (command is not ("identity" or "conformance") && opts.ContainsKey("--redact")) throw new UsageException("--redact only applies to 'identity' and 'conformance'.");
        if (command != "conformance" && opts.ContainsKey("--xlsx")) throw new UsageException("--xlsx only applies to 'conformance'.");
        var assertions = ParseAssertions(opts);
        var failOn = command == "conformance" && opts.ContainsKey("--fail-on") ? ParseFailOn(opts) : -1;

        var trace = await LoadTraceAsync(pos[0], opts.GetValueOrDefault("--dbc"), opts.GetValueOrDefault("--catalog"),
            opts.TryGetValue("--project", out var pj) ? pj[0] : null, ct);
        var data = ComputeWithJ1939Uds(trace, opts, ct);

        ReportTable table = command switch
        {
            "conversations" => ConversationsTable(data),
            "events" => EventsTable(data),
            "dtc-story" => DtcTable(data, opts.ContainsKey("--steps")),
            "conformance" => ConformanceTable(data),
            _ => IdentityTable(data, opts.ContainsKey("--redact"))
        };
        await WriteTableAsync(pos[1], table, ct);
        var code = 0;
        var extra = "";
        if (command == "conformance" && opts.TryGetValue("--xlsx", out var xlsx))
        {
            var rows = data.Insight.StructuralConformance.Concat(data.SpecFindings)
                .OrderBy(c => c.Source).ThenBy(c => c.RuleId, StringComparer.Ordinal).ThenBy(c => c.TimestampNanoseconds)
                .ThenBy(c => c.Ecu, StringComparer.Ordinal).ToArray();
            ConformanceWorkbookExport.Write(xlsx[0], rows, trace.Catalogs, new ConformanceWorkbookOptions
            {
                Redactor = opts.ContainsKey("--redact") ? new DefaultRedactor() : null,
                TraceName = pos[0]
            });
            extra += $" Workbook with {rows.Length} finding(s) written to {Path.GetFileName(xlsx[0])}.";
        }
        if (failOn >= 0)
        {
            var failing = data.Insight.StructuralConformance.Concat(data.SpecFindings)
                .Count(c => SeverityRank(c.Severity.ToString()) <= failOn);
            if (failing > 0) { code = 1; extra = $" FAIL: {failing} finding(s) at or above the --fail-on level."; }
        }
        await o.WriteLineAsync($"{command}: {table.Rows.Count} rows from {trace.Frames.Count} frames written to {(pos[1] == "-" ? "stdout" : Path.GetFileName(pos[1]))}.{extra}");
        return Math.Max(code, await EvaluateAssertionsAsync(assertions, new TraceMetrics(trace.Frames.Count, data, table.Rows.Count), o));
    }

    private static async Task<int> QueryAsync(string[] rest, TextWriter o, CancellationToken ct)
    {
        var (pos, opts) = Parse(rest, 2, 3, ["--dbc", "--catalog", "--project", "--assert", "--frames", "--j1939-uds-pgns"],
            multi: ["--dbc", "--catalog", "--assert"], flags: ["--frames"]);
        var assertions = ParseAssertions(opts);
        var trace = await LoadTraceAsync(pos[0], opts.GetValueOrDefault("--dbc"), opts.GetValueOrDefault("--catalog"),
            opts.TryGetValue("--project", out var pj) ? pj[0] : null, ct);
        var origin = trace.Frames.Count > 0 ? trace.Frames.Min(f => f.TimestampNanoseconds) : 0;
        var parsed = RbgCanInsight.Analysis.Query.DiagnosticQuery.Parse(pos[1],
            new RbgCanInsight.Analysis.Query.DiagnosticQueryOptions { OriginNanoseconds = origin, Catalogs = trace.Catalogs });
        if (!parsed.IsValid)
        {
            var e = parsed.Errors[0];
            throw new UsageException($"query: {e.Message} (position {e.Position + 1}, \"{pos[1]}\")" +
                (e.Suggestions.Count > 0 ? " Try: " + string.Join(", ", e.Suggestions) : ""));
        }
        var data = ComputeWithJ1939Uds(trace, opts, ct);
        var rows = DiagnosticConversationRows.Build(data.Conversations);
        var matches = parsed.Query!.Filter(rows, ct);
        ReportTable table;
        if (opts.ContainsKey("--frames"))
        {
            table = new ReportTable("Frame", "Time [s]", "Channel", "ID", "Conversation");
            var owner = new Dictionary<int, int>();
            foreach (var m in matches)
                foreach (var f in m.Conversation.FrameIndices) owner.TryAdd(f, m.Sequence);
            foreach (var (index, seq) in owner.OrderBy(k => k.Key))
            {
                if (index < 0 || index >= trace.Frames.Count) continue;
                var f = trace.Frames[index];
                table.Add(index + 1, T(f.TimestampNanoseconds), f.Channel, "0x" + f.Identifier.ToString("X", Inv), seq);
            }
        }
        else
        {
            table = new ReportTable("Seq", "Time [s]", "Protocol", "ECU", "Service", "Subject", "Request", "Response", "NRC", "Timing", "Outcome", "Certainty", "Frame");
            foreach (var r in matches)
                table.Add(r.Sequence, r.TimeText, r.ProtocolText, r.Ecu, r.Service, r.Subject, r.RequestText, r.ResponseText, r.NrcText, r.TimingText,
                    r.OutcomeText, r.Confidence, FrameNo(r.FirstFrameIndex));
        }
        var outPath = pos.Count > 2 ? pos[2] : "-";
        await WriteTableAsync(outPath, table, ct);
        await o.WriteLineAsync($"query: {matches.Count} of {rows.Count} conversation(s) match; {table.Rows.Count} rows written to {(outPath == "-" ? "stdout" : Path.GetFileName(outPath))}.");
        return await EvaluateAssertionsAsync(assertions, new TraceMetrics(trace.Frames.Count, data, table.Rows.Count), o);
    }

    internal static List<AssertionExpression> ParseAssertions(Dictionary<string, List<string>> opts)
    {
        var list = new List<AssertionExpression>();
        foreach (var text in opts.GetValueOrDefault("--assert") ?? [])
        {
            try { list.Add(AssertionExpression.Parse(text)); }
            catch (FormatException ex) { throw new UsageException("--assert: " + ex.Message); }
        }
        return list;
    }

    internal static async Task<int> EvaluateAssertionsAsync(IReadOnlyList<AssertionExpression> assertions, IMetricSource metrics, TextWriter o)
    {
        var code = 0;
        foreach (var a in assertions)
        {
            AssertionOutcome outcome;
            try { outcome = a.Evaluate(metrics); }
            catch (FormatException ex) { throw new UsageException("--assert: " + ex.Message); }
            await o.WriteLineAsync(outcome.Passed ? $"assert PASS: {a.Source}" : $"assert FAIL: {a.Source}: {outcome.Message}");
            if (!outcome.Passed) code = 1;
        }
        return code;
    }

    // ---- tables ----

    private static string T(long ns) => (ns / 1e9).ToString("F6", Inv);
    private static string FrameNo(int index) => index >= 0 ? (index + 1).ToString(Inv) : "";

    internal static ReportTable ConversationsTable(DiagnosticReportData data)
    {
        // The catalog column exists only when a CDD/ODX is loaded, so output without catalogs keeps its shape.
        var catalog = data.Catalogs.Count > 0;
        var table = catalog
            ? new ReportTable("Seq", "Time [s]", "Protocol", "ECU", "Service", "Subject", "Request", "Response", "NRC", "Timing", "Outcome", "Certainty", "Frame", "Catalog reading")
            : new ReportTable("Seq", "Time [s]", "Protocol", "ECU", "Service", "Subject", "Request", "Response", "NRC", "Timing", "Outcome", "Certainty", "Frame");
        foreach (var r in DiagnosticConversationRows.Build(data.Conversations))
        {
            if (catalog)
                table.Add(r.Sequence, r.TimeText, r.ProtocolText, r.Ecu, r.Service, r.Subject, r.RequestText, r.ResponseText, r.NrcText, r.TimingText,
                    r.OutcomeText, r.Confidence, FrameNo(r.FirstFrameIndex), DiagnosticConversationRows.CatalogLine(r));
            else
                table.Add(r.Sequence, r.TimeText, r.ProtocolText, r.Ecu, r.Service, r.Subject, r.RequestText, r.ResponseText, r.NrcText, r.TimingText,
                    r.OutcomeText, r.Confidence, FrameNo(r.FirstFrameIndex));
        }
        return table;
    }

    internal static ReportTable EventsTable(DiagnosticReportData data)
    {
        var catalog = !data.Insight.Catalog.IsEmpty;
        var table = catalog
            ? new ReportTable("Time [s]", "Severity", "Category", "Detector", "Event", "Source", "Confidence", "Description", "Frame", "Catalog reading")
            : new ReportTable("Time [s]", "Severity", "Category", "Detector", "Event", "Source", "Confidence", "Description", "Frame");
        foreach (var e in data.Insight.Events.OrderBy(e => e.TimestampNanoseconds).ThenBy(e => e.KindId, StringComparer.Ordinal)
                     .ThenBy(e => e.Source, StringComparer.Ordinal).ThenBy(e => e.Description, StringComparer.Ordinal).ThenBy(e => e.PrimaryFrameIndex))
        {
            if (catalog)
                table.Add(T(e.TimestampNanoseconds), e.Severity, e.Category, string.IsNullOrEmpty(e.DetectorId) ? "core" : e.DetectorId, e.KindId, e.Source,
                    e.Confidence, e.Description, FrameNo(e.PrimaryFrameIndex), data.Insight.Catalog.ForFrames(e.FrameIndices));
            else
                table.Add(T(e.TimestampNanoseconds), e.Severity, e.Category, string.IsNullOrEmpty(e.DetectorId) ? "core" : e.DetectorId, e.KindId, e.Source,
                    e.Confidence, e.Description, FrameNo(e.PrimaryFrameIndex));
        }
        return table;
    }

    internal static ReportTable DtcTable(DiagnosticReportData data, bool steps)
    {
        var stories = data.Insight.DtcStories.OrderBy(s => s.FirstSeenNanoseconds).ThenBy(s => s.Ecu, StringComparer.Ordinal)
            .ThenBy(s => s.CodeText, StringComparer.Ordinal).ThenBy(s => s.Protocol).ToList();
        if (steps)
        {
            var t = new ReportTable("ECU", "DTC", "Protocol", "Time [s]", "Step", "Status", "Detail", "Frame");
            foreach (var s in stories)
                foreach (var st in s.Steps.OrderBy(x => x.TimestampNanoseconds))
                    t.Add(s.Ecu, s.CodeText, s.Protocol, T(st.TimestampNanoseconds), st.Kind, st.Status is { } b ? "0x" + b.ToString("X2", Inv) : "",
                        st.Text, FrameNo(st.FrameIndices.Count > 0 ? st.FrameIndices[0] : -1));
            return t;
        }
        var catalog = !data.Insight.Catalog.IsEmpty;
        var table = catalog
            ? new ReportTable("ECU", "DTC", "Protocol", "First seen [s]", "Last seen [s]", "Steps", "Clears", "Reappeared", "Last status", "Summary", "Catalog description")
            : new ReportTable("ECU", "DTC", "Protocol", "First seen [s]", "Last seen [s]", "Steps", "Clears", "Reappeared", "Last status", "Summary");
        foreach (var s in stories)
        {
            var status = s.LastStatus is { } b ? "0x" + b.ToString("X2", Inv) : "";
            if (catalog)
                table.Add(s.Ecu, s.CodeText, s.Protocol, T(s.FirstSeenNanoseconds), T(s.LastSeenNanoseconds), s.Steps.Count, s.ClearCount, s.ReappearCount,
                    status, s.Summary, s.Protocol == DtcProtocol.Uds ? data.Insight.Catalog.DtcText(s.Code) : "");
            else
                table.Add(s.Ecu, s.CodeText, s.Protocol, T(s.FirstSeenNanoseconds), T(s.LastSeenNanoseconds), s.Steps.Count, s.ClearCount, s.ReappearCount,
                    status, s.Summary);
        }
        return table;
    }

    internal static ReportTable ConformanceTable(DiagnosticReportData data)
    {
        var catalog = !data.Insight.Catalog.IsEmpty;
        var table = catalog
            ? new ReportTable("Source", "Rule", "Title", "Severity", "ECU", "Time [s]", "Count", "Frames", "Message", "Catalog reading")
            : new ReportTable("Source", "Rule", "Title", "Severity", "ECU", "Time [s]", "Count", "Frames", "Message");
        foreach (var c in data.Insight.StructuralConformance.Concat(data.SpecFindings)
                     .OrderBy(c => c.Source).ThenBy(c => c.RuleId, StringComparer.Ordinal).ThenBy(c => c.TimestampNanoseconds).ThenBy(c => c.Ecu, StringComparer.Ordinal))
        {
            if (catalog)
                table.Add(c.SourceText, c.RuleId, c.RuleTitle, c.SeverityText, c.Ecu, c.TimeText, c.Count, c.FirstFramesText, c.Message, c.CatalogText);
            else
                table.Add(c.SourceText, c.RuleId, c.RuleTitle, c.SeverityText, c.Ecu, c.TimeText, c.Count, c.FirstFramesText, c.Message);
        }
        return table;
    }

    internal static ReportTable IdentityTable(DiagnosticReportData data, bool redact)
    {
        var r = redact ? new DefaultRedactor() : (IRedactor)NullRedactor.Instance;
        var table = new ReportTable("ECU", "DID", "Name", "Value", "Reads", "Changed");
        foreach (var ecu in data.Insight.Identities.OrderBy(e => e.Channel).ThenBy(e => e.ResponseIdentifier).ThenBy(e => e.IsExtended))
            foreach (var entry in ecu.Entries.Values.OrderBy(e => e.Did))
                table.Add(ecu.Label, "0x" + entry.Did.ToString("X4", Inv),
                    data.Insight.Catalog.DidText(entry.Did) is { Length: > 0 } catalogName ? catalogName : entry.Name,
                    string.Join("; ", entry.Values.Select(v => r.RedactIdentifier(v.Did, v.Name, v.Text ?? "", v.IsSensitive))), entry.ReadCount, entry.Changed ? "yes" : "no");
        return table;
    }

    /// <summary>Metrics of <c>--assert</c>: frames.count, rows.count, events.count[(category|severity|kind|detector)],
    /// conversations.count[(outcome|protocol|ECU)], conversations.problems, dtc.count, conformance.count[(severity|rule)],
    /// identity.count, transfers.count, security.count.</summary>
    internal sealed class TraceMetrics(long frames, DiagnosticReportData data, long rows) : IMetricSource
    {
        public double? Get(string metric, string? argument)
        {
            var arg = string.IsNullOrWhiteSpace(argument) ? null : argument;
            bool Is(string? value) => value is not null && string.Equals(value, arg, StringComparison.OrdinalIgnoreCase);
            switch (metric.ToLowerInvariant())
            {
                case "frames.count": return frames;
                case "rows.count": return rows;
                case "events.count":
                    return data.Insight.Events.Count(e => arg is null || Is(e.Category.ToString()) || Is(e.Severity.ToString()) || Is(e.KindId) ||
                                                           Is(e.DetectorId) || Is(VehicleEventSlots.Find(e.DetectorId ?? "")?.Title));
                case "conversations.count":
                    return data.Conversations.Count(c => arg is null || Is(c.OutcomeKind.ToString()) || Is(DiagnosticConversationRows.ProtocolName(c.Protocol)) || Is(c.Ecu));
                case "conversations.problems": return data.Conversations.Count(c => DiagnosticConversationRows.IsProblem(c.OutcomeKind));
                case "dtc.count": return data.Insight.DtcStories.Count(s => arg is null || Is(s.CodeText) || Is(s.Ecu));
                case "conformance.count":
                    return data.Insight.StructuralConformance.Concat(data.SpecFindings).Count(c => arg is null || Is(c.SeverityText) || Is(c.RuleId) || Is(c.SourceText));
                case "identity.count": return data.Insight.Identities.Sum(i => i.Entries.Count);
                case "transfers.count": return data.Insight.Transfers.Sessions.Count;
                case "security.count": return data.Insight.Security.Attempts.Count;
                default: return null;
            }
        }
    }

    // ---- batch ----

    private static async Task<int> BatchAsync(string[] rest, TextWriter o, CancellationToken ct)
    {
        var (pos, opts) = Parse(rest, 1, 1, ["--var", "--summary", "--continue-on-error"], multi: ["--var"], flags: ["--continue-on-error"]);
        if (!File.Exists(pos[0])) throw new FileNotFoundException($"File not found: {Path.GetFileName(pos[0])}");
        var overrides = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var v in opts.GetValueOrDefault("--var") ?? [])
        {
            var eq = v.IndexOf('=');
            if (eq <= 0 || !BatchScriptParser.ValidName(v[..eq])) throw new UsageException($"--var expects name=value, got '{v}'.");
            overrides[v[..eq]] = v[(eq + 1)..];
        }

        // Refused on the file length, before it is read; the parser keeps its own smaller limit on the text.
        RbgCanInsight.DiagData.InputLimits.EnsureWithin(pos[0], "Batch script");
        BatchScript script;
        IReadOnlyList<BatchStep> steps;
        try
        {
            script = BatchScriptParser.Parse(await File.ReadAllTextAsync(pos[0], ct), Path.GetFileName(pos[0]));
            steps = BatchRunner.Resolve(script, overrides, pos[0]);
        }
        catch (BatchScriptException ex) { throw new UsageException($"{Path.GetFileName(pos[0])}: {ex.Message}"); }

        var threads = CliContext.Current?.Threads ?? 1;
        var stopOnError = script.StopOnError && !opts.ContainsKey("--continue-on-error");
        var result = await BatchRunner.RunAsync(script, steps, async (argv, token) =>
        {
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            var exit = await RunAsync(argv.ToArray(), stdout, stderr, token);
            return (exit, (IReadOnlyList<string>)Lines(stdout), (IReadOnlyList<string>)Lines(stderr));
        }, threads, stopOnError, ct);

        foreach (var s in result.Steps)
            await o.WriteLineAsync(s.Skipped ? $"batch: [{s.Index}/{result.Steps.Count}] {s.Name}: skipped" : $"batch: [{s.Index}/{result.Steps.Count}] {s.Name}: exit {s.ExitCode}");
        await o.WriteLineAsync($"batch: {result.Steps.Count} step(s): {result.Passed} ok, {result.Failed} failed, {result.Skipped} skipped.");

        if (opts.TryGetValue("--summary", out var summary))
        {
            var json = BatchRunner.ToJson(result);
            if (summary[0] == "-")
            {
                if (CliContext.Current is { } ctx)
                {
                    ctx.TableToStdout = true;
                    await ctx.RawOut.WriteAsync(json);
                }
            }
            else await File.WriteAllTextAsync(summary[0], json, new UTF8Encoding(false), ct);
        }
        return result.ExitCode;
    }

    private static string[] Lines(StringWriter w) =>
        w.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();
}
