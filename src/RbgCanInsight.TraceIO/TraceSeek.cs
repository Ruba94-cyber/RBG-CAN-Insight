namespace RbgCanInsight.TraceIO;

/// <summary>A point inside a trace file from which reading can start without reading what precedes it.
/// <see cref="ByteOffset"/> is format specific: for BLF the file offset of a top-level object header (the start of a
/// LOG_CONTAINER or of a plain object) at which no object is split across containers; for MF4 the file offset of a data
/// block (DT, DV or DZ) that begins on a record boundary. <see cref="FrameIndex"/> is the zero-based number of the first
/// frame read from that point, so the frame sequence numbers stay identical to a full read.</summary>
public readonly record struct TraceSeekStart(long FrameIndex, long ByteOffset);

/// <summary>Optional hooks of <see cref="TraceImporter.ReadAsync(string, TraceReadOptions, CancellationToken, TraceImportHealth?)"/>.</summary>
public sealed class TraceReadOptions
{
    /// <summary>Start reading here instead of at the beginning (BLF and MF4 only; other formats read from the start and
    /// <see cref="TraceImporter.SupportsSeek"/> says so). An invalid start throws <see cref="InvalidDataException"/>
    /// before the first frame is produced.</summary>
    public TraceSeekStart? Seek { get; init; }

    /// <summary>Called, while reading, at every point from which reading could later start (see
    /// <see cref="TraceSeekStart"/>). The point refers to the next frame that will be produced.</summary>
    public Action<TraceSeekStart>? OnSeekPoint { get; init; }
}
