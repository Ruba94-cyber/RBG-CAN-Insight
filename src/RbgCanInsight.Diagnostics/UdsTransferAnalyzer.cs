using System.Globalization;

namespace RbgCanInsight.Diagnostics;

public enum UdsTransferDirection { Download, Upload }

public enum UdsTransferOutcome
{
    /// <summary>RequestTransferExit (0x37) was answered positively.</summary>
    Completed,
    /// <summary>A negative response, a new transfer, a reset or a session change ended the transfer before exit.</summary>
    Aborted,
    /// <summary>The trace ends without exit and without a recorded abort.</summary>
    Incomplete
}

public enum UdsTransferStepKind
{
    Session, Security, CommunicationControl, DtcSetting, Reset, EraseRoutine, CheckRoutine, Routine,
    RequestDownload, RequestUpload, TransferData, TransferExit,
    /// <summary>Appended: a 0x38 delete-file operation (no data transfer).</summary>
    FileOperation
}

/// <summary>One observed step around or inside a transfer. Wording is "observed": nothing is inferred.</summary>
public sealed record UdsTransferStep(
    UdsTransferStepKind Kind, long TimestampNanoseconds, string Description, IReadOnlyList<int> FrameIndices,
    bool Positive);

public sealed record UdsTransferRule(
    string Id, string Title, DiagnosticTimingSeverity DefaultSeverity, string Description);

public sealed record UdsTransferFinding(
    UdsTransferRule Rule, DiagnosticTimingSeverity Severity, string Ecu, string Message,
    long TimestampNanoseconds, IReadOnlyList<int> FrameIndices)
{
    public string RuleId => Rule.Id;
}

/// <summary>One download/upload as seen in the trace: from 0x34/0x35 to 0x37 (or its abort).</summary>
public sealed record UdsTransferSession(
    string Ecu,
    UdsTransferDirection Direction,
    long StartTimestampNanoseconds,
    long EndTimestampNanoseconds,
    ulong? MemoryAddress,
    ulong? MemorySize,
    byte DataFormatIdentifier,
    int? MaxNumberOfBlockLength,
    int AcceptedBlocks,
    int Retries,
    int CounterWraps,
    long BytesTransferred,
    double? ThroughputBytesPerSecond,
    UdsTransferOutcome Outcome,
    string OutcomeReason,
    IReadOnlyList<UdsTransferStep> Steps,
    IReadOnlyList<int> FrameIndices,
    UdsFileTransferInfo? File = null);

/// <summary>A 0x38 operation that moves no data (DeleteFile), reported on its own.</summary>
public sealed record UdsFileOperation(
    string Ecu, long TimestampNanoseconds, UdsFileMode Mode, string? Path, bool Positive, byte? Nrc,
    IReadOnlyList<int> FrameIndices);

public sealed record UdsTransferReport(
    IReadOnlyList<UdsTransferSession> Sessions, IReadOnlyList<UdsTransferFinding> Findings,
    IReadOnlyList<UdsFileOperation>? FileOperations = null)
{
    public IReadOnlyList<UdsFileOperation> FileOperations { get; } = FileOperations ?? [];
}

/// <summary>
/// Reconstructs flash / download sequences: RequestDownload (0x34) or RequestUpload (0x35), the TransferData (0x36)
/// block sequence counter, RequestTransferExit (0x37), the erase / check routines (0x31) and the session, security,
/// communication-control, DTC-setting and reset steps around it. Everything is derived from positive and negative
/// responses recorded in the trace; counters, sizes and timing are reported as observed, never as a verdict about
/// the software that was transferred.
/// </summary>
public static class UdsTransferAnalyzer
{
    public static readonly UdsTransferRule CounterGap = new("TRF-001", "Block sequence counter gap",
        DiagnosticTimingSeverity.Warning,
        "A TransferData request used a blockSequenceCounter other than the expected next value (first 0x01, wrapping 0xFF to 0x00).");
    public static readonly UdsTransferRule DuplicateBlock = new("TRF-002", "Block sent again after a positive response",
        DiagnosticTimingSeverity.Warning, "A blockSequenceCounter that was already accepted was sent again.");
    public static readonly UdsTransferRule BlockTooLong = new("TRF-003", "Block exceeds maxNumberOfBlockLength",
        DiagnosticTimingSeverity.Warning,
        "A TransferData request was longer than the maxNumberOfBlockLength announced in the RequestDownload response.");
    public static readonly UdsTransferRule NoActiveTransfer = new("TRF-004", "TransferData without an active request",
        DiagnosticTimingSeverity.Warning, "TransferData or RequestTransferExit was seen without a preceding positive RequestDownload/Upload.");
    public static readonly UdsTransferRule Aborted = new("TRF-005", "Transfer aborted",
        DiagnosticTimingSeverity.Error, "The transfer ended before RequestTransferExit completed (negative response, reset, session change or a new request).");
    public static readonly UdsTransferRule NoExit = new("TRF-006", "Transfer not closed with RequestTransferExit",
        DiagnosticTimingSeverity.Warning, "The trace ends (or another transfer starts) without a RequestTransferExit.");
    public static readonly UdsTransferRule SizeMismatch = new("TRF-007", "Transferred bytes differ from announced size",
        DiagnosticTimingSeverity.Warning, "The data bytes accepted differ from the memorySize of the request (uncompressed transfers only).");
    public static readonly UdsTransferRule CounterEchoMismatch = new("TRF-008", "Block counter echo mismatch",
        DiagnosticTimingSeverity.Error, "The positive TransferData response did not echo the requested blockSequenceCounter.");
    public static readonly UdsTransferRule PreconditionsNotObserved = new("TRF-009", "Programming preconditions not observed",
        DiagnosticTimingSeverity.Information,
        "No programming session (0x10 0x02) or no successful SecurityAccess was recorded for this ECU before the request; the trace may start mid-sequence.");
    public static readonly UdsTransferRule Retried = new("TRF-010", "Blocks were retried",
        DiagnosticTimingSeverity.Information, "A block was sent again after it was not answered positively.");

    public static readonly IReadOnlyList<UdsTransferRule> Rules =
    [
        CounterGap, DuplicateBlock, BlockTooLong, NoActiveTransfer, Aborted, NoExit, SizeMismatch,
        CounterEchoMismatch, PreconditionsNotObserved, Retried
    ];

    private sealed class Active
    {
        public required string Ecu;
        public required UdsTransferDirection Direction;
        public long Start;
        public long End;
        public ulong? Address, Size;
        public byte Dfi;
        public int? MaxBlock;
        public int Accepted, Retries, Wraps;
        public long Bytes;
        public int? LastAccepted;
        public int? LastFailed;
        public int ExpectedNext = 1;
        public long FirstBlockStart = -1, LastBlockEnd = -1;
        public List<UdsTransferStep> Steps = [];
        public List<int> Frames = [];
        public int DataCount;
        public long DataFirst, DataLast;
        public List<int> DataFrames = [];
        public bool SawProgrammingSession, SawSecurity;
        public string? PendingAbort;
        public UdsFileTransferInfo? File;
    }

    public static UdsTransferReport Analyze(
        IReadOnlyList<DiagnosticTransaction> transactions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        var sessions = new List<UdsTransferSession>();
        var fileOperations = new List<UdsFileOperation>();
        var findings = new List<UdsTransferFinding>();
        var active = new Dictionary<string, Active>(StringComparer.Ordinal);
        // Context before a transfer (per ECU) and steps after the last one.
        var context = new Dictionary<string, List<UdsTransferStep>>(StringComparer.Ordinal);
        var lastClosed = new Dictionary<string, Active>(StringComparer.Ordinal);
        var programming = new HashSet<string>(StringComparer.Ordinal);
        var secured = new HashSet<string>(StringComparer.Ordinal);

        var n = 0;
        foreach (var t in transactions.Where(t => t.Request is { Payload.Length: > 0 })
                     .OrderBy(t => t.StartTimestampNanoseconds).ThenBy(t => t.Sequence))
        {
            if ((n++ & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var req = t.Request!.Payload;
            var sid = req[0];
            var ecu = t.Endpoint.Ecu;
            var final = FinalResponse(t);
            var positive = t.Outcome == DiagnosticOutcome.Positive && final is { Length: > 0 } f && f[0] == (byte)(sid + 0x40);
            var negativeNrc = final is { Length: >= 3 } nf && nf[0] == 0x7F ? nf[2] : (byte?)null;
            var time = t.StartTimestampNanoseconds;
            var frames = t.FrameIndices;
            active.TryGetValue(ecu, out var current);

            switch (sid)
            {
                case 0x10 or 0x11 or 0x27 or 0x28 or 0x85:
                {
                    var step = ContextStep(sid, req, positive, negativeNrc, time, frames);
                    if (step is null) break;
                    var subFunction = req.Length >= 2 ? req[1] & 0x7F : 0;
                    // enableRapidPowerShutDown (0x04) / disableRapidPowerShutDown (0x05) do not reset the ECU.
                    var isReset = sid == 0x11 && subFunction is not (0x04 or 0x05);
                    if (positive && sid == 0x10 && subFunction == 0x02) programming.Add(ecu);
                    if (positive && (isReset || sid == 0x10 && subFunction != 0x02)) programming.Remove(ecu);
                    if (positive && sid == 0x27 && req.Length >= 2 && (req[1] & 0x7F) % 2 == 0) secured.Add(ecu);
                    if (positive && (sid == 0x10 || isReset)) secured.Remove(ecu);
                    if (current is not null)
                    {
                        current.Steps.Add(step);
                        // A positive session change or reset in the middle of a transfer aborts it.
                        if (positive && sid is 0x10 or 0x11 && !(sid == 0x11 && req.Length >= 2 && (req[1] & 0x7F) is 0x04 or 0x05))
                            Close(current, UdsTransferOutcome.Aborted,
                                sid == 0x11 ? "ECU reset during the transfer" : "Session change during the transfer",
                                time, frames, sessions, findings, active, lastClosed, programming, secured);
                    }
                    else
                    {
                        AddContext(context, ecu, step);
                        if (lastClosed.TryGetValue(ecu, out var closed) && closed.Steps.Count < 64) closed.Steps.Add(step);
                    }
                    break;
                }
                case 0x31:
                {
                    var step = RoutineStep(req, positive, negativeNrc, time, frames);
                    if (current is not null) current.Steps.Add(step);
                    else
                    {
                        AddContext(context, ecu, step);
                        if (lastClosed.TryGetValue(ecu, out var closed)) closed.Steps.Add(step);
                    }
                    break;
                }
                case 0x34 or 0x35:
                {
                    if (current is not null)
                        Close(current, UdsTransferOutcome.Aborted, "A new transfer request was sent before RequestTransferExit",
                            time, frames, sessions, findings, active, lastClosed, programming, secured, noExitRule: true);
                    var direction = sid == 0x34 ? UdsTransferDirection.Download : UdsTransferDirection.Upload;
                    var a = new Active { Ecu = ecu, Direction = direction, Start = time, End = t.EndTimestampNanoseconds };
                    ParseRequest(req, a);
                    a.Frames.AddRange(frames);
                    if (context.TryGetValue(ecu, out var pre)) a.Steps.AddRange(pre);
                    context.Remove(ecu);
                    a.SawProgrammingSession = programming.Contains(ecu);
                    a.SawSecurity = secured.Contains(ecu);
                    lastClosed.Remove(ecu);
                    var kind = direction == UdsTransferDirection.Download ? UdsTransferStepKind.RequestDownload : UdsTransferStepKind.RequestUpload;
                    var what = direction == UdsTransferDirection.Download ? "RequestDownload" : "RequestUpload";
                    if (positive && final is { } resp)
                    {
                        a.MaxBlock = ParseMaxBlock(resp);
                        a.Steps.Add(new(kind, time, Fmt($"{what} accepted{Describe(a)}"), frames, true));
                        if (!a.SawProgrammingSession || !a.SawSecurity)
                            findings.Add(Finding(PreconditionsNotObserved, ecu,
                                Fmt($"{what} at this point: programming session {(a.SawProgrammingSession ? "observed" : "not observed")}, security unlock {(a.SawSecurity ? "observed" : "not observed")}."),
                                time, frames));
                        active[ecu] = a;
                    }
                    else
                    {
                        a.Steps.Add(new(kind, time,
                            Fmt($"{what} refused{(negativeNrc is { } nrc ? $" (NRC 0x{nrc:X2})" : " (no positive response)")}"), frames, false));
                        a.End = t.EndTimestampNanoseconds;
                        active[ecu] = a;
                        Close(a, UdsTransferOutcome.Aborted,
                            negativeNrc is { } code ? Fmt($"{what} refused with NRC 0x{code:X2}") : $"{what} not answered positively",
                            t.EndTimestampNanoseconds, frames, sessions, findings, active, lastClosed, programming, secured);
                    }
                    break;
                }
                case 0x38:
                {
                    var fr = UdsFileTransfer.ParseRequest(req);
                    if (fr.Mode is null)
                    {
                        var bad = new UdsTransferStep(UdsTransferStepKind.FileOperation, time,
                            Fmt($"RequestFileTransfer {UdsFileTransfer.ModeName(fr.ModeByte)}: {fr.Problem}"), frames, false);
                        if (current is not null) current.Steps.Add(bad); else AddContext(context, ecu, bad);
                        break;
                    }
                    var fileResp = positive && final is not null ? UdsFileTransfer.ParseResponse(final) : null;
                    var refusal = negativeNrc is { } rn ? Fmt($" refused (NRC 0x{rn:X2})") : " not answered positively";
                    if (fr.Mode == UdsFileMode.DeleteFile)
                    {
                        fileOperations.Add(new UdsFileOperation(ecu, time, UdsFileMode.DeleteFile, fr.Path, positive,
                            negativeNrc, frames));
                        var delStep = new UdsTransferStep(UdsTransferStepKind.FileOperation, time,
                            Fmt($"DeleteFile \"{fr.Path}\"{(positive ? " accepted" : refusal)}"), frames, positive);
                        if (current is not null) current.Steps.Add(delStep); else AddContext(context, ecu, delStep);
                        break;
                    }
                    if (current is not null)
                        Close(current, UdsTransferOutcome.Aborted, "A new transfer request was sent before RequestTransferExit",
                            time, frames, sessions, findings, active, lastClosed, programming, secured, noExitRule: true);
                    var isRead = fr.Mode is UdsFileMode.ReadFile or UdsFileMode.ReadDir;
                    var fa = new Active
                    {
                        Ecu = ecu,
                        Direction = isRead ? UdsTransferDirection.Upload : UdsTransferDirection.Download,
                        Start = time, End = t.EndTimestampNanoseconds, Dfi = fr.DataFormatIdentifier ?? 0
                    };
                    fa.Frames.AddRange(frames);
                    if (context.TryGetValue(ecu, out var filePre)) fa.Steps.AddRange(filePre);
                    context.Remove(ecu);
                    fa.SawProgrammingSession = programming.Contains(ecu);
                    fa.SawSecurity = secured.Contains(ecu);
                    lastClosed.Remove(ecu);
                    var modeName = UdsFileTransfer.ModeName(fr.ModeByte);
                    var stepKind = isRead ? UdsTransferStepKind.RequestUpload : UdsTransferStepKind.RequestDownload;
                    if (fileResp is { Problem.Length: 0 } fresp)
                    {
                        if (fresp.MaxNumberOfBlockLength is { } mb and > 0 and <= int.MaxValue) fa.MaxBlock = (int)mb;
                        if (isRead) { fa.Dfi = fresp.DataFormatIdentifier ?? fa.Dfi; fa.Size = fresp.FileSizeOrDirInfoUncompressed; }
                        else
                        {
                            fa.Size = fr.FileSizeUncompressed;
                            if (fr.Mode == UdsFileMode.ResumeFile && fresp.FilePosition is { } pos && fa.Size is { } total && pos <= total)
                                fa.Size = total - pos;
                        }
                        fa.File = new UdsFileTransferInfo(fr.Mode.Value, fr.Path, isRead ? fresp.FileSizeOrDirInfoUncompressed : fr.FileSizeUncompressed,
                            fresp.FilePosition, fr.Mode == UdsFileMode.ReadDir);
                        fa.Steps.Add(new(stepKind, time,
                            Fmt($"RequestFileTransfer {modeName} \"{fr.Path}\" accepted{(fa.MaxBlock is { } m ? $" (max block length {m})" : "")}{(fa.Size is { } sz ? $" (size {sz})" : "")}{(fresp.FilePosition is { } rp ? $" (resume at {rp})" : "")}"),
                            frames, true));
                        if (!fa.SawProgrammingSession || !fa.SawSecurity)
                            findings.Add(Finding(PreconditionsNotObserved, ecu,
                                Fmt($"RequestFileTransfer at this point: programming session {(fa.SawProgrammingSession ? "observed" : "not observed")}, security unlock {(fa.SawSecurity ? "observed" : "not observed")}."),
                                time, frames));
                        active[ecu] = fa;
                    }
                    else
                    {
                        fa.File = new UdsFileTransferInfo(fr.Mode.Value, fr.Path, fr.FileSizeUncompressed, null, fr.Mode == UdsFileMode.ReadDir);
                        var why = fileResp is { Problem.Length: > 0 } bad2 ? $" (response not understood: {bad2.Problem})" : refusal;
                        fa.Steps.Add(new(stepKind, time, Fmt($"RequestFileTransfer {modeName} \"{fr.Path}\"{(fileResp is null ? refusal : why)}"), frames, false));
                        active[ecu] = fa;
                        Close(fa, UdsTransferOutcome.Aborted,
                            negativeNrc is { } code ? Fmt($"RequestFileTransfer refused with NRC 0x{code:X2}") : "RequestFileTransfer not answered positively",
                            t.EndTimestampNanoseconds, frames, sessions, findings, active, lastClosed, programming, secured);
                    }
                    break;
                }
                case 0x36:
                    if (current is null)
                    {
                        findings.Add(Finding(NoActiveTransfer, ecu,
                            Fmt($"TransferData block 0x{(req.Length > 1 ? req[1] : 0):X2} without a preceding accepted RequestDownload/Upload."),
                            time, frames));
                        break;
                    }
                    ProcessBlock(current, t, req, final, positive, negativeNrc, findings);
                    if (current.PendingAbort is { } abortReason)
                        Close(current, UdsTransferOutcome.Aborted, abortReason, t.EndTimestampNanoseconds, frames,
                            sessions, findings, active, lastClosed, programming, secured);
                    break;
                case 0x37:
                    if (current is null)
                    {
                        findings.Add(Finding(NoActiveTransfer, ecu, "RequestTransferExit without a preceding accepted RequestDownload/Upload.", time, frames));
                        break;
                    }
                    FlushData(current);
                    current.End = t.EndTimestampNanoseconds;
                    current.Steps.Add(new(UdsTransferStepKind.TransferExit, time,
                        positive ? "RequestTransferExit accepted" : Fmt($"RequestTransferExit refused{(negativeNrc is { } c ? $" (NRC 0x{c:X2})" : "")}"),
                        frames, positive));
                    current.Frames.AddRange(frames);
                    Close(current, positive ? UdsTransferOutcome.Completed : UdsTransferOutcome.Aborted,
                        positive ? "" : negativeNrc is { } x ? Fmt($"RequestTransferExit refused with NRC 0x{x:X2}") : "RequestTransferExit not answered positively",
                        t.EndTimestampNanoseconds, frames, sessions, findings, active, lastClosed, programming, secured);
                    break;
            }
        }

        foreach (var open in active.Values.OrderBy(a => a.Start).ToArray())
            Close(open, UdsTransferOutcome.Incomplete, "The trace ends before RequestTransferExit", open.End, open.Frames.Take(1).ToArray(),
                sessions, findings, active, lastClosed, programming, secured, noExitRule: true);

        // Closed sessions keep collecting post-transfer steps through lastClosed; rebuild immutable copies.
        var finalSessions = sessions.Select(s => s).ToArray();
        return new UdsTransferReport(finalSessions,
            findings.OrderBy(x => x.TimestampNanoseconds).ThenBy(x => x.RuleId, StringComparer.Ordinal).ToArray(),
            fileOperations);
    }

    private static void ProcessBlock(Active a, DiagnosticTransaction t, byte[] req, byte[]? final, bool positive,
        byte? nrc, List<UdsTransferFinding> findings)
    {
        var frames = t.FrameIndices;
        if (req.Length < 2) return;
        var counter = req[1];
        var time = t.StartTimestampNanoseconds;
        if (a.MaxBlock is { } max && req.Length > max)
            findings.Add(Finding(BlockTooLong, a.Ecu,
                Fmt($"Block 0x{counter:X2} is {req.Length} byte(s) long, maxNumberOfBlockLength is {max}."), time, frames));

        if (a.LastAccepted == counter)
        {
            findings.Add(Finding(DuplicateBlock, a.Ecu, Fmt($"Block 0x{counter:X2} was sent again after it was accepted."), time, frames));
            a.Frames.AddRange(frames);
            return;
        }
        var isRetry = a.LastFailed == counter;
        if (isRetry) a.Retries++;
        else if (counter != a.ExpectedNext)
            findings.Add(Finding(CounterGap, a.Ecu,
                Fmt($"Block counter 0x{counter:X2} seen, expected 0x{a.ExpectedNext:X2}."), time, frames));

        if (positive)
        {
            if (final is { Length: >= 2 } resp && resp[1] != counter)
                findings.Add(Finding(CounterEchoMismatch, a.Ecu,
                    Fmt($"Block 0x{counter:X2} answered with counter 0x{resp[1]:X2}."), time, frames));
            if (a.LastAccepted == 0xFF && counter == 0x00) a.Wraps++;
            a.LastAccepted = counter;
            a.LastFailed = null;
            a.ExpectedNext = (counter + 1) & 0xFF;
            a.Accepted++;
            var data = a.Direction == UdsTransferDirection.Download
                ? Math.Max(0, req.Length - 2) : Math.Max(0, (final?.Length ?? 2) - 2);
            a.Bytes += data;
            if (a.FirstBlockStart < 0) a.FirstBlockStart = time;
            a.LastBlockEnd = t.EndTimestampNanoseconds;
            if (a.DataCount == 0) { a.DataFirst = time; a.DataFrames.Clear(); }
            a.DataCount++;
            a.DataLast = t.EndTimestampNanoseconds;
            if (a.DataFrames.Count < 4) a.DataFrames.AddRange(frames.Take(2));
        }
        else
        {
            a.LastFailed = counter;
            FlushData(a);
            a.Steps.Add(new(UdsTransferStepKind.TransferData, time,
                nrc is { } code ? Fmt($"Block 0x{counter:X2} refused (NRC 0x{code:X2})") : Fmt($"Block 0x{counter:X2} not answered"),
                frames, false));
            if (nrc is { } c && c is not (0x78 or 0x21 or 0x22 or 0x92 or 0x93) && !isRetry)
            {
                // A hard refusal that is not a busy/retry code ends the transfer.
                a.Frames.AddRange(frames);
                a.End = t.EndTimestampNanoseconds;
                a.PendingAbort = Fmt($"TransferData refused with NRC 0x{c:X2} at block 0x{counter:X2}");
            }
        }
        a.Frames.AddRange(frames);
        a.End = Math.Max(a.End, t.EndTimestampNanoseconds);
    }

    private static void FlushData(Active a)
    {
        if (a.DataCount == 0) return;
        var seconds = DiagnosticTimestampMath.TryElapsed(a.DataLast, a.DataFirst, out var dataSpan) ? dataSpan / 1e9 : 0;
        a.Steps.Add(new(UdsTransferStepKind.TransferData, a.DataFirst,
            Fmt($"TransferData: {a.DataCount} accepted block(s) over {seconds:F3} s"), a.DataFrames.ToArray(), true));
        a.DataCount = 0;
    }

    private static void Close(Active a, UdsTransferOutcome outcome, string reason, long time, IReadOnlyList<int> frames,
        List<UdsTransferSession> sessions, List<UdsTransferFinding> findings, Dictionary<string, Active> active,
        Dictionary<string, Active> lastClosed, HashSet<string> programming, HashSet<string> secured,
        bool noExitRule = false)
    {
        FlushData(a);
        if (a.PendingAbort is { } pending && outcome != UdsTransferOutcome.Completed)
        {
            outcome = UdsTransferOutcome.Aborted;
            reason = pending;
        }
        active.Remove(a.Ecu);
        var evidence = a.Frames.Distinct().Take(8).ToArray();
        var anchor = frames.Count > 0 ? frames : evidence;
        if (outcome == UdsTransferOutcome.Aborted)
            findings.Add(Finding(Aborted, a.Ecu, reason, time, anchor.Count > 0 ? anchor : evidence));
        else if (outcome == UdsTransferOutcome.Incomplete || noExitRule)
            findings.Add(Finding(NoExit, a.Ecu, reason, time, anchor.Count > 0 ? anchor : evidence));
        if (a.Retries > 0)
            findings.Add(Finding(Retried, a.Ecu, Fmt($"{a.Retries} block retr{(a.Retries == 1 ? "y" : "ies")} before the transfer ended."),
                a.Start, evidence.Length > 0 ? evidence : anchor));
        if (outcome == UdsTransferOutcome.Completed && a.Size is { } size && a.Dfi == 0 && (ulong)a.Bytes != size)
            findings.Add(Finding(SizeMismatch, a.Ecu, Fmt($"{a.Bytes} data byte(s) accepted, request announced {size}."), time, anchor));

        double? throughput = null;
        if (a.Accepted > 0 && DiagnosticTimestampMath.TryElapsed(a.LastBlockEnd, a.FirstBlockStart, out var blockSpan) && blockSpan > 0)
            throughput = a.Bytes / (blockSpan / 1e9);
        var frameList = a.Frames.Distinct().ToList();
        sessions.Add(new UdsTransferSession(a.Ecu, a.Direction, a.Start, Math.Max(a.End, time), a.Address, a.Size, a.Dfi,
            a.MaxBlock, a.Accepted, a.Retries, a.Wraps, a.Bytes, throughput, outcome, reason, a.Steps, frameList, a.File));
        lastClosed[a.Ecu] = a;
        _ = programming; _ = secured;
    }

    private static void ParseRequest(byte[] req, Active a)
    {
        if (req.Length < 3) return;
        a.Dfi = req[1];
        var addrLen = req[2] & 0x0F;
        var sizeLen = req[2] >> 4;
        if (addrLen is < 1 or > 8 || sizeLen is < 1 or > 8 || req.Length < 3 + addrLen + sizeLen) return;
        ulong address = 0, size = 0;
        for (var i = 0; i < addrLen; i++) address = (address << 8) | req[3 + i];
        for (var i = 0; i < sizeLen; i++) size = (size << 8) | req[3 + addrLen + i];
        a.Address = address;
        a.Size = size;
    }

    private static int? ParseMaxBlock(byte[] resp)
    {
        if (resp.Length < 3) return null;
        var len = resp[1] >> 4;
        if (len is < 1 or > 8 || resp.Length < 2 + len) return null;
        ulong value = 0;
        for (var i = 0; i < len; i++) value = (value << 8) | resp[2 + i];
        return value is > 0 and <= int.MaxValue ? (int)value : null;
    }

    private static string Describe(Active a) =>
        (a.Address, a.Size) is ({ } ad, { } sz)
            ? Fmt($" (address 0x{ad:X}, size {sz}{(a.MaxBlock is { } mb ? $", max block length {mb}" : "")})")
            : a.MaxBlock is { } m ? Fmt($" (max block length {m})") : "";

    private static UdsTransferStep? ContextStep(byte sid, byte[] req, bool positive, byte? nrc, long time, IReadOnlyList<int> frames)
    {
        var sub = req.Length >= 2 ? req[1] & 0x7F : 0;
        var outcome = positive ? "accepted" : nrc is { } c ? Fmt($"refused (NRC 0x{c:X2})") : "not answered positively";
        return sid switch
        {
            0x10 => new(UdsTransferStepKind.Session, time, Fmt($"Diagnostic session 0x{sub:X2} {outcome}"), frames, positive),
            0x11 => new(UdsTransferStepKind.Reset, time, Fmt($"ECU reset 0x{sub:X2} {outcome}"), frames, positive),
            0x27 => new(UdsTransferStepKind.Security, time,
                sub % 2 == 1 ? Fmt($"SecurityAccess seed request level 0x{sub:X2} {outcome}")
                             : Fmt($"SecurityAccess key for level 0x{sub - 1:X2} {outcome}"), frames, positive),
            0x28 => new(UdsTransferStepKind.CommunicationControl, time,
                Fmt($"CommunicationControl 0x{sub:X2} (communication type 0x{(req.Length > 2 ? req[2] : 0):X2}) {outcome}"), frames, positive),
            0x85 => new(UdsTransferStepKind.DtcSetting, time,
                Fmt($"ControlDTCSetting {(sub == 0x01 ? "on" : sub == 0x02 ? "off" : $"0x{sub:X2}")} {outcome}"), frames, positive),
            _ => null
        };
    }

    private static UdsTransferStep RoutineStep(byte[] req, bool positive, byte? nrc, long time, IReadOnlyList<int> frames)
    {
        var sub = req.Length >= 2 ? req[1] & 0x7F : 0;
        var rid = req.Length >= 4 ? (req[2] << 8) | req[3] : -1;
        var (kind, name) = rid switch
        {
            0xFF00 => (UdsTransferStepKind.EraseRoutine, "erase memory"),
            0xFF01 => (UdsTransferStepKind.CheckRoutine, "check programming dependencies"),
            0x0202 => (UdsTransferStepKind.CheckRoutine, "check memory"),
            0x0203 => (UdsTransferStepKind.CheckRoutine, "check programming dependencies"),
            _ => (UdsTransferStepKind.Routine, rid >= 0 ? $"routine 0x{rid:X4}" : "routine")
        };
        var action = sub switch { 0x01 => "start", 0x02 => "stop", 0x03 => "results", _ => $"sub-function 0x{sub:X2}" };
        var outcome = positive ? "accepted" : nrc is { } c ? Fmt($"refused (NRC 0x{c:X2})") : "not answered positively";
        return new UdsTransferStep(kind, time, Fmt($"{action} {name}: {outcome}"), frames, positive);
    }

    private static void AddContext(Dictionary<string, List<UdsTransferStep>> context, string ecu, UdsTransferStep step)
    {
        if (!context.TryGetValue(ecu, out var list)) context[ecu] = list = [];
        list.Add(step);
        if (list.Count > 24) list.RemoveAt(0);
    }

    private static byte[]? FinalResponse(DiagnosticTransaction t)
    {
        for (var i = t.Responses.Count - 1; i >= 0; i--)
        {
            var p = t.Responses[i].Payload;
            if (p.Length >= 3 && p[0] == 0x7F && p[2] == 0x78) continue;
            return p;
        }
        return null;
    }

    private static UdsTransferFinding Finding(UdsTransferRule rule, string ecu, string message, long time,
        IReadOnlyList<int> frames) =>
        new(rule, rule.DefaultSeverity, ecu, message, time, frames);

    private static string Fmt(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
