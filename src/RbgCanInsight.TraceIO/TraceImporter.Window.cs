using System.Globalization;
using RbgCanInsight.Domain;

namespace RbgCanInsight.TraceIO;

/// <summary>A closed time window in the timestamps of the recording (nanoseconds as imported).</summary>
public readonly record struct TraceLoadWindow(long FromNanoseconds, long ToNanoseconds)
{
    public bool Contains(long timestampNanoseconds) => timestampNanoseconds >= FromNanoseconds && timestampNanoseconds <= ToNanoseconds;
}

/// <summary>What a windowed load left out, so Import health can say so instead of showing a silently shorter trace.</summary>
public sealed record PartialLoadInfo(TraceLoadWindow Window, long FramesLoaded, long FramesOutsideWindow, bool StoppedEarly, long? TotalFrames)
{
    /// <summary>The banner line for Import health.</summary>
    public string BannerText
    {
        get
        {
            var inv = CultureInfo.InvariantCulture;
            var range = $"{(Window.FromNanoseconds / 1e9).ToString("F3", inv)} s to {(Window.ToNanoseconds / 1e9).ToString("F3", inv)} s";
            var outside = StoppedEarly
                ? TotalFrames is { } total ? $"{Math.Max(0, total - FramesLoaded).ToString("N0", inv)} frames of the file are outside this window and were not read"
                    : "reading stopped after the window; the rest of the file was not read"
                : $"{FramesOutsideWindow.ToString("N0", inv)} frames outside this window were skipped";
            return $"Partial load: only the window {range} was loaded ({FramesLoaded.ToString("N0", inv)} frames); {outside}. Statistics and analyses cover this window only.";
        }
    }
}

public static partial class TraceImporter
{
    /// <summary>Reads only the frames inside <paramref name="window"/>. With a valid, current <paramref name="index"/> (same file size and write time) that says the file's
    /// timestamps are in order, reading stops as soon as a frame is past the window; otherwise the whole file is scanned
    /// (frames outside are dropped as they are read, so memory holds only the window). Cancellation and progress (frames
    /// scanned, reported every 65,536) are supported.</summary>
    public static async Task<(List<CanFrame> Frames, PartialLoadInfo Info)> ReadWindowAsync(
        string path, TraceLoadWindow window, TraceSidecarIndex? index = null, IProgress<long>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (window.ToNanoseconds < window.FromNanoseconds)
            throw new ArgumentException("The window end is before its start.", nameof(window));
        var frames = new List<CanFrame>();
        long scanned = 0, outside = 0;
        var stoppedEarly = false;
        // An index only counts while the file still has the size and write time it was built from.
        var usable = index is not null && index.Matches(path);
        var canStop = usable && index!.TimestampsInOrder;
        // With a valid, current index the read restarts at the nearest checkpoint before the window instead of at the
        // start of the file; any problem with the seek falls back to the full read below.
        long skipped = 0;
        IAsyncEnumerable<CanFrame> source = ReadAsync(path, cancellationToken);
        if (usable && SupportsSeek(path) &&
            index!.SeekStartFor(window.FromNanoseconds, window.ToNanoseconds) is { } seek)
        {
            var probe = await TrySeekAsync(path, seek.Start, seek.TimestampNanoseconds, cancellationToken).ConfigureAwait(false);
            if (probe is not null) { source = probe; skipped = seek.Start.FrameIndex; }
        }
        await foreach (var frame in source.ConfigureAwait(false))
        {
            scanned++;
            if ((scanned & 0xFFFF) == 0) progress?.Report(scanned);
            if (window.Contains(frame.TimestampNanoseconds)) frames.Add(frame);
            else
            {
                outside++;
                if (canStop && frame.TimestampNanoseconds > window.ToNanoseconds) { stoppedEarly = true; break; }
            }
        }
        progress?.Report(scanned);
        return (frames, new PartialLoadInfo(window, frames.Count, outside + skipped, stoppedEarly, usable ? index!.FrameCount : null));
    }

    /// <summary>Opens a read at <paramref name="seek"/> and checks that its first frame can be produced; returns null when
    /// the file does not accept the seek point (changed layout), so the caller reads from the start.</summary>
    private static async Task<IAsyncEnumerable<CanFrame>?> TrySeekAsync(string path, TraceSeekStart seek, long expectedTimestamp, CancellationToken ct)
    {
        try
        {
            var enumerator = ReadAsync(path, new TraceReadOptions { Seek = seek }, ct).GetAsyncEnumerator(ct);
            // Frames are produced lazily; materialise the first one to validate the seek point, then chain the rest.
            if (!await enumerator.MoveNextAsync().ConfigureAwait(false) ||
                enumerator.Current.TimestampNanoseconds != expectedTimestamp ||
                enumerator.Current.Sequence != seek.FrameIndex + 1)
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
                return null; // not the frame the index promised: do not trust the index, read from the start
            }
            return Chain(enumerator);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException or EndOfStreamException)
        {
            return null;
        }
    }

    private static async IAsyncEnumerable<CanFrame> Chain(IAsyncEnumerator<CanFrame> enumerator)
    {
        await using (enumerator.ConfigureAwait(false))
        {
            do yield return enumerator.Current;
            while (await enumerator.MoveNextAsync().ConfigureAwait(false));
        }
    }
}

/// <summary>Counts the frames a windowed load keeps and skips while a trace is read frame by frame, so the caller can
/// show <see cref="PartialLoadInfo.BannerText"/> afterwards. Use <see cref="Accept"/> as the filter of the read loop.</summary>
public sealed class TraceWindowFilter(TraceLoadWindow window)
{
    private long _loaded, _outside;

    public TraceLoadWindow Window { get; } = window;

    public bool Accept(CanFrame frame)
    {
        if (Window.Contains(frame.TimestampNanoseconds)) { _loaded++; return true; }
        _outside++;
        return false;
    }

    public PartialLoadInfo Info => new(Window, _loaded, _outside, false, null);
}

/// <summary>Parses the two seconds fields of the "open time window" dialog.</summary>
public static class TraceWindowText
{
    public static bool TryParse(string? fromSeconds, string? toSeconds, out TraceLoadWindow window, out string error)
    {
        window = default;
        error = "";
        if (!TryParseSeconds(fromSeconds, out var from)) { error = "Enter the window start as a number of seconds (for example 12.5)."; return false; }
        if (!TryParseSeconds(toSeconds, out var to)) { error = "Enter the window end as a number of seconds (for example 30)."; return false; }
        if (to < from) { error = "The window end must not be before its start."; return false; }
        window = new TraceLoadWindow((long)Math.Round(from * 1e9), (long)Math.Round(to * 1e9));
        return true;
    }

    private static bool TryParseSeconds(string? text, out double seconds) =>
        double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) &&
        double.IsFinite(seconds) && seconds >= 0 && seconds < 9e9;
}
