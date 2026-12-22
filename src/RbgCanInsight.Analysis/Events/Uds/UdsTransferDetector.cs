using System.Globalization;
using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis.Events;

/// <summary>U3: flash / download sequences (0x34/0x35, 0x36, 0x37, erase and check routines) as events. Counters, sizes
/// and throughput are reported as observed; nothing says whether the transferred software is valid.</summary>
[VehicleEventDetector(VehicleEventSlots.UdsTransfer)]
public sealed class UdsTransferDetector : IVehicleEventDetector
{
    public const string StartKind = "transfer.start";
    public const string CompletedKind = "transfer.completed";
    public const string AbortedKind = "transfer.aborted";
    public const string IncompleteKind = "transfer.incomplete";
    public const string EraseKind = "transfer.erase";
    public const string CheckKind = "transfer.check";
    public const string FileDeleteKind = "transfer.file.delete";
    public const string FindingPrefix = "transfer.finding.";

    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var transactions = UdsEventInputs.Transactions(context, cancellationToken);
        var report = UdsTransferAnalyzer.Analyze(transactions, cancellationToken);
        var count = context.Frames.Count;
        var events = new List<VehicleEvent>();

        foreach (var session in report.Sessions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var what = session.File is not null
                ? "file transfer"
                : session.Direction == UdsTransferDirection.Download ? "download" : "upload";
            var start = UdsEventInputs.Evidence(session.Steps.FirstOrDefault(s =>
                s.Kind is UdsTransferStepKind.RequestDownload or UdsTransferStepKind.RequestUpload)?.FrameIndices ?? session.FrameIndices, count);
            if (start.Count > 0)
                events.Add(new VehicleEvent(session.StartTimestampNanoseconds, StartKind, VehicleEventCategory.Transfer,
                    VehicleEventSeverity.Info,
                    session.File is { } file
                        ? Fmt($"File {FileWhat(file.Mode)} requested{(string.IsNullOrEmpty(file.Path) ? "" : $" \"{file.Path}\"")}{(session.MemorySize is { } fsz ? $", {fsz} byte(s)" : "")}")
                        : Fmt($"Memory {what} requested{(session.MemoryAddress is { } a ? $" at 0x{a:X}" : "")}{(session.MemorySize is { } sz ? $", {sz} byte(s)" : "")}"),
                    start, session.Ecu));

            foreach (var step in session.Steps.Where(s => s.Kind is UdsTransferStepKind.EraseRoutine or UdsTransferStepKind.CheckRoutine))
            {
                var evidence = UdsEventInputs.Evidence(step.FrameIndices, count);
                if (evidence.Count == 0) continue;
                events.Add(new VehicleEvent(step.TimestampNanoseconds,
                    step.Kind == UdsTransferStepKind.EraseRoutine ? EraseKind : CheckKind, VehicleEventCategory.Transfer,
                    step.Positive ? VehicleEventSeverity.Info : VehicleEventSeverity.Warning,
                    char.ToUpperInvariant(step.Description[0]) + step.Description[1..], evidence, session.Ecu));
            }

            var end = UdsEventInputs.Evidence(
                session.Steps.LastOrDefault(s => s.Kind == UdsTransferStepKind.TransferExit)?.FrameIndices ??
                session.FrameIndices.TakeLast(2).ToArray(), count);
            if (end.Count == 0) end = UdsEventInputs.Evidence(session.FrameIndices, count);
            if (end.Count == 0) continue;
            var summary = Fmt($"{session.AcceptedBlocks} block(s), {session.BytesTransferred} byte(s)") +
                          (session.ThroughputBytesPerSecond is { } tp ? Fmt($", {tp / 1024.0:F1} KiB/s") : "") +
                          (session.Retries > 0 ? Fmt($", {session.Retries} retried") : "") +
                          (session.CounterWraps > 0 ? Fmt($", counter wrapped {session.CounterWraps}x") : "");
            switch (session.Outcome)
            {
                case UdsTransferOutcome.Completed:
                    events.Add(new VehicleEvent(session.EndTimestampNanoseconds, CompletedKind, VehicleEventCategory.Transfer,
                        VehicleEventSeverity.Info, $"Memory {what} completed: {summary}", end, session.Ecu));
                    break;
                case UdsTransferOutcome.Aborted:
                    events.Add(new VehicleEvent(session.EndTimestampNanoseconds, AbortedKind, VehicleEventCategory.Transfer,
                        VehicleEventSeverity.Error, $"Memory {what} aborted: {session.OutcomeReason} ({summary})", end, session.Ecu));
                    break;
                default:
                    events.Add(new VehicleEvent(session.EndTimestampNanoseconds, IncompleteKind, VehicleEventCategory.Transfer,
                        VehicleEventSeverity.Warning, $"Memory {what} not closed: {session.OutcomeReason} ({summary})", end, session.Ecu));
                    break;
            }
        }

        foreach (var op in report.FileOperations)
        {
            var evidence = UdsEventInputs.Evidence(op.FrameIndices, count);
            if (evidence.Count == 0) continue;
            events.Add(new VehicleEvent(op.TimestampNanoseconds, FileDeleteKind, VehicleEventCategory.Transfer,
                op.Positive ? VehicleEventSeverity.Info : VehicleEventSeverity.Warning,
                Fmt($"File delete {(op.Positive ? "accepted" : op.Nrc is { } nrc ? $"refused (NRC 0x{nrc:X2})" : "not answered positively")}{(string.IsNullOrEmpty(op.Path) ? "" : $": \"{op.Path}\"")}"),
                evidence, op.Ecu));
        }

        foreach (var finding in report.Findings)
        {
            if (finding.Rule == UdsTransferAnalyzer.Aborted || finding.Rule == UdsTransferAnalyzer.NoExit) continue;
            var evidence = UdsEventInputs.Evidence(finding.FrameIndices, count);
            if (evidence.Count == 0) continue;
            events.Add(new VehicleEvent(finding.TimestampNanoseconds, FindingPrefix + finding.RuleId.ToLowerInvariant(),
                VehicleEventCategory.Transfer, UdsEventInputs.Map(finding.Severity),
                $"{finding.RuleId} {finding.Rule.Title}: {finding.Message}", evidence, finding.Ecu));
        }
        return events;
    }

    private static string FileWhat(UdsFileMode mode) => mode switch
    {
        UdsFileMode.AddFile => "add", UdsFileMode.ReplaceFile => "replace", UdsFileMode.ReadFile => "read",
        UdsFileMode.ReadDir => "directory listing", UdsFileMode.ResumeFile => "resume", _ => "transfer"
    };

    private static string Fmt(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
