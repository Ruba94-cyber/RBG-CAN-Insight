using System.Runtime.CompilerServices;
using RbgCanInsight.Domain;

namespace RbgCanInsight.TraceIO.Sessions;

/// <summary>A non-fatal problem met while reading a session.</summary>
public sealed record LogSessionWarning(string Code, string Message, string? File);

/// <summary>Collects what happened while a session was read (filled during enumeration).</summary>
public sealed class LogSessionReport
{
    private readonly List<LogSessionWarning> _warnings = [];

    public IReadOnlyList<LogSessionWarning> Warnings => _warnings;
    public int SplitsRead { get; internal set; }
    public int SplitsSkipped { get; internal set; }
    public long Frames { get; internal set; }
    /// <summary>Largest number of split files open at the same time (the merge opens a split only when its time comes).</summary>
    public int MaxConcurrentSplits { get; internal set; }
    public LogTimeBasis TimeBasis { get; internal set; }

    internal void Warn(string code, string message, string? file = null) =>
        _warnings.Add(new LogSessionWarning(code, message, file));
}

/// <summary>Raised when none of a session's split files could be read.</summary>
public sealed class LogSessionImportException(string message, Exception? inner = null)
    : IOException(message, inner);

/// <summary>Streams all splits of a <see cref="LogSession"/> as one frame sequence on a common timeline that starts at 0.
/// Absolute sessions align splits on their recorded start times and k-way merge them by timestamp (splits are opened
/// lazily, so memory and open handles stay bounded however many splits there are). Sequential sessions (no absolute time)
/// chain the splits in file order. A split that fails to read is skipped with a warning as long as another succeeds;
/// if every split fails the read throws <see cref="LogSessionImportException"/>.</summary>
public static class LogSessionSource
{
    public const string SequentialCode = "SESSION_NO_ABSOLUTE_TIME";
    public const string SplitSkippedCode = "SESSION_SPLIT_SKIPPED";

    public static async Task<TraceImportResult> ReadAllAsync(
        LogSession session, ILogFileProvider? provider = null, LogSessionReport? report = null,
        CancellationToken cancellationToken = default)
    {
        var health = new TraceImportHealth();
        var frames = new List<CanFrame>();
        await foreach (var frame in ReadAsync(session, provider, report, health, cancellationToken))
            frames.Add(frame);
        return new TraceImportResult(frames, health.BusFrames, health.Snapshot());
    }

    public static async IAsyncEnumerable<CanFrame> ReadAsync(
        LogSession session,
        ILogFileProvider? provider = null,
        LogSessionReport? report = null,
        TraceImportHealth? diagnostics = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.Files.Count == 0) throw new ArgumentException("The session has no files.", nameof(session));
        provider ??= LocalLogFileProvider.Instance;
        report ??= new LogSessionReport();
        report.TimeBasis = session.TimeBasis;
        diagnostics?.Start(Path.GetExtension(session.Files[0].Name));

        var errors = new List<Exception>();
        if (session.TimeBasis == LogTimeBasis.Sequential)
        {
            const string message = "No absolute time is available for this session: its files are placed one after " +
                                   "another in file order, so gaps between recordings are not represented.";
            report.Warn(SequentialCode, message);
            diagnostics?.RecordFileMetadataWarning(SequentialCode, message);
        }

        var source = session.TimeBasis == LogTimeBasis.Absolute
            ? MergeAbsolute(session, provider, report, errors, cancellationToken)
            : ChainSequential(session, provider, report, errors, cancellationToken);

        long sequence = 0;
        await using var enumerator = source.GetAsyncEnumerator(cancellationToken);
        while (true)
        {
            CanFrame frame;
            try
            {
                if (!await enumerator.MoveNextAsync()) break;
                frame = enumerator.Current;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                diagnostics?.Fail(exception);
                throw;
            }

            var numbered = frame with { Sequence = ++sequence };
            report.Frames = sequence;
            diagnostics?.RecordFrame(numbered);
            yield return numbered;
        }

        if (report.SplitsRead == 0)
        {
            var failure = new LogSessionImportException(
                $"None of the {session.Files.Count} split file(s) of this session could be read." +
                (errors.Count > 0 ? " First error: " + errors[0].Message : string.Empty),
                errors.Count > 0 ? errors[0] : null);
            diagnostics?.Fail(failure);
            throw failure;
        }

        if (report.SplitsSkipped > 0)
            diagnostics?.RecordFileMetadataWarning(SplitSkippedCode,
                $"{report.SplitsSkipped} split file(s) could not be read and were skipped; the session is incomplete.");
        diagnostics?.Complete();
    }

    private sealed class Split
    {
        public required int Index { get; init; }
        public required LogSessionFile File { get; init; }
        public long OffsetNs { get; init; }
        public IAsyncEnumerator<CanFrame>? Enumerator { get; set; }
        public CanFrame Head { get; set; }
        public long Order { get; set; }
    }

    private static async IAsyncEnumerable<CanFrame> MergeAbsolute(
        LogSession session, ILogFileProvider provider, LogSessionReport report, List<Exception> errors,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var sessionStart = session.StartUnixNanoseconds!.Value;
        var pending = new Queue<Split>(session.Files
            .Select((file, index) => new Split
            {
                Index = index, File = file, OffsetNs = file.Time.StartUnixNanoseconds!.Value - sessionStart
            })
            .OrderBy(split => split.OffsetNs).ThenBy(split => split.Index));
        var heap = new PriorityQueue<Split, (long Timestamp, int Index, long Order)>();
        var open = 0;
        // Every split that has an open enumerator and is not yet exhausted, including the one currently
        // dequeued for yielding (it is not in the heap then). All are disposed in finally.
        var opened = new List<Split>();

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // A pending split can only contribute frames at or after its offset, so it must be opened
                // before any frame at or after that offset is emitted.
                while (pending.Count > 0 &&
                       (heap.Count == 0 || pending.Peek().OffsetNs <= heap.Peek().Head.TimestampNanoseconds))
                {
                    var split = pending.Dequeue();
                    split.Enumerator = OpenSplit(split.File, split.OffsetNs, provider, cancellationToken)
                        .GetAsyncEnumerator(cancellationToken);
                    opened.Add(split);
                    open++;
                    report.MaxConcurrentSplits = Math.Max(report.MaxConcurrentSplits, open);
                    if (await Advance(split, report, errors, cancellationToken))
                        heap.Enqueue(split, (split.Head.TimestampNanoseconds, split.Index, split.Order++));
                    else
                    {
                        open--;
                        opened.Remove(split);
                        await split.Enumerator.DisposeAsync();
                    }
                }

                if (!heap.TryDequeue(out var next, out _)) yield break;
                yield return next.Head;
                if (await Advance(next, report, errors, cancellationToken))
                    heap.Enqueue(next, (next.Head.TimestampNanoseconds, next.Index, next.Order++));
                else
                {
                    open--;
                    opened.Remove(next);
                    await next.Enumerator!.DisposeAsync();
                }
            }
        }
        finally
        {
            foreach (var left in opened)
            {
                try { if (left.Enumerator is { } e) await e.DisposeAsync(); }
                catch { /* keep disposing the others */ }
            }
        }
    }

    private static async IAsyncEnumerable<CanFrame> ChainSequential(
        LogSession session, ILogFileProvider provider, LogSessionReport report, List<Exception> errors,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        long end = 0;
        for (var index = 0; index < session.Files.Count; index++)
        {
            var split = new Split { Index = index, File = session.Files[index], OffsetNs = end };
            split.Enumerator = OpenSplit(split.File, end, provider, cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
            report.MaxConcurrentSplits = Math.Max(report.MaxConcurrentSplits, 1);
            try
            {
                while (await Advance(split, report, errors, cancellationToken))
                {
                    end = Math.Max(end, split.Head.TimestampNanoseconds);
                    yield return split.Head;
                }
            }
            finally
            {
                await split.Enumerator.DisposeAsync();
            }
        }
    }

    /// <summary>Moves a split to its next frame. Returns false when it is exhausted (counted as read) or failed
    /// (counted as skipped, with a warning). Cancellation is never swallowed.</summary>
    private static async Task<bool> Advance(
        Split split, LogSessionReport report, List<Exception> errors, CancellationToken cancellationToken)
    {
        try
        {
            if (await split.Enumerator!.MoveNextAsync())
            {
                split.Head = split.Enumerator.Current;
                return true;
            }

            report.SplitsRead++;
            return false;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            report.SplitsSkipped++;
            errors.Add(exception);
            report.Warn(SplitSkippedCode,
                $"The split file '{split.File.Name}' could not be read and was skipped: {exception.Message}",
                split.File.Entry.RelativePath);
            return false;
        }
    }

    private static async IAsyncEnumerable<CanFrame> OpenSplit(
        LogSessionFile file, long shiftNanoseconds, ILogFileProvider provider,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var path = await provider.GetLocalPathAsync(file.Entry, cancellationToken);
        var health = new TraceImportHealth();
        if (file.Format == LogFormat.Mf4)
        {
            var options = new Mdf4ReadOptions { TimeShiftNanoseconds = shiftNanoseconds };
            await foreach (var frame in Mdf4Importer.ReadAsync(path, cancellationToken, health, options))
                yield return frame;
        }
        else
        {
            await foreach (var frame in TraceImporter.ReadAsync(path, cancellationToken, health))
                yield return shiftNanoseconds == 0 ? frame : CanFrameTime.Shifted(frame, shiftNanoseconds);
        }
    }
}
