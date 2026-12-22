using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using RbgCanInsight.Domain;

namespace RbgCanInsight.TraceIO;

public sealed record TraceIndexIdCount(int Channel, uint Identifier, bool IsExtended, long Frames);

/// <summary>A time range with a frame count: error frames close together, or the silence between two frames.</summary>
public sealed record TraceIndexSpan(long StartNanoseconds, long EndNanoseconds, long Frames);

/// <summary>"Frame number <see cref="FrameIndex"/> has this timestamp": a sparse time to frame map. <see cref="ByteOffset"/>
/// (index version 2, BLF and MF4 only) is the file position from which reading can restart so that frame number
/// <see cref="FrameIndex"/> is the first one produced (see <see cref="TraceSeekStart"/>); <see langword="null"/> when reading
/// cannot restart there.</summary>
public sealed record TraceTimeCheckpoint(long FrameIndex, long TimestampNanoseconds, long? ByteOffset = null);

/// <summary>
/// Sidecar summary of a trace file (<c>name.ext.rbgidx</c>, JSON): frame count, time range, whether timestamps are in order,
/// a sparse time-to-frame map, the identifier histogram and the error and gap spans. It lets the application answer
/// "what is in this file and where is time T" on reopen without reading the file again, and lets a windowed load stop reading
/// once it is past the window. The index is a cache: it records the size and last-write time of the file it describes and is
/// ignored (never trusted) when either differs, when its version is unknown or when it cannot be read.
/// </summary>
public sealed class TraceSidecarIndex
{
    public const int CurrentVersion = 2;
    /// <summary>The oldest index version that is still read (it has no byte offsets, so a windowed load cannot seek with it).</summary>
    public const int MinimumReadableVersion = 1;
    public const string Extension = ".rbgidx";
    public const int DefaultCheckpointInterval = 1 << 16;
    public const long GapThresholdNanoseconds = 1_000_000_000L;
    public const int MaxSpans = 4096;

    [JsonPropertyOrder(0)] public int Version { get; set; } = CurrentVersion;
    [JsonPropertyOrder(1)] public long SourceLength { get; set; }
    [JsonPropertyOrder(2)] public long SourceLastWriteUtcTicks { get; set; }
    [JsonPropertyOrder(3)] public long FrameCount { get; set; }
    [JsonPropertyOrder(4)] public long FirstTimestampNanoseconds { get; set; }
    [JsonPropertyOrder(5)] public long LastTimestampNanoseconds { get; set; }
    /// <summary>True when no frame is older than the one before it; only then may a windowed load stop early.</summary>
    [JsonPropertyOrder(6)] public bool TimestampsInOrder { get; set; }
    [JsonPropertyOrder(7)] public int CheckpointInterval { get; set; } = DefaultCheckpointInterval;
    [JsonPropertyOrder(8)] public List<TraceTimeCheckpoint> Checkpoints { get; set; } = [];
    [JsonPropertyOrder(9)] public List<TraceIndexIdCount> IdHistogram { get; set; } = [];
    [JsonPropertyOrder(10)] public List<TraceIndexSpan> ErrorSpans { get; set; } = [];
    [JsonPropertyOrder(11)] public List<TraceIndexSpan> GapSpans { get; set; } = [];
    /// <summary>Error spans or gap spans beyond <see cref="MaxSpans"/> were merged into the last one.</summary>
    [JsonPropertyOrder(12)] public bool SpansTruncated { get; set; }

    public static string PathFor(string tracePath) => tracePath + Extension;

    /// <summary>Builds the index of the file's frames; the file stamp is read after the frames, so a file that changed while
    /// it was being read yields an index that will not match on reuse.</summary>
    public static TraceSidecarIndex Build(string tracePath, IEnumerable<CanFrame> frames, CancellationToken cancellationToken = default,
        int checkpointInterval = DefaultCheckpointInterval)
    {
        var builder = new Builder(checkpointInterval);
        foreach (var f in frames)
        {
            builder.Add(f);
            if ((builder.Count & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
        }
        return builder.Complete(tracePath);
    }

    public static async Task<TraceSidecarIndex> BuildAsync(string tracePath, CancellationToken cancellationToken = default,
        int checkpointInterval = DefaultCheckpointInterval)
    {
        var stamp = ReadStamp(tracePath);
        var builder = new Builder(checkpointInterval);
        var readOptions = new TraceReadOptions { OnSeekPoint = builder.NoteSeekPoint };
        await foreach (var f in TraceImporter.ReadAsync(tracePath, readOptions, cancellationToken).ConfigureAwait(false))
            builder.Add(f);
        var index = builder.Complete(tracePath);
        // The stamp from before reading wins: a file touched during the read must invalidate the index.
        if (stamp is { } s) { index.SourceLength = s.Length; index.SourceLastWriteUtcTicks = s.Ticks; }
        return index;
    }

    public void Save(string tracePath)
    {
        var path = PathFor(tracePath);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 64 * 1024))
                JsonSerializer.Serialize(stream, this, JsonOptions);
            File.Move(tmp, path, overwrite: true);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } }
    }

    /// <summary>Loads the sidecar of a trace when it exists and still describes the file. <paramref name="reason"/> says
    /// why it was not used.</summary>
    public static bool TryLoad(string tracePath, out TraceSidecarIndex? index, out string reason)
    {
        index = null;
        var path = PathFor(tracePath);
        if (!File.Exists(path)) { reason = "no index file"; return false; }
        TraceSidecarIndex? loaded;
        try { if (!RbgCanInsight.DiagData.InputLimits.IsWithin(path)) { reason = "index file too large"; return false; } }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { reason = "index unreadable"; return false; }
        try { loaded = JsonSerializer.Deserialize<TraceSidecarIndex>(File.ReadAllText(path), JsonOptions); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            reason = "index unreadable";
            return false;
        }
        if (loaded is null) { reason = "index empty"; return false; }
        if (loaded.Version is < MinimumReadableVersion or > CurrentVersion) { reason = "index version " + loaded.Version.ToString(CultureInfo.InvariantCulture) + " not supported"; return false; }
        if (ReadStamp(tracePath) is not { } stamp) { reason = "trace file not found"; return false; }
        if (stamp.Length != loaded.SourceLength) { reason = "trace size changed"; return false; }
        if (stamp.Ticks != loaded.SourceLastWriteUtcTicks) { reason = "trace modification time changed"; return false; }
        loaded.Checkpoints ??= []; loaded.IdHistogram ??= []; loaded.ErrorSpans ??= []; loaded.GapSpans ??= [];
        index = loaded;
        reason = "";
        return true;
    }

    /// <summary>Frame number range <c>[First, EndExclusive)</c> that is guaranteed to contain every frame with a timestamp in
    /// the window, when timestamps are in order; otherwise the whole file.</summary>
    public (long First, long EndExclusive) FrameRangeFor(long fromNanoseconds, long toNanoseconds)
    {
        if (!TimestampsInOrder || Checkpoints.Count == 0) return (0, FrameCount);
        long first = 0, end = FrameCount;
        for (var i = 0; i < Checkpoints.Count; i++)
        {
            if (Checkpoints[i].TimestampNanoseconds < fromNanoseconds) first = Checkpoints[i].FrameIndex;
            else break;
        }
        for (var i = 0; i < Checkpoints.Count; i++)
            if (Checkpoints[i].TimestampNanoseconds > toNanoseconds) { end = Checkpoints[i].FrameIndex; break; }
        return (first, Math.Max(first, end));
    }

    /// <summary>True when the trace file still has the size and last-write time this index was built from.</summary>
    public bool Matches(string tracePath) =>
        ReadStamp(tracePath) is { } stamp && stamp.Length == SourceLength && stamp.Ticks == SourceLastWriteUtcTicks;

    /// <summary>The latest checkpoint with a byte offset that lies at or before the first frame a window can contain, or
    /// <see langword="null"/> when none does, the index is not usable for seeking (timestamps out of order, version 1) or the
    /// window starts at the beginning.</summary>
    public (TraceSeekStart Start, long TimestampNanoseconds)? SeekStartFor(long fromNanoseconds, long toNanoseconds)
    {
        if (!TimestampsInOrder || Checkpoints.Count == 0) return null;
        var (first, _) = FrameRangeFor(fromNanoseconds, toNanoseconds);
        (TraceSeekStart, long)? best = null;
        foreach (var c in Checkpoints)
        {
            if (c.FrameIndex > first) break;
            if (c.ByteOffset is { } offset && c.FrameIndex > 0 && offset > 0) best = (new TraceSeekStart(c.FrameIndex, offset), c.TimestampNanoseconds);
        }
        return best;
    }

    private static (long Length, long Ticks)? ReadStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc.Ticks) : null;
        }
        catch (IOException) { return null; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private sealed class Builder
    {
        private readonly Dictionary<(int, uint, bool), long> _ids = [];
        private readonly List<TraceTimeCheckpoint> _checkpoints = [];
        private readonly List<TraceIndexSpan> _errors = [];
        private readonly List<TraceIndexSpan> _gaps = [];
        private long _count, _first, _last, _previous;
        private bool _inOrder = true, _truncated;
        private long _errorStart = -1, _errorEnd, _errorFrames;
        private readonly int _interval;
        private TraceSeekStart? _pendingSeek;
        private long _lastByteCheckpointFrame = -1;

        public Builder(int checkpointInterval) => _interval = Math.Max(1, checkpointInterval);

        public long Count => _count;

        /// <summary>The importer reports a point from which reading can restart; it is used when the next frame is
        /// the one it describes and enough frames have passed since the last such point.</summary>
        public void NoteSeekPoint(TraceSeekStart start) => _pendingSeek = start;

        public void Add(CanFrame f)
        {
            var ts = f.TimestampNanoseconds;
            if (_count == 0) { _first = ts; }
            else
            {
                if (ts < _previous) _inOrder = false;
                else if (unchecked((ulong)(ts - _previous)) >= (ulong)GapThresholdNanoseconds) AddSpan(_gaps, new TraceIndexSpan(_previous, ts, 1));
            }
            long? byteOffset = null;
            if (_pendingSeek is { } pending && pending.FrameIndex == _count && _count > 0 &&
                _count - Math.Max(_lastByteCheckpointFrame, 0) >= _interval)
            {
                byteOffset = pending.ByteOffset;
                _lastByteCheckpointFrame = _count;
            }
            _pendingSeek = null;
            if (_count % _interval == 0 || byteOffset is not null) _checkpoints.Add(new TraceTimeCheckpoint(_count, ts, byteOffset));
            _previous = ts;
            _last = ts;
            var key = (f.Channel, f.Identifier, f.IsExtended);
            _ids[key] = _ids.GetValueOrDefault(key) + 1;
            if (f.IsError)
            {
                if (_errorStart >= 0 && ts >= _errorEnd && unchecked((ulong)(ts - _errorEnd)) <= (ulong)GapThresholdNanoseconds)
                { _errorEnd = ts; _errorFrames++; }
                else
                {
                    FlushError();
                    (_errorStart, _errorEnd, _errorFrames) = (ts, ts, 1);
                }
            }
            _count++;
        }

        private void FlushError()
        {
            if (_errorStart >= 0) AddSpan(_errors, new TraceIndexSpan(_errorStart, _errorEnd, _errorFrames));
            _errorStart = -1;
        }

        private void AddSpan(List<TraceIndexSpan> list, TraceIndexSpan span)
        {
            if (list.Count < MaxSpans) { list.Add(span); return; }
            _truncated = true;
            var last = list[^1];
            list[^1] = new TraceIndexSpan(last.StartNanoseconds, Math.Max(last.EndNanoseconds, span.EndNanoseconds), last.Frames + span.Frames);
        }

        public TraceSidecarIndex Complete(string tracePath)
        {
            FlushError();
            var stamp = ReadStamp(tracePath);
            return new TraceSidecarIndex
            {
                SourceLength = stamp?.Length ?? 0,
                SourceLastWriteUtcTicks = stamp?.Ticks ?? 0,
                FrameCount = _count,
                FirstTimestampNanoseconds = _count == 0 ? 0 : _first,
                LastTimestampNanoseconds = _count == 0 ? 0 : _last,
                TimestampsInOrder = _inOrder,
                Checkpoints = _checkpoints,
                IdHistogram = _ids.OrderBy(k => k.Key.Item1).ThenBy(k => k.Key.Item3).ThenBy(k => k.Key.Item2)
                    .Select(k => new TraceIndexIdCount(k.Key.Item1, k.Key.Item2, k.Key.Item3, k.Value)).ToList(),
                ErrorSpans = _errors,
                GapSpans = _gaps,
                SpansTruncated = _truncated
            };
        }
    }
}
