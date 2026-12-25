using RbgCanInsight.App.Localization;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Analysis.Reports;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.App.Common;
using RbgCanInsight.Correlation;
using RbgCanInsight.Dbc;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using RbgCanInsight.TraceIO.Demo;
using RbgCanInsight.TraceIO.Doip;
using RbgCanInsight.TraceIO.Sessions;

namespace RbgCanInsight.App.ViewModels;

public sealed partial class MainViewModel
{
    private void WriteAnalysisReport(string path, byte[]? screenshot,
        SignalTriggerReport? evaluatedTrigger, SignalTriggerRule? triggerRule,
        SignalTriggerSequenceReport? sequenceReport, DbcValueExplorerReport? rawValueReport,
        IReadOnlyList<StatisticsRowViewModel> statisticsRows, string statisticsScope,
        string statisticsSummary)
    {
        // The in-memory trace was decoded from the original captured source.
        // An export-time hash alone could belong to a replaced file.
        var traceSourceSha256 = _traceSourceFingerprint?.VerifyUnchangedFile() == true
            ? _traceSourceFingerprint.Sha256
            : null;
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        WriteReportEntry(archive, "summary.md", BuildReportSummary(statisticsScope, statisticsSummary));
        var diagnosticModel = BuildDiagnosticReportModel();
        var diagnosticHtml = HtmlReportWriter.Write(diagnosticModel);
        WriteReportEntry(archive, "report.html", diagnosticHtml);
        // Source-file health evidence is captured at import time, before
        // chronological sorting and before any DBC interpretation.
        WriteReportEntry(archive, "trace-import-health.json",
            JsonSerializer.Serialize(_traceImportHealth, new JsonSerializerOptions { WriteIndented = true }));
        WriteReportEntry(archive, "trace-import-channels.csv", BuildCsv([
            new("Channel", ImportChannelRows.Select(row => row.ChannelText).ToArray()),
            new("AcceptedFrames", ImportChannelRows.Select(row => row.Frames.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("CanFdFrames", ImportChannelRows.Select(row => row.CanFdFrames.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("RemoteFrames", ImportChannelRows.Select(row => row.RemoteFrames.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("ErrorFrames", ImportChannelRows.Select(row => row.ErrorFrames.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("OutOfOrderTimestamps", ImportChannelRows.Select(row => row.OutOfOrderTimestamps.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray())
        ]));
        WriteReportEntry(archive, "trace-import-issues.csv", BuildCsv([
            new("Severity", ImportIssueRows.Select(row => row.Severity.ToString()).ToArray()),
            new("Code", ImportIssueRows.Select(row => row.Code).ToArray()),
            new("Explanation", ImportIssueRows.Select(row => row.Explanation).ToArray()),
            new("PhysicalLine", ImportIssueRows.Select(row => row.LineNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "").ToArray()),
            new("TopLevelByteOffset", ImportIssueRows.Select(row => row.ByteOffset?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "").ToArray())
        ]));
        WriteReportEntry(archive, "statistics.csv", BuildCsv([
            new("Scope", statisticsRows.Select(_ => statisticsScope).ToArray()),
            new("LoggerOrScope", statisticsRows.Select(row => row.SourceName).ToArray()),
            new("Channel", statisticsRows.Select(row => row.Channel.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("ID", statisticsRows.Select(row => row.Identifier).ToArray()),
            new("ECU", statisticsRows.Select(row => row.Ecu).ToArray()),
            new("Message", statisticsRows.Select(row => row.MessageName).ToArray()),
            new("Frames", statisticsRows.Select(row => row.FrameCount.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("Rate", statisticsRows.Select(row => row.RateText).ToArray()),
            new("AvgPeriodMs", statisticsRows.Select(row => row.AveragePeriodMs.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("StdDevPeriodMs", statisticsRows.Select(row => row.Row.StdDevPeriodMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("BurstCount", statisticsRows.Select(row => row.BurstCount.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray())
        ]));
        WriteReportEntry(archive, "dbc-cycle-timing.csv", BuildCsv([
            new("Database", CycleTiming.Rows.Select(row => row.Database).ToArray()),
            new("CANChannel", CycleTiming.Rows.Select(row => row.Channel.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("CANIdentifier", CycleTiming.Rows.Select(row => row.Identifier).ToArray()),
            new("Message", CycleTiming.Rows.Select(row => row.Message).ToArray()),
            new("Transmitter", CycleTiming.Rows.Select(row => row.Transmitter).ToArray()),
            new("NominalPeriodMs", CycleTiming.Rows.Select(row => row.NominalMs.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("ObservedFrames", CycleTiming.Rows.Select(row => row.Frames.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("ObservedMeanMs", CycleTiming.Rows.Select(row => row.MeanMs).ToArray()),
            new("Deviation", CycleTiming.Rows.Select(row => row.DeviationText).ToArray()),
            new("ObservedMinMaxMs", CycleTiming.Rows.Select(row => row.MinMaxMs).ToArray()),
            new("StandardDeviationMs", CycleTiming.Rows.Select(row => row.StdDevMs).ToArray()),
            new("EarlyGapCount", CycleTiming.Rows.Select(row => row.EarlyGaps.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("LateGapCount", CycleTiming.Rows.Select(row => row.LateGaps.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("Assessment", CycleTiming.Rows.Select(row => row.Status).ToArray()),
            new("EvidenceLimitations", CycleTiming.Rows.Select(row => row.Detail).ToArray())
        ]));
        WriteReportEntry(archive, "dbc-cycle-gap-evidence.csv", BuildCsv([
            new("Database", CycleTiming.Incidents.Select(row => row.Database).ToArray()),
            new("CANChannel", CycleTiming.Incidents.Select(row => row.Channel.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("CANIdentifier", CycleTiming.Incidents.Select(row => row.Identifier).ToArray()),
            new("Message", CycleTiming.Incidents.Select(row => row.Message).ToArray()),
            new("TimestampSeconds", CycleTiming.Incidents.Select(row => row.TimestampSeconds.ToString("F6", System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("SourceFrameNumber", CycleTiming.Incidents.Select(row => row.FrameNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("GapMs", CycleTiming.Incidents.Select(row => row.GapMs.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("NominalPeriodMs", CycleTiming.Incidents.Select(row => row.NominalMs.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("GapRatio", CycleTiming.Incidents.Select(row => row.Ratio).ToArray()),
            new("Interpretation", CycleTiming.Incidents.Select(row => row.Note).ToArray())
        ]));
        WriteReportEntry(archive, "trace-health.csv", BuildCsv([
            new("TimeS", TraceHealthRows.Select(row => row.TimeText).ToArray()),
            new("Severity", TraceHealthRows.Select(row => row.Severity).ToArray()),
            new("Channel", TraceHealthRows.Select(row => row.Channel.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("ID", TraceHealthRows.Select(row => row.Identifier).ToArray()),
            new("ECU", TraceHealthRows.Select(row => row.Ecu).ToArray()),
            new("Message", TraceHealthRows.Select(row => row.MessageName).ToArray()),
            new("GapMs", TraceHealthRows.Select(row => row.GapText).ToArray()),
            new("AveragePeriodMs", TraceHealthRows.Select(row => row.AveragePeriodText).ToArray()),
            new("GapRatio", TraceHealthRows.Select(row => row.GapRatioText).ToArray()),
            new("EstimatedMissingFrames", TraceHealthRows.Select(row => row.EstimatedMissingFrames.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("Finding", TraceHealthRows.Select(row => row.Finding).ToArray())
        ]));
        WriteReportEntry(archive, "analysis-manifest.json", BuildReportManifest(traceSourceSha256));

        // UDS source evidence is keyed by the immutable original source-order
        // sequence, NOT a filter/replay row. Explicitly report any row limit.
        const int MaxExportedEvidenceFrames = 25000;
        var triggerSourceFrames = evaluatedTrigger?.Events
            .SelectMany(row => new[] { row.PreviousFrameIndex, row.CurrentFrameIndex })
            ?? Enumerable.Empty<int>();
        var sequenceSourceFrames = sequenceReport?.Events.SelectMany(row => new[]
        {
            row.First.PreviousFrameIndex, row.First.CurrentFrameIndex,
            row.Second.PreviousFrameIndex, row.Second.CurrentFrameIndex
        }) ?? Enumerable.Empty<int>();
        var rawValueSourceFrames = rawValueReport?.RawCodes.SelectMany(row =>
            new[] { row.FirstSourceFrameIndex, row.LastSourceFrameIndex })
            ?? Enumerable.Empty<int>();
        var evidenceIndices = Uds.AllRows
            .SelectMany(row => row.Transaction.FrameIndices)
            .Concat(triggerSourceFrames)
            .Concat(sequenceSourceFrames)
            .Concat(rawValueSourceFrames)
            .Where(index => index >= 0 && index < _frames.Count)
            .Distinct().OrderBy(index => index).ToArray();
        var evidence = evidenceIndices.Take(MaxExportedEvidenceFrames)
            .Select(index => new { Index = index, Frame = _frames[index] }).ToArray();
        WriteReportEntry(archive, "frame-evidence.csv", BuildCsv([
            new("SourceFrameIndex0", evidence.Select(row =>
                row.Index.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("OriginalSourceSequence", evidence.Select(row =>
                row.Frame.Sequence.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("CANChannel", evidence.Select(row =>
                row.Frame.Channel.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("CANIdentifierHex", evidence.Select(row =>
                $"0x{row.Frame.Identifier:X8}").ToArray()),
            new("ArbitrationFormat", evidence.Select(row =>
                row.Frame.IsExtended ? "Extended29" : "Standard11").ToArray()),
            new("TimestampNanoseconds", evidence.Select(row =>
                row.Frame.TimestampNanoseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("StableEvidenceId", evidence.Select(row =>
                traceSourceSha256 is not null && row.Frame.Sequence > 0
                    ? FrameEvidenceIdentity.FromFrame(traceSourceSha256, row.Frame).Token
                    : string.Empty).ToArray())
        ]));
        WriteReportEntry(archive, "frame-evidence-coverage.json",
            JsonSerializer.Serialize(new
            {
                schema = FrameEvidenceIdentity.Version,
                sourceSha256 = traceSourceSha256,
                sourceFrameReferences = evidenceIndices.Length,
                rowsExported = evidence.Length,
                rowsOmitted = evidenceIndices.Length - evidence.Length,
                includesUdsTriggerSequenceAndRawCodeSourceFrames = true,
                stableIdsAvailable = traceSourceSha256 is not null &&
                    evidence.All(row => row.Frame.Sequence > 0),
                warning = traceSourceSha256 is null
                    ? "Source unavailable or changed since import; stable frame IDs omitted."
                    : evidenceIndices.Length > evidence.Length
                        ? "Some UDS source frames omitted by the bounded export."
                        : (string?)null
            }, new JsonSerializerOptions { WriteIndented = true }));
        // Source-declared named-state transitions, not inferred ECU switch
        // instants. Export the observation uncertainty and source frames.
        var transitions = _stateTransitionReport;
        WriteReportEntry(archive, "signal-state-transitions.csv", BuildCsv([
            new("SignalKey", transitions.Transitions.Select(row => row.SignalKey).ToArray()),
            new("Message", transitions.Transitions.Select(row => row.Message).ToArray()),
            new("Signal", transitions.Transitions.Select(row => row.Signal).ToArray()),
            new("PreviousNamedState", transitions.Transitions.Select(row => row.PreviousDeclaredState).ToArray()),
            new("CurrentNamedState", transitions.Transitions.Select(row => row.CurrentDeclaredState).ToArray()),
            new("LastPreviousObservationNs", transitions.Transitions.Select(row =>
                row.LastPreviousObservationNanoseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("FirstCurrentObservationNs", transitions.Transitions.Select(row =>
                row.FirstCurrentObservationNanoseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("PreviousFrameIndex0", transitions.Transitions.Select(row =>
                row.PreviousSourceFrameIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("CurrentFrameIndex0", transitions.Transitions.Select(row =>
                row.CurrentSourceFrameIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("PreviousStateObservedSpanNs", transitions.Transitions.Select(row =>
                row.PreviousStateObservedSpanNanoseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("TransitionTimeUncertaintyNs", transitions.Transitions.Select(row =>
                row.TransitionTimeUncertaintyNanoseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray())
        ]));
        WriteReportEntry(archive, "signal-state-transition-coverage.json",
            JsonSerializer.Serialize(new
            {
                totalTransitions = transitions.TotalTransitions,
                rowsExported = transitions.Transitions.Count,
                rowsOmitted = transitions.OmittedTransitions,
                unsupportedOrAmbiguousSignals = transitions.UnsupportedOrAmbiguousSignals,
                interpretation = "Transition is first observed at the new-state frame. " +
                    "Dwell lower bound comes from repeated previous-state samples. " +
                    "Actual ECU switching instant within the observation gap is unknown."
            }, new JsonSerializerOptions { WriteIndented = true }));
        // Declared network roles and uniquely observed physical CAN matches.
        var network = _networkMatrixReport;
        WriteReportEntry(archive, "dbc-network-matrix.csv", BuildCsv([
            new("DBC", network.Rows.Select(row => row.Database).ToArray()),
            new("CANIdentifier", network.Rows.Select(row => row.IdentifierText).ToArray()),
            new("CANChannel", network.Rows.Select(row => row.ChannelText).ToArray()),
            new("Message", network.Rows.Select(row => row.Message).ToArray()),
            new("DeclaredTX", network.Rows.Select(row => row.DeclaredTransmitter).ToArray()),
            new("DeclaredRX", network.Rows.Select(row => row.DeclaredReceivers).ToArray()),
            new("Dlc", network.Rows.Select(row =>
                row.DeclaredDlc.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("Signals", network.Rows.Select(row =>
                row.SignalCount.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("ObservedFrames", network.Rows.Select(row =>
                row.ObservedFrames.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("ObservedAveragePeriodMs", network.Rows.Select(row => row.PeriodText).ToArray()),
            new("PossibleJ1939Pgn", network.Rows.Select(row => row.PgnText).ToArray()),
            new("AttributionEvidence", network.Rows.Select(row => row.Evidence).ToArray())
        ]));
        WriteReportEntry(archive, "dbc-network-matrix-issues.csv", BuildCsv([
            new("CANChannel", network.Issues.Select(row =>
                (row.Channel + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("CANIdentifier", network.Issues.Select(row => row.IdentifierText).ToArray()),
            new("RecordedFrames", network.Issues.Select(row =>
                row.RecordedFrames.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("IssueCode", network.Issues.Select(row => row.Code).ToArray()),
            new("Explanation", network.Issues.Select(row => row.Explanation).ToArray())
        ]));
        WriteReportEntry(archive, "dbc-network-matrix-coverage.json",
            JsonSerializer.Serialize(new
            {
                definedMessages = network.DefinedMessages,
                uniquelyMappedFrames = network.UniquelyMappedFrames,
                unassignedOrAmbiguousFrames = network.UnattributedFrames,
                totalIdentityIssues = network.TotalIssueCount,
                detailedIssuesExported = network.Issues.Count,
                detailedIssuesOmitted = network.OmittedIssues,
                note = "Declared DBC transmitters and receivers are not independently proven " +
                    "physical ECU identities. PGN matching remains a possible interpretation."
            }, new JsonSerializerOptions { WriteIndented = true }));
        var triggerEvents = evaluatedTrigger?.Events ?? [];
        WriteReportEntry(archive, "signal-trigger-evidence.csv", BuildCsv([
            new("SignalKey", triggerEvents.Select(row => row.SignalKey).ToArray()),
            new("Mode", triggerEvents.Select(_ => triggerRule?.Mode.ToString() ?? "").ToArray()),
            new("PreviousSourceFrameIndex0", triggerEvents.Select(row =>
                row.PreviousFrameIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("CurrentSourceFrameIndex0", triggerEvents.Select(row =>
                row.CurrentFrameIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("LastPreviousObservationNs", triggerEvents.Select(row =>
                row.PreviousTimestampNanoseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("FirstCurrentObservationNs", triggerEvents.Select(row =>
                row.CurrentTimestampNanoseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("PreviousPhysical", triggerEvents.Select(row =>
                row.PreviousPhysicalValue.ToString("G17", System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("CurrentPhysical", triggerEvents.Select(row =>
                row.CurrentPhysicalValue.ToString("G17", System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("PreviousDeclaredState", triggerEvents.Select(row => row.PreviousNamedState ?? "").ToArray()),
            new("CurrentDeclaredState", triggerEvents.Select(row => row.CurrentNamedState ?? "").ToArray()),
            new("TransitionTimeUncertaintyNs", triggerEvents.Select(row =>
                row.UncertaintyNanoseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray())
        ]));
        WriteReportEntry(archive, "signal-trigger-coverage.json",
            JsonSerializer.Serialize(new
            {
                evaluated = evaluatedTrigger is not null,
                signalKey = evaluatedTrigger?.SignalKey,
                mode = triggerRule?.Mode.ToString(),
                threshold = triggerRule?.Threshold,
                changeTolerance = triggerRule?.ChangeTolerance,
                namedState = triggerRule?.NamedState,
                minimumEventSeparationNs = triggerRule?.MinimumEventSeparationNanoseconds,
                matchedEvents = evaluatedTrigger?.MatchedEvents ?? 0,
                retainedEvents = triggerEvents.Count,
                suppressedBySeparation = evaluatedTrigger?.SuppressedBySeparation ?? 0,
                omittedEvents = evaluatedTrigger?.OmittedEvents ?? 0,
                warning = evaluatedTrigger?.Warning,
                interpretation = "Offline observations only. Source frame pairs bound an unknown actual ECU event instant."
            }, new JsonSerializerOptions { WriteIndented = true }));

        // Export only the explicitly evaluated, bounded pair list. Source
        // context is represented as timestamp windows; the full CAN payload
        // is never cloned into ZIP files without an analyst choosing a trace
        // export. Every pair retains both predecessor/current source frames.
        var pairs = sequenceReport?.Events ?? [];
        WriteReportEntry(archive, "signal-sequence-evidence.csv", BuildCsv([
            new("FirstSignalKey", pairs.Select(row => row.First.SignalKey).ToArray()),
            new("SecondSignalKey", pairs.Select(row => row.Second.SignalKey).ToArray()),
            new("FirstPriorFrameIndex0", pairs.Select(row =>
                row.First.PreviousFrameIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("FirstMatchFrameIndex0", pairs.Select(row =>
                row.First.CurrentFrameIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("SecondPriorFrameIndex0", pairs.Select(row =>
                row.Second.PreviousFrameIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("SecondMatchFrameIndex0", pairs.Select(row =>
                row.Second.CurrentFrameIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("FirstObservedNs", pairs.Select(row =>
                row.FirstObservationNanoseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("SecondObservedNs", pairs.Select(row =>
                row.SecondObservationNanoseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("ObservedDelayNs", pairs.Select(row =>
                row.ObservedDelayNanoseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("ContextStartNs", pairs.Select(row =>
                row.ContextStartNanoseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("ContextEndNs", pairs.Select(row =>
                row.ContextEndNanoseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray())
        ]));
        WriteReportEntry(archive, "signal-sequence-coverage.json",
            JsonSerializer.Serialize(new
            {
                evaluated = sequenceReport is not null,
                firstSignalKey = sequenceReport?.Rule.First.SignalKey,
                secondSignalKey = sequenceReport?.Rule.Second.SignalKey,
                firstMode = sequenceReport?.Rule.First.Mode.ToString(),
                secondMode = sequenceReport?.Rule.Second.Mode.ToString(),
                sequenceMode = sequenceReport?.Rule.Mode.ToString(),
                minObservedDelayNs = sequenceReport?.Rule.MinObservedDelayNanoseconds,
                maxObservedDelayNs = sequenceReport?.Rule.MaxObservedDelayNanoseconds,
                preContextNs = sequenceReport?.Rule.PreContextNanoseconds,
                postContextNs = sequenceReport?.Rule.PostContextNanoseconds,
                firstInputMatched = sequenceReport?.FirstInputMatches ?? 0,
                secondInputMatched = sequenceReport?.SecondInputMatches ?? 0,
                firstInputOmitted = sequenceReport?.FirstInputOmitted ?? 0,
                secondInputOmitted = sequenceReport?.SecondInputOmitted ?? 0,
                retainedInputPairs = sequenceReport?.MatchedPairs ?? 0,
                detailedPairsExported = pairs.Count,
                detailedPairsOmitted = sequenceReport?.OmittedPairs ?? 0,
                completeEvidence = sequenceReport?.IsComplete == true,
                firstInputWarning = sequenceReport?.FirstWarning,
                secondInputWarning = sequenceReport?.SecondWarning,
                interpretation = "Two measured CAN trigger observations, not a proven " +
                    "instantaneous ECU transition. Context is an inclusive timestamp " +
                    "window; full frame payloads are not duplicated in this package."
            }, new JsonSerializerOptions { WriteIndented = true }));
        // Export only the user-requested, bounded histogram and its source
        // indices. Never suggest that an untracked distinct code was absent.
        var rawCodeRows = rawValueReport?.RawCodes ?? [];
        WriteReportEntry(archive, "dbc-observed-raw-codes.csv", BuildCsv([
            new("SignalKey", rawCodeRows.Select(_ => rawValueReport?.TimelineKey ?? "").ToArray()),
            new("ExactRaw", rawCodeRows.Select(row => row.ExactRaw).ToArray()),
            new("RawHex", rawCodeRows.Select(row => row.HexRaw).ToArray()),
            new("DeclaredMeaning", rawCodeRows.Select(row => row.DeclaredMeaning ?? "").ToArray()),
            new("ObservedCount", rawCodeRows.Select(row =>
                row.ObservedCount.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("FirstSourceFrameIndex0", rawCodeRows.Select(row =>
                row.FirstSourceFrameIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("LastSourceFrameIndex0", rawCodeRows.Select(row =>
                row.LastSourceFrameIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("FirstObservedNanoseconds", rawCodeRows.Select(row =>
                row.FirstTimestampNanoseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("LastObservedNanoseconds", rawCodeRows.Select(row =>
                row.LastTimestampNanoseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray())
        ]));
        WriteReportEntry(archive, "dbc-observed-raw-coverage.json",
            JsonSerializer.Serialize(new
            {
                evaluated = rawValueReport is not null,
                signalKey = rawValueReport?.TimelineKey,
                exactRawDomain = rawValueReport?.RawDomain,
                dbcDeclaredPhysicalRange = rawValueReport?.DeclaredPhysicalRange,
                observedSamples = rawValueReport?.ObservedSamples ?? 0,
                namedCodesDeclared = rawValueReport?.DeclaredNamedCodes ?? 0,
                observedUnknownRawCodes = rawValueReport?.ObservedUnknownRawCodes ?? 0,
                observedOutsideDeclaredPhysicalRange =
                    rawValueReport?.ObservedOutsideDeclaredPhysicalRange ?? 0,
                observedNotExactlyRepresentableInDouble =
                    rawValueReport?.ObservedWithoutExactDoubleRawRepresentation ?? 0,
                distinctRawCodesTracked = rawCodeRows.Count,
                observationsWithUntrackedDistinctRawCode =
                    rawValueReport?.UntrackedSamplesDueToDistinctLimit ?? 0,
                observationsWithoutUsableSourceFrame =
                    rawValueReport?.UnavailableOriginalFrames ?? 0,
                isFloatingPoint = rawValueReport?.IsFloatingPoint ?? false,
                warning = rawValueReport?.Warning,
                note = "Raw histogram is source-frame based; DBC VAL_ names are declarations, " +
                    "not facts inferred from vehicle behavior. Untracked distinct raw codes " +
                    "are not silently treated as absent."
            }, new JsonSerializerOptions { WriteIndented = true }));
        WriteReportEntry(archive, "top-movers.csv", BuildCsv([
            new("ECU", TopMovers.Select(row => row.Ecu).ToArray()),
            new("Message", TopMovers.Select(row => row.MessageName).ToArray()),
            new("Signal", TopMovers.Select(row => row.SignalName).ToArray()),
            new("Changes", TopMovers.Select(row => row.ChangeCount.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("Amplitude", TopMovers.Select(row => row.AmplitudeText).ToArray())
        ]));
        WriteReportEntry(archive, "dbc-coverage.csv", BuildCsv([
            new("DBC", DbcDatabases.Select(row => row.FileName).ToArray()),
            new("Path", DbcDatabases.Select(row => row.Path).ToArray()),
            new("Messages", DbcDatabases.Select(row => row.MessageCount.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("Signals", DbcDatabases.Select(row => row.SignalCount.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("Coverage", DbcDatabases.Select(row => row.CoverageText).ToArray())
        ]));
        WriteReportEntry(archive, "unmatched-ids.csv", BuildCsv([
            new("Channel", UnmatchedIdentifiers.Select(row => row.Channel.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("ID", UnmatchedIdentifiers.Select(row => row.Identifier).ToArray()),
            new("Frames", UnmatchedIdentifiers.Select(row => row.FrameCount.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("Hint", UnmatchedIdentifiers.Select(row => row.Hint).ToArray())
        ]));
        WriteReportEntry(archive, "watch-list.csv", BuildCsv([
            new("ECU", WatchSignals.Select(row => row.Ecu).ToArray()),
            new("Message", WatchSignals.Select(row => row.Message).ToArray()),
            new("Signal", WatchSignals.Select(row => row.Signal).ToArray()),
            new("ValueAtCursor", WatchSignals.Select(row => row.ValueText).ToArray()),
            new("SampleTime", WatchSignals.Select(row => row.TimeText).ToArray())
        ]));
        WriteReportEntry(archive, "mapping.csv", BuildCsv([
            new("DID", Mapping.Rows.Select(row => row.DidHex).ToArray()),
            new("Parameter", Mapping.Rows.Select(row => row.Name).ToArray()),
            new("ECU", Mapping.Rows.Select(row => row.Ecu).ToArray()),
            new("Candidate", Mapping.Rows.Select(row => row.CandidateText).ToArray()),
            new("AssociationIndicator", Mapping.Rows.Select(row => row.ConfidenceText).ToArray()),
            new("CandidateMatchScore", Mapping.Rows.Select(row => row.CandidateScoreText).ToArray()),
            new("ReviewWarning", Mapping.Rows.Select(row => row.ReviewWarning).ToArray()),
            new("DidDefinitionFingerprint", Mapping.Rows.Select(row =>
                MappingDefinitionFingerprint.ForDid(row.Did)).ToArray()),
            new("CanSignalFingerprint", Mapping.Rows.Select(row => row.ActiveCandidate is { } candidate
                ? MappingDefinitionFingerprint.ForSignal(candidate.Database,
                    candidate.Message, candidate.Signal)
                : string.Empty).ToArray()),
            new("Status", Mapping.Rows.Select(row => row.StatusText).ToArray()),
            new("Reason", Mapping.Rows.Select(row => row.ReasonText).ToArray())
        ]));
        WriteReportEntry(archive, "diagnostic-analysis.json", BuildDiagnosticReportJson());
        WriteReportEntry(archive, "offline-findings.csv", BuildCsv([
            new("Severity", Uds.FindingRows.Select(row => row.SeverityText).ToArray()),
            new("Category", Uds.FindingRows.Select(row => row.Category).ToArray()),
            new("TimeS", Uds.FindingRows.Select(row => row.TimeText).ToArray()),
            new("ECU", Uds.FindingRows.Select(row => row.Ecu).ToArray()),
            new("Finding", Uds.FindingRows.Select(row => row.Title).ToArray()),
            new("Evidence", Uds.FindingRows.Select(row => row.Details).ToArray()),
            new("Frames", Uds.FindingRows.Select(row => row.FramesText).ToArray())
        ]));
        WriteReportEntry(archive, "diagnostic-sequence.csv", BuildCsv([
            new("Sequence", Uds.SequenceRows.Select(row => row.Sequence.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("TimeS", Uds.SequenceRows.Select(row => row.TimeText).ToArray()),
            new("Phase", Uds.SequenceRows.Select(row => row.Category).ToArray()),
            new("ECU", Uds.SequenceRows.Select(row => row.Ecu).ToArray()),
            new("Service", Uds.SequenceRows.Select(row => row.Service).ToArray()),
            new("Operation", Uds.SequenceRows.Select(row => row.Operation).ToArray()),
            new("Outcome", Uds.SequenceRows.Select(row => row.Outcome).ToArray()),
            new("State", Uds.SequenceRows.Select(row => row.State).ToArray())
        ]));
        WriteReportEntry(archive, "ecu-snapshot.csv", BuildCsv([
            new("ECU", Uds.EcuSnapshotRows.Select(row => row.Ecu).ToArray()),
            new("DID", Uds.EcuSnapshotRows.Select(row => row.DidText).ToArray()),
            new("Parameter", Uds.EcuSnapshotRows.Select(row => row.Parameter).ToArray()),
            new("RecordedValue", Uds.EcuSnapshotRows.Select(row => row.PhysicalValue).ToArray()),
            new("TimeS", Uds.EcuSnapshotRows.Select(row => row.TimeText).ToArray()),
            new("Quality", Uds.EcuSnapshotRows.Select(row => row.Quality).ToArray())
        ]));
        WriteReportEntry(archive, "diagnostic-catalog-coverage.csv", BuildCsv([
            new("Entity", Uds.CatalogCoverageRows.Select(row => row.Entity).ToArray()),
            new("Defined", Uds.CatalogCoverageRows.Select(row => row.Defined.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("Observed", Uds.CatalogCoverageRows.Select(row => row.Observed.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("Resolved", Uds.CatalogCoverageRows.Select(row => row.Resolved.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("Unknown", Uds.CatalogCoverageRows.Select(row => row.Unknown.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("Coverage", Uds.CatalogCoverageRows.Select(row => row.CoverageText).ToArray()),
            new("ObservedButUnresolved", Uds.CatalogCoverageRows.Select(row => row.UnknownText).ToArray())
        ]));
        WriteReportEntry(archive, "uds-transactions.csv", BuildCsv([
            new("Sequence", Uds.AllRows.Select(row => row.Sequence).ToArray()),
            new("TimeS", Uds.AllRows.Select(row => row.TimeText).ToArray()),
            new("Channel", Uds.AllRows.Select(row => row.ChannelText).ToArray()),
            new("Direction", Uds.AllRows.Select(row => row.DirectionText).ToArray()),
            new("Endpoint", Uds.AllRows.Select(row => row.EndpointText).ToArray()),
            new("Service", Uds.AllRows.Select(row => row.ServiceText).ToArray()),
            new("Object", Uds.AllRows.Select(row => row.ObjectText).ToArray()),
            new("Request", Uds.AllRows.Select(row => row.RequestText).ToArray()),
            new("Outcome", Uds.AllRows.Select(row => row.OutcomeText).ToArray()),
            new("Response", Uds.AllRows.Select(row => row.ResponseText).ToArray()),
            new("ResponseTime", Uds.AllRows.Select(row => row.DurationText).ToArray()),
            new("Frames", Uds.AllRows.Select(row => row.FrameIndicesText).ToArray()),
            new("Quality", Uds.AllRows.Select(row => row.QualityText).ToArray())
        ]));
        var specTrace = DiagnosticSpecTraceChecker.Check(
            Uds.AllRows.Select(row => row.Transaction).ToArray(), Mapping.Catalogs);
        WriteReportEntry(archive, "spec-vs-trace.csv", BuildCsv([
            new("Kind", specTrace.Findings.Select(finding => finding.Kind.ToString()).ToArray()),
            new("Identifier", specTrace.Findings.Select(finding => finding.Identifier).ToArray()),
            new("Description", specTrace.Findings.Select(finding => finding.Description).ToArray()),
            new("Occurrences", specTrace.Findings.Select(finding => finding.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("SourceFrames", specTrace.Findings.Select(finding => string.Join(' ', finding.FrameIndices.Select(frame => frame + 1))).ToArray()),
            new("Caveat", specTrace.Findings.Select(finding => finding.Caveat).ToArray()),
            new("Limitations", specTrace.Findings.Select(_ => specTrace.Limitations).ToArray())
        ]));
        var diagnosticSamples = Uds.DidSampleRows.SelectMany(row => row.Samples).ToArray();
        WriteReportEntry(archive, "did-samples.csv", BuildCsv([
            new("DID", diagnosticSamples.Select(sample => $"0x{sample.Did:X4}").ToArray()),
            new("Name", diagnosticSamples.Select(sample => sample.Name).ToArray()),
            new("Field", diagnosticSamples.Select(sample => sample.Field).ToArray()),
            new("TimeS", diagnosticSamples.Select(sample => (sample.TimestampNanoseconds / 1_000_000_000d).ToString("F6", System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("Physical", diagnosticSamples.Select(sample => sample.TextValue).ToArray()),
            new("Unit", diagnosticSamples.Select(sample => sample.Unit).ToArray()),
            new("ECU", diagnosticSamples.Select(sample => sample.Ecu).ToArray()),
            new("Frame", diagnosticSamples.Select(sample => (sample.FrameIndex + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray())
        ]));
        WriteReportEntry(archive, "fault-memory.csv", BuildCsv([
            new("DTC", Uds.FaultRows.Select(row => row.CodeText).ToArray()),
            new("Name", Uds.FaultRows.Select(row => row.Name).ToArray()),
            new("ECU", Uds.FaultRows.Select(row => row.Ecu).ToArray()),
            new("Status", Uds.FaultRows.Select(row => row.CurrentStatusText).ToArray()),
            new("Occurrences", Uds.FaultRows.Select(row => row.Occurrences.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("Cleared", Uds.FaultRows.Select(row => row.WasCleared.ToString()).ToArray()),
            new("Observed", Uds.FaultRows.Select(row => row.DurationText).ToArray())
        ]));
        WriteReportEntry(archive, "routine-analysis.csv", BuildCsv([
            new("Sequence", Uds.RoutineRows.Select(row => row.Sequence.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("Routine", Uds.RoutineRows.Select(row => row.IdentifierText).ToArray()),
            new("Name", Uds.RoutineRows.Select(row => row.Name).ToArray()),
            new("ECU", Uds.RoutineRows.Select(row => row.Ecu).ToArray()),
            new("State", Uds.RoutineRows.Select(row => row.State.ToString()).ToArray()),
            new("DurationMs", Uds.RoutineRows.Select(row => row.DurationMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("RecordedInput", Uds.RoutineRows.Select(row => row.InputSummary).ToArray()),
            new("RecordedResult", Uds.RoutineRows.Select(row => row.ResultSummary).ToArray()),
            new("ResponsePending", Uds.RoutineRows.Select(row => row.ResponsePendingCount.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray())
        ]));
        WriteReportEntry(archive, "uds-can-correlation.csv", BuildCsv([
            new("DID", Uds.CorrelationRows.Select(row => row.DidText).ToArray()),
            new("Parameter", Uds.CorrelationRows.Select(row => row.DidName).ToArray()),
            new("Signal", Uds.CorrelationRows.Select(row => row.SignalText).ToArray()),
            new("Verdict", Uds.CorrelationRows.Select(row => row.Verdict.ToString()).ToArray()),
            new("AssociationConfidence", Uds.CorrelationRows.Select(row => row.AssociationConfidence.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("StatisticalFitScore", Uds.CorrelationRows.Select(row => row.StatisticalFitScore.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("Pairs", Uds.CorrelationRows.Select(row => row.PairCount.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("Coverage", Uds.CorrelationRows.Select(row => row.Coverage.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("LagMs", Uds.CorrelationRows.Select(row => row.LagMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("RSquared", Uds.CorrelationRows.Select(row => row.RSquared.ToString("F5", System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("MAE", Uds.CorrelationRows.Select(row => row.MeanAbsoluteError.ToString("G9", System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("Explanation", Uds.CorrelationRows.Select(row => row.Explanation).ToArray())
        ]));
        WriteReportEntry(archive, "diagnostic-report.pdf", PdfReportWriter.Write(diagnosticModel));
        WriteReportEntry(archive, "diagnostic-report.html", diagnosticHtml);
        WriteReportEntry(archive, "rule-bookmarks.csv", BuildCsv([
            new("Name", Trace.RuleBookmarkPresets.Select(row => row.Name).ToArray()),
            new("Rules", Trace.RuleBookmarkPresets.Select(row => row.Rules.ReplaceLineEndings("; ")).ToArray())
        ]));
        WriteReportEntry(archive, "markers.csv", BuildCsv([
            new("TimeS", Trace.MarkedFrames.Select(marker => (marker.TimestampNanoseconds / 1_000_000_000d).ToString("F6", System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
            new("Category", Trace.MarkedFrames.Select(marker => marker.Category.ToString()).ToArray())
        ]));

        if (screenshot is { Length: > 0 })
        {
            WriteReportEntry(archive, "view-screenshot.png", screenshot);
        }

        if (CompareTraceRows.Count > 0)
        {
            WriteReportEntry(archive, "compare-trace.csv", BuildCsv([
                new("Channel", CompareTraceRows.Select(row => row.Channel.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
                new("ID", CompareTraceRows.Select(row => row.Identifier).ToArray()),
                new("BaseFrames", CompareTraceRows.Select(row => row.BaseFrames.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
                new("CompareFrames", CompareTraceRows.Select(row => row.CompareFrames.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
                new("Delta", CompareTraceRows.Select(row => row.FrameDelta.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
                new("Status", CompareTraceRows.Select(row => row.Status).ToArray())
            ]));
        }

        if (CompareSignalRows.Count > 0)
        {
            WriteReportEntry(archive, "compare-signals.csv", BuildCsv([
                new("ECU", CompareSignalRows.Select(row => row.Ecu).ToArray()),
                new("Message", CompareSignalRows.Select(row => row.Message).ToArray()),
                new("Signal", CompareSignalRows.Select(row => row.Signal).ToArray()),
                new("Unit", CompareSignalRows.Select(row => row.Unit).ToArray()),
                new("BaseSamples", CompareSignalRows.Select(row => row.BaseSamples.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
                new("CompareSamples", CompareSignalRows.Select(row => row.CompareSamples.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
                new("BaseLast", CompareSignalRows.Select(row => row.BaseLast).ToArray()),
                new("CompareLast", CompareSignalRows.Select(row => row.CompareLast).ToArray()),
                new("DeltaLast", CompareSignalRows.Select(row => row.DeltaLast).ToArray()),
                new("BaseRange", CompareSignalRows.Select(row => row.BaseRange).ToArray()),
                new("CompareRange", CompareSignalRows.Select(row => row.CompareRange).ToArray()),
                new("Status", CompareSignalRows.Select(row => row.Status).ToArray())
            ]));
        }
    }

    private string BuildReportSummary(string statisticsScope, string statisticsSummary)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# RBG CAN Insight Analysis Report");
        builder.AppendLine();
        builder.AppendLine($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        builder.AppendLine($"Trace: {TraceName}");
        builder.AppendLine($"Trace summary: {TraceSummary}");
        builder.AppendLine($"Import integrity: {ImportHealthSummary}");
        builder.AppendLine($"DBC summary: {DbcSummary}");
        builder.AppendLine($"Coverage: {DecodeCoverageSummary}");
        builder.AppendLine($"Statistics: {statisticsSummary}");
        builder.AppendLine($"Statistics table scope: {statisticsScope}");
        builder.AppendLine($"Trace health: {TraceHealthSummary}");
        builder.AppendLine($"DBC nominal cycles: {CycleTiming.Summary}");
        builder.AppendLine("DBC cycle thresholds use a ±20% screening heuristic; interval deviations do not prove lost CAN frames.");
        builder.AppendLine($"Mapping: {Mapping.CatalogSummary}");
        builder.AppendLine($"Watch signals: {WatchSignals.Count:N0}");
        builder.AppendLine($"Saved rule sets: {Trace.RuleBookmarkPresets.Count:N0}");
        builder.AppendLine($"Trace markers: {Trace.MarkedFrames.Count:N0}");
        if (CompareTraceRows.Count > 0)
        {
            builder.AppendLine($"Compare: {CompareSummary}");
        }

        builder.AppendLine();
        builder.AppendLine("Included files: report.html, analysis-manifest.json, trace-import-health.json, trace-import-channels.csv, trace-import-issues.csv, statistics.csv, trace-health.csv, dbc-cycle-timing.csv, dbc-cycle-gap-evidence.csv, top-movers.csv, dbc-coverage.csv, unmatched-ids.csv, watch-list.csv, mapping.csv, diagnostic-analysis.json, offline-findings.csv, diagnostic-sequence.csv, ecu-snapshot.csv, diagnostic-catalog-coverage.csv, uds-transactions.csv, spec-vs-trace.csv, did-samples.csv, fault-memory.csv, routine-analysis.csv, uds-can-correlation.csv, diagnostic-report.pdf, diagnostic-report.html, rule-bookmarks.csv, markers.csv" +
                           (CompareTraceRows.Count > 0 ? ", compare-trace.csv" : string.Empty) +
                           (CompareSignalRows.Count > 0 ? ", compare-signals.csv" : string.Empty));
        return builder.ToString();
    }

    private string BuildDiagnosticReportJson()
    {
        var model = new
        {
            schema = "rbg-can-insight-diagnostic-analysis/2.0",
            generatedAt = DateTimeOffset.Now,
            readOnly = true,
            summary = Uds.InsightSummary,
            services = Uds.ServiceRows,
            transactions = Uds.AllRows.Select(row => new
            {
                sequence = row.Transaction.Sequence,
                timestampNanoseconds = row.Transaction.StartTimestampNanoseconds,
                endpoint = row.EndpointText,
                serviceId = row.Transaction.Decoded.ServiceId,
                service = row.Transaction.Decoded.ServiceName,
                request = row.RequestText,
                response = row.ResponseText,
                outcome = row.OutcomeText,
                responseTimeMilliseconds = row.Transaction.ResponseTimeMilliseconds,
                frames = row.Transaction.FrameIndices.Select(index => index + 1),
                quality = row.QualityText
            }),
            didSamples = Uds.DidSampleRows.SelectMany(row => row.Samples),
            faults = Uds.FaultRows,
            routines = Uds.RoutineRows,
            findings = Uds.FindingRows.Select(row => new
            {
                severity = row.SeverityText,
                category = row.Category,
                time = row.TimeText,
                row.Ecu,
                title = row.Title,
                evidence = row.Details,
                frames = row.FramesText
            }),
            sequence = Uds.SequenceRows.Select(row => new
            {
                row.Sequence,
                time = row.TimeText,
                phase = row.Category,
                row.Ecu,
                row.Service,
                row.Operation,
                row.Outcome,
                row.State
            }),
            ecuSnapshot = Uds.EcuSnapshotRows.Select(row => new
            {
                row.Ecu,
                did = row.DidText,
                row.Parameter,
                value = row.PhysicalValue,
                time = row.TimeText,
                row.Quality
            }),
            catalogCoverage = Uds.CatalogCoverageRows.Select(row => new
            {
                row.Entity,
                row.Defined,
                row.Observed,
                row.Resolved,
                row.Unknown,
                coverage = row.CoverageText,
                unresolved = row.UnknownText
            }),
            correlations = Uds.CorrelationRows.Select(row => new
            {
                did = row.DidText,
                parameter = row.DidName,
                signal = row.SignalText,
                verdict = row.Verdict.ToString(),
                associationConfidence = row.AssociationConfidence,
                statisticalFitScore = row.StatisticalFitScore,
                row.MetadataConfidence,
                row.ValueConfidence,
                row.PairCount,
                row.Coverage,
                row.LagMilliseconds,
                row.Pearson,
                row.RSquared,
                row.Slope,
                row.Intercept,
                row.MeanAbsoluteError,
                row.RootMeanSquaredError,
                row.Explanation,
                row.Points
            }),
            transportIssues = Uds.TransportIssues
        };
        return JsonSerializer.Serialize(model, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>The format-independent diagnostic report of the loaded analysis; <see cref="HtmlReportWriter"/> and
    /// <see cref="PdfReportWriter"/> render exactly this model.</summary>
    private DiagnosticReportModel BuildDiagnosticReportModel()
    {
        var (input, options) = DiagnosticReportRequest();
        return DiagnosticReportBuilder.Build(input, options);
    }

    private RelayCommand? _exportDtcReportCommand;
    public RelayCommand ExportDtcReportCommand => _exportDtcReportCommand ??= new RelayCommand(ExportDtcReport);

    /// <summary>One file about the trouble codes of the recording, to give to a colleague.</summary>
    private async void ExportDtcReport()
    {
        if (_frames.Count == 0 || !IsDiagnosticSourceCurrent())
        {
            StatusText = "Open a CAN trace and wait for the analysis to finish first.";
            return;
        }
        var dialog = new SeamSaveFileDialog
        {
            Title = UiText.Message("Export DTC report"),
            Filter = "HTML report (*.html)|*.html|PDF report (*.pdf)|*.pdf",
            DefaultExt = ".html",
            AddExtension = true,
            FileName = "dtc-report.html"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var path = dialog.FileName;
            var (input, options) = DiagnosticReportRequest();
            var sources = CurrentTraceSourceIndex;
            input = input with { Signals = _timelines.ToArray(), SourceAt = sources is null ? null : sources.SourceAt };
            options = options with { DtcOnly = true, Title = "RBG CAN Insight DTC report", MaxRowsPerTable = 1000 };
            StatusText = "Writing the DTC report…";
            await Task.Run(() =>
            {
                var model = DiagnosticReportBuilder.Build(input, options);
                if (UiText.IsItalian)
                    model = ReportLocalization.Translate(model,
                        text => UiText.Get(text) is var exact && exact != text ? exact : UiText.Message(text),
                        new ReportWords("it", UiText.Get("msg:Generated {0}"), UiText.Get("msg:Generation time not stamped"),
                            UiText.Get("msg:identifiers redacted"), UiText.Get("msg:Showing {0} of {1} rows."), UiText.Get("msg:Page {0} of {1}")));
                if (Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                    File.WriteAllBytes(path, PdfReportWriter.Write(model));
                else
                    File.WriteAllText(path, HtmlReportWriter.Write(model), new System.Text.UTF8Encoding(true));
            });
            StatusText = $"DTC report written: {Path.GetFileName(path)}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusText = "The DTC report could not be written: " + exception.Message;
        }
    }

    private (DiagnosticReportInput, DiagnosticReportOptions) DiagnosticReportRequest()
    {
        var data = new DiagnosticReportData(_insightConversations, Insight.CurrentReport, Insight.CurrentSpecFindings, Insight.CurrentCatalogs);
        var health = new List<KeyValuePair<string, string>> { new("Summary", ImportHealthSummary) };
        if (PartialLoadBanner.Length > 0) health.Add(new("Partial load", PartialLoadBanner));

        var markers = new List<ProjectMarker>(Trace.MarkedFrames.Count);
        foreach (var (timestampNs, category) in Trace.MarkedFrames)
        {
            var lo = 0;
            var hi = _frames.Count;
            while (lo < hi)
            {
                var mid = lo + (hi - lo) / 2;
                if (_frames[mid].TimestampNanoseconds < timestampNs) lo = mid + 1;
                else hi = mid;
            }
            markers.Add(new ProjectMarker
            {
                FrameIndex = lo,
                TimestampSeconds = timestampNs / 1e9,
                Category = category.ToString(),
                Text = ""
            });
        }

        var annotations = Projects.ProjectSession.Current.Annotations.ToArray();
        var settings = new List<KeyValuePair<string, string>>
        {
            new("DBC databases", _databases.Count == 0
                ? "None"
                : string.Join("; ", _databases.OrderBy(db => db.Name, StringComparer.OrdinalIgnoreCase).Select(db =>
                {
                    var opt = _dbcOptions.GetValueOrDefault(db.Name, new DbcOptionsState(false, 0));
                    var channel = opt.ChannelIndex > 0 ? $"Ch {opt.ChannelIndex}" : "All channels";
                    var pgn = opt.MatchByPgn ? ", PGN" : "";
                    return $"{db.Name} ({channel}{pgn})";
                }))),
            new("J1939 UDS PGNs", J1939UdsPgns.Count == 0 ? "None" : J1939UdsPgnList.Format(J1939UdsPgns)),
            new("Decode coverage", DecodeCoverageSummary)
        };
        if (!string.IsNullOrWhiteSpace(Trace.SearchText)) settings.Add(new("Trace filter", Trace.SearchText));
        if (!string.IsNullOrWhiteSpace(Trace.RuleText)) settings.Add(new("Trace rule filter", Trace.RuleText));

        return (new DiagnosticReportInput(TraceName, _frames, data, health, markers, annotations, settings),
            new DiagnosticReportOptions
            {
                Title = "RBG CAN Insight diagnostic report",
                Redact = Insight.MaskIdentity,
                GeneratedText = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)
            });
    }

    private byte[] BuildDiagnosticReportPdf() => PdfReportWriter.Write(BuildDiagnosticReportModel());

    private string BuildReportManifest(string? traceSourceSha256)
    {
        var assembly = typeof(MainViewModel).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? assembly.GetName().Version?.ToString()
                      ?? "unknown";
        var databases = _databasePaths
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new
            {
                name = pair.Key,
                path = pair.Value,
                sha256 = TryHashFile(pair.Value)
            })
            .ToArray();
        var manifest = new
        {
            product = "RBG CAN Insight",
            version,
            generatedAt = DateTimeOffset.Now,
            trace = new
            {
                name = TraceName,
                path = _tracePath,
                sha256 = traceSourceSha256,
                frameCount = FrameCount,
                summary = TraceSummary,
                health = TraceHealthSummary,
                importHealth = _traceImportHealth is null ? null : new
                {
                    _traceImportHealth.Format,
                    _traceImportHealth.Completed,
                    _traceImportHealth.Frames,
                    _traceImportHealth.RejectedRecords,
                    _traceImportHealth.UnsupportedObjectRecords,
                    _traceImportHealth.OutOfOrderTimestamps,
                    _traceImportHealth.RequiresReview
                }
            },
            databases,
            coverage = DecodeCoverageSummary,
            statisticsRows = _statistics.Count,
            dbcNominalCycle = new
            {
                tolerancePercent = 20d,
                profiles = CycleTiming.Rows.Count,
                lateIntervals = CycleTiming.Rows.Sum(row => (long)row.LateGaps),
                reportedLateGapRows = CycleTiming.Incidents.Count,
                interpretation = CycleTiming.Interpretation
            },
            signalReports = _reports.Count,
            watchSignals = WatchSignals.Count,
            compareTraceRows = CompareTraceRows.Count,
            compareSignalRows = CompareSignalRows.Count,
            filters = new
            {
                traceSearch = Trace.SearchText,
                statisticsSearch = StatisticsSearchText,
                matrixSearch = Matrix.SearchText,
                mappingSearch = Mapping.SearchText
            }
        };

        return JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
    }

    private static string? TryHashFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch
        {
            return null;
        }
    }

    private static string BuildCsv(IReadOnlyList<ExportColumn> columns)
    {
        using var writer = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        writer.WriteLine(string.Join(',', columns.Select(column => EscapeCsv(column.Header))));
        var rows = columns.Count == 0 ? 0 : columns.Max(column => column.Values.Count);
        for (var row = 0; row < rows; row++)
        {
            writer.WriteLine(string.Join(',', columns.Select(column => EscapeCsv(row < column.Values.Count ? column.Values[row] : string.Empty))));
        }

        return writer.ToString();
    }

    private static string EscapeCsv(string value) =>
        value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;

    private static void WriteReportEntry(ZipArchive archive, string name, string content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }

    private static void WriteReportEntry(ZipArchive archive, string name, byte[] content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        stream.Write(content, 0, content.Length);
    }

    private bool MatchesDbcSearch(params string[] values)
    {
        var search = DbcCatalogSearchText.Trim();
        return search.Length == 0 ||
               values.Any(value => value.Contains(search, StringComparison.OrdinalIgnoreCase));
    }

}
