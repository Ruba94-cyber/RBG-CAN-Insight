using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using RbgCanInsight.Domain;

namespace RbgCanInsight.TraceIO;

public sealed record TraceIndexIdCount(int Channel, uint Identifier, bool IsExtended, long Frames);

/// <summary>A time range with a frame count: error frames close together, or the silence between two frames.</summary>
public sealed record TraceIndexSpan(long StartNanoseconds, long EndNanoseconds, long Frames);

/// <summary>"Frame number <see cref="FrameIndex"/> has this timestamp": a sparse time to frame map.</summary>
public sealed record TraceTimeCheckpoint(long FrameIndex, long TimestampNanoseconds);

/// <summary>
/// Sidecar summary of a trace file (<c>name.ext.rbgidx</c>, JSON): frame count, time range, whether timestamps are in order,
/// a sparse time-to-frame map, the identifier histogram and the error and gap spans. It lets the application answer
/// "what is in this file and where is time T" on reopen without reading the file again, and lets a windowed load stop reading
/// once it is past the window. The index is a cache: it records the size and last-write time of the file it describes and is
/// ignored (never trusted) when either differs, when its version is unknown or when it cannot be read.
/// </summary>
public sealed class TraceSidecarIndex
{
    public const int CurrentVersion = 1;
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
    public static TraceSidecarIndex Build(string tracePath, IEnumerable<CanFrame> frames, CancellationToken cancellationToken = default)
    {
        var builder = new Builder();
        foreach (var f in frames)
        {
            builder.Add(f);
            if ((builder.Count & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
        }
        return builder.Complete(tracePath);
    }

    public static async Task<TraceSidecarIndex> BuildAsync(string tracePath, CancellationToken cancellationToken = default)
    {
        var stamp = ReadStamp(tracePath);
        var builder = new Builder();
        await foreach (var f in TraceImporter.ReadAsync(tracePath, cancellationToken).ConfigureAwait(false))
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
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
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
        try { loaded = JsonSerializer.Deserialize<TraceSidecarIndex>(File.ReadAllText(path), JsonOptions); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            reason = "index unreadable";
            return false;
        }
        if (loaded is null) { reason = "index empty"; return false; }
        if (loaded.Version != CurrentVersion) { reason = "index version " + loaded.Version.ToString(CultureInfo.InvariantCulture) + " not supported"; return false; }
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
        private long _min = long.MaxValue, _max = long.MinValue;
        private bool _inOrder = true, _truncated;
        private long _errorStart = -1, _errorEnd, _errorFrames;

        public long Count => _count;

        public void Add(CanFrame f)
        {
            var ts = f.TimestampNanoseconds;
            if (_count == 0) { _first = ts; }
            else
            {
                if (ts < _previous) _inOrder = false;
                else if (ts - _previous >= GapThresholdNanoseconds) AddSpan(_gaps, new TraceIndexSpan(_previous, ts, 1));
            }
            if (_count % DefaultCheckpointInterval == 0) _checkpoints.Add(new TraceTimeCheckpoint(_count, ts));
            _previous = ts;
            _last = ts;
            _min = Math.Min(_min, ts);
            _max = Math.Max(_max, ts);
            var key = (f.Channel, f.Identifier, f.IsExtended);
            _ids[key] = _ids.GetValueOrDefault(key) + 1;
            if (f.IsError)
            {
                if (_errorStart >= 0 && ts - _errorEnd <= GapThresholdNanoseconds) { _errorEnd = ts; _errorFrames++; }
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
