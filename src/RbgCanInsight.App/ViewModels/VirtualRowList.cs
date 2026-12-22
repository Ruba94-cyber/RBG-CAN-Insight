using System.Collections;
using RbgCanInsight.Analysis;
using RbgCanInsight.Dbc;
using RbgCanInsight.Domain;

namespace RbgCanInsight.App.ViewModels;

/// <summary>
/// Read-only IList facade over the loaded frames (optionally through a filtered index array)
/// that materialises <see cref="TraceRowViewModel"/> items on demand, so a multi-million-frame
/// trace can be bound to a virtualised DataGrid without creating one view-model per frame.
/// A small MRU cache keeps the rows around the viewport warm.
///
/// This previously replaced its own bound instance on every playback tick, forcing the DataGrid
/// through a full, measured 300-700 ms Reset regardless of trace size (see "Measured Performance
/// Findings" in docs/CANALYZER_PARITY_ROADMAP.md). An attempt to fix this by implementing
/// <c>INotifyCollectionChanged</c> and growing this same instance in place was built, benchmarked
/// with the harness that found the problem, and reverted: WPF's default <c>ICollectionView</c>
/// rejects a batched "range" Add (throws <c>NotSupportedException</c>), and raising one
/// single-item Add event per newly revealed row measured no better — slightly worse, in fact —
/// than the Reset it was meant to replace, both at 20,000 and 500,000 frames. Left as a documented,
/// measured dead end rather than a silent regression; a real fix likely needs to bypass
/// <c>ICollectionView</c> entirely (a custom virtualizing panel reading straight from this list).
/// </summary>
/// <remarks>
/// Ghost rows (Latest per ID): the list can additionally carry display-only ghost rows, each placed
/// directly below its parent (latest) row. Two index spaces therefore exist. The public members
/// <see cref="Count"/>, <see cref="this[int]"/>, <see cref="FrameIndexAt"/>,
/// <see cref="PositionOfFrameIndex"/> and the generic enumerators address REAL rows only (identical
/// to <see cref="RealCount"/>/<see cref="RealRows"/>), so selection, find, export, counts, markers and
/// Data Studio never see a ghost. Only the non-generic <see cref="IList"/> face, which the WPF grid
/// consumes, addresses the display sequence (real rows plus ghosts).
/// </remarks>
public sealed class VirtualRowList : IList, IList<TraceRowViewModel>, IReadOnlyList<TraceRowViewModel>
{
    private readonly IReadOnlyList<CanFrame> _frames;
    private readonly int[]? _filteredIndices;
    private readonly int? _visibleCount;
    private readonly IReadOnlyList<DbcDecoder> _decoders;
    private readonly int[] _previousSameKeyIndex;
    private readonly Func<int, MarkerCategory?> _isMarked;
    private readonly Func<int, bool> _isExpanded;
    private readonly Action<int, bool> _setExpanded;
    private readonly Func<int, string?>? _didNameResolver;
    private readonly RbgCanInsight.Diagnostics.CatalogUdsInterpreter? _catalog;
    private readonly Func<int, uint, bool, bool>? _isDiagnosticId;
    private readonly TraceTimeDisplayMode _timeDisplayMode;
    private readonly long _traceStartTimestampNanoseconds;
    private readonly Func<int, (int Offset, int Count)?>? _selectedSourceByteRange;
    private readonly Func<int, string?>? _rowColour;
    private readonly Func<int, string?>? _sourceFile;
    private readonly Func<int, string?>? _sourceEvidence;
    private readonly GhostRow[] _ghosts;
    private readonly int[] _ghostParentPosition;
    private readonly Dictionary<(int FrameIndex, int ParentFrameIndex), int>? _ghostDisplayIndex;
    private TraceRowViewModel?[]? _ghostRows;
    private RealRowList? _realRows;
    private readonly Dictionary<int, TraceRowViewModel> _cache = [];
    private readonly Queue<int> _cacheOrder = new();
    private const int CacheCapacity = 4_096;

    public VirtualRowList(
        IReadOnlyList<CanFrame> frames,
        IReadOnlyList<DbcDecoder> decoders,
        int[]? previousSameKeyIndex = null,
        int[]? filteredIndices = null,
        Func<int, MarkerCategory?>? isMarked = null,
        Func<int, bool>? isExpanded = null,
        Action<int, bool>? setExpanded = null,
        int? visibleCount = null,
        Func<int, string?>? didNameResolver = null,
        Func<int, uint, bool, bool>? isDiagnosticId = null,
        TraceTimeDisplayMode timeDisplayMode = TraceTimeDisplayMode.Absolute,
        long traceStartTimestampNanoseconds = 0,
        Func<int, (int Offset, int Count)?>? selectedSourceByteRange = null,
        Func<int, string?>? rowColour = null,
        Func<int, string?>? sourceFile = null,
        Func<int, string?>? sourceEvidence = null,
        IReadOnlyList<GhostRow>? ghosts = null,
        RbgCanInsight.Diagnostics.CatalogUdsInterpreter? catalog = null)
    {
        _catalog = catalog;
        _rowColour = rowColour;
        _sourceFile = sourceFile;
        _sourceEvidence = sourceEvidence;
        _frames = frames;
        _decoders = decoders;
        _previousSameKeyIndex = previousSameKeyIndex ?? [];
        _filteredIndices = filteredIndices;
        _visibleCount = visibleCount;
        _isMarked = isMarked ?? (_ => null);
        _isExpanded = isExpanded ?? (_ => false);
        _setExpanded = setExpanded ?? ((_, _) => { });
        _didNameResolver = didNameResolver;
        _isDiagnosticId = isDiagnosticId;
        _timeDisplayMode = timeDisplayMode;
        _traceStartTimestampNanoseconds = traceStartTimestampNanoseconds;
        _selectedSourceByteRange = selectedSourceByteRange;
        (_ghosts, _ghostParentPosition, _ghostDisplayIndex) = ResolveGhosts(ghosts);
    }

    /// <summary>Keeps only ghosts whose parent is a visible real row, ordered by that row's position.</summary>
    private (GhostRow[] Ghosts, int[] ParentPositions, Dictionary<(int FrameIndex, int ParentFrameIndex), int>? DisplayIndex) ResolveGhosts(IReadOnlyList<GhostRow>? ghosts)
    {
        if (ghosts is null || ghosts.Count == 0)
        {
            return ([], [], null);
        }

        var resolved = new List<(int Position, GhostRow Ghost)>(ghosts.Count);
        for (var i = 0; i < ghosts.Count; i++)
        {
            var ghost = ghosts[i];
            var position = PositionOfFrameIndex(ghost.ParentFrameIndex);
            if (position >= 0 && ghost.FrameIndex >= 0 && ghost.FrameIndex < _frames.Count)
            {
                resolved.Add((position, ghost));
            }
        }

        if (resolved.Count == 0)
        {
            return ([], [], null);
        }

        resolved.Sort((a, b) => a.Position.CompareTo(b.Position));
        var count = resolved.Count;
        var resolvedGhosts = new GhostRow[count];
        var parentPositions = new int[count];
        var displayIndex = new Dictionary<(int FrameIndex, int ParentFrameIndex), int>(count);
        for (var g = 0; g < count; g++)
        {
            var (position, ghost) = resolved[g];
            resolvedGhosts[g] = ghost;
            parentPositions[g] = position;
            displayIndex.TryAdd((ghost.FrameIndex, ghost.ParentFrameIndex), position + g + 1);
        }

        return (resolvedGhosts, parentPositions, displayIndex);
    }

    /// <summary>Number of real (non-ghost) rows. Same as <see cref="Count"/>.</summary>
    public int RealCount => Count;

    /// <summary>Number of display-only ghost rows.</summary>
    public int GhostCount => _ghosts.Length;

    /// <summary>Real rows addressed by real position, without ghosts. Cheap, cached wrapper.</summary>
    public RealRowList RealRows => _realRows ??= new RealRowList(this);

    /// <summary>Real rows plus ghost rows, as the grid sees them.</summary>
    public int DisplayCount => Count + _ghosts.Length;

    /// <summary>Row at a display position: a real row or a ghost.</summary>
    public TraceRowViewModel DisplayRowAt(int displayPosition)
    {
        if ((uint)displayPosition >= (uint)DisplayCount)
        {
            throw new ArgumentOutOfRangeException(nameof(displayPosition));
        }

        if (_ghosts.Length == 0)
        {
            return this[displayPosition];
        }

        // Ghost g sits at display position parentPosition[g] + g + 1 (strictly increasing).
        int low = 0, high = _ghosts.Length - 1, found = -1;
        while (low <= high)
        {
            var mid = low + (high - low) / 2;
            if (_ghostParentPosition[mid] + mid + 1 <= displayPosition)
            {
                found = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        if (found >= 0 && _ghostParentPosition[found] + found + 1 == displayPosition)
        {
            return GhostRowAt(found);
        }

        return this[displayPosition - (found + 1)];
    }

    /// <summary>Display position of a real row (by real position).</summary>
    public int DisplayPositionOfRealPosition(int realPosition)
    {
        if (realPosition < 0 || realPosition >= Count)
        {
            return -1;
        }

        // Ghosts whose parent lies before this row precede it.
        int low = 0, high = _ghostParentPosition.Length;
        while (low < high)
        {
            var mid = low + (high - low) / 2;
            if (_ghostParentPosition[mid] < realPosition) low = mid + 1; else high = mid;
        }

        return realPosition + low;
    }

    private TraceRowViewModel GhostRowAt(int ghostIndex)
    {
        _ghostRows ??= new TraceRowViewModel?[_ghosts.Length];
        if (_ghostRows[ghostIndex] is { } existing)
        {
            return existing;
        }

        var ghost = _ghosts[ghostIndex];
        var row = new TraceRowViewModel(
            ghost.FrameIndex, _frames, _decoders, _previousSameKeyIndex,
            isMarked: null, isExpanded: null, setExpanded: null,
            _didNameResolver, _isDiagnosticId, _timeDisplayMode, _traceStartTimestampNanoseconds,
            previousRowFrameIndex: -1, rowColour: null, sourceFile: _sourceFile, sourceEvidence: _sourceEvidence,
            isGhost: true, parentFrameIndex: ghost.ParentFrameIndex, ghostOpacity: ghost.Opacity, catalog: _catalog);
        _ghostRows[ghostIndex] = row;
        return row;
    }

    private int DisplayIndexOf(TraceRowViewModel item)
    {
        if (item.IsGhost)
        {
            return _ghostDisplayIndex is not null &&
                   _ghostDisplayIndex.TryGetValue((item.FrameIndex, item.ParentFrameIndex), out var index)
                ? index
                : -1;
        }

        return DisplayPositionOfRealPosition(PositionOfFrameIndex(item.FrameIndex));
    }

    public int Count => _filteredIndices is { } indices
        ? Math.Min(_visibleCount ?? indices.Length, indices.Length)
        : Math.Min(_visibleCount ?? _frames.Count, _frames.Count);

    /// <summary>Maps a list position to the underlying frame index.</summary>
    public int FrameIndexAt(int position) => _filteredIndices?[position] ?? position;

    /// <summary>Finds the list position of a frame index (identity without a filter).</summary>
    public int PositionOfFrameIndex(int frameIndex)
    {
        if (_filteredIndices is null)
        {
            return frameIndex >= 0 && frameIndex < Count ? frameIndex : -1;
        }

        // A filtered result is built once for the full trace. The replay
        // cursor exposes only its prefix, so hidden future frames must not
        // resolve to a visible grid position.
        var position = Array.BinarySearch(_filteredIndices, 0, Count, frameIndex);
        return position >= 0 ? position : -1;
    }

    public TraceRowViewModel this[int index]
    {
        get
        {
            var frameIndex = FrameIndexAt(index);
            if (_cache.TryGetValue(frameIndex, out var cached))
            {
                return cached;
            }

            var row = new TraceRowViewModel(
                frameIndex,
                _frames,
                _decoders,
                _previousSameKeyIndex,
                _isMarked,
                _isExpanded,
                _setExpanded,
                _didNameResolver,
                _isDiagnosticId,
                _timeDisplayMode,
                _traceStartTimestampNanoseconds,
                previousRowFrameIndex: index > 0 ? FrameIndexAt(index - 1) : -1,
                rowColour: _rowColour,
                sourceFile: _sourceFile,
                sourceEvidence: _sourceEvidence,
                catalog: _catalog);
            // The 4,096-row LRU can evict the highlighted raw frame
            // while scrolling a million-frame trace. Restore the exact
            // source-byte overlay on re-materialization, without caching
            // all frame rows or touching the raw CAN records.
            if (_selectedSourceByteRange?.Invoke(frameIndex) is { } source)
                row.HighlightOriginalSourceBytes(source.Offset, source.Count);
            _cache[frameIndex] = row;
            _cacheOrder.Enqueue(frameIndex);
            while (_cacheOrder.Count > CacheCapacity)
            {
                _cache.Remove(_cacheOrder.Dequeue());
            }

            return row;
        }
        set => throw new NotSupportedException();
    }

    object? IList.this[int index]
    {
        get => DisplayRowAt(index);
        set => throw new NotSupportedException();
    }

    public bool IsReadOnly => true;
    public bool IsFixedSize => true;
    public bool IsSynchronized => false;
    public object SyncRoot => this;

    public IEnumerator<TraceRowViewModel> GetEnumerator()
    {
        for (var index = 0; index < Count; index++)
        {
            yield return this[index];
        }
    }

    // The non-generic faces below are what the WPF grid consumes: they include ghost rows.
    IEnumerator IEnumerable.GetEnumerator()
    {
        for (var index = 0; index < DisplayCount; index++)
        {
            yield return DisplayRowAt(index);
        }
    }

    int ICollection.Count => DisplayCount;

    public int IndexOf(TraceRowViewModel item) => item.IsGhost ? -1 : PositionOfFrameIndex(item.FrameIndex);

    int IList.IndexOf(object? value) => value is TraceRowViewModel row ? DisplayIndexOf(row) : -1;

    public bool Contains(TraceRowViewModel item) => IndexOf(item) >= 0;

    bool IList.Contains(object? value) => value is TraceRowViewModel row && DisplayIndexOf(row) >= 0;

    public void CopyTo(TraceRowViewModel[] array, int arrayIndex)
    {
        for (var index = 0; index < Count; index++)
        {
            array[arrayIndex + index] = this[index];
        }
    }

    void ICollection.CopyTo(Array array, int index)
    {
        for (var i = 0; i < DisplayCount; i++)
        {
            array.SetValue(DisplayRowAt(i), index + i);
        }
    }

    public void Add(TraceRowViewModel item) => throw new NotSupportedException();
    int IList.Add(object? value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public void Insert(int index, TraceRowViewModel item) => throw new NotSupportedException();
    void IList.Insert(int index, object? value) => throw new NotSupportedException();
    public bool Remove(TraceRowViewModel item) => throw new NotSupportedException();
    void IList.Remove(object? value) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();

    /// <summary>Read-only view of the real rows (no ghosts) for consumers that bind a list, such as secondary grids.</summary>
    public sealed class RealRowList : IList, IReadOnlyList<TraceRowViewModel>
    {
        private readonly VirtualRowList _owner;

        internal RealRowList(VirtualRowList owner) => _owner = owner;

        public int Count => _owner.Count;
        public TraceRowViewModel this[int index] => _owner[index];
        object? IList.this[int index]
        {
            get => _owner[index];
            set => throw new NotSupportedException();
        }

        public bool IsReadOnly => true;
        public bool IsFixedSize => true;
        public bool IsSynchronized => false;
        public object SyncRoot => _owner;
        public IEnumerator<TraceRowViewModel> GetEnumerator() => _owner.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => _owner.GetEnumerator();
        public int IndexOf(object? value) => value is TraceRowViewModel row ? _owner.IndexOf(row) : -1;
        public bool Contains(object? value) => IndexOf(value) >= 0;

        public void CopyTo(Array array, int index)
        {
            for (var i = 0; i < Count; i++) array.SetValue(_owner[i], index + i);
        }

        public int Add(object? value) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
        public void Insert(int index, object? value) => throw new NotSupportedException();
        public void Remove(object? value) => throw new NotSupportedException();
        public void RemoveAt(int index) => throw new NotSupportedException();
    }
}
