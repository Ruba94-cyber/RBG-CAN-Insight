using System.Buffers.Binary;
using System.Text;

namespace RbgCanInsight.TraceIO.Sessions;

/// <summary>Absolute (wall-clock, UTC) time information read from a log file header without decoding any frames.</summary>
/// <param name="StartUnixNanoseconds">Recording start as nanoseconds since 1970-01-01 UTC; null when the file carries none.</param>
/// <param name="EndUnixNanoseconds">Recording end when the header states it; null when unknown.</param>
/// <param name="Error">Set when the header could not be read at all (corrupt / not this format).</param>
public sealed record LogFileTimeInfo(long? StartUnixNanoseconds, long? EndUnixNanoseconds, string? Error = null)
{
    public static LogFileTimeInfo None { get; } = new(null, null);
    public bool HasAbsoluteStart => StartUnixNanoseconds is not null;
    public bool IsUnreadable => Error is not null;
}

/// <summary>Cheap header probes that find a log file's absolute start time. MF4 reads the header block's
/// <c>hd_start_time_ns</c>; BLF reads the LOGG header's measurement start/stop SYSTEMTIME. Other formats carry
/// no portable absolute time and report <see cref="LogFileTimeInfo.None"/>.</summary>
public static class LogTimeProbe
{
    private const long NanosecondsPerMinute = 60_000_000_000L;
    private const int MdfHeaderBlockOffset = 64;

    public static async Task<LogFileTimeInfo> ProbeAsync(
        ILogFileProvider provider, LogFileEntry entry, LogFormat format, CancellationToken cancellationToken = default)
    {
        if (format is not (LogFormat.Mf4 or LogFormat.Blf)) return LogFileTimeInfo.None;
        try
        {
            await using var stream = await provider.OpenReadAsync(entry, cancellationToken);
            return Probe(stream, format);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new LogFileTimeInfo(null, null, "The file could not be read: " + ex.Message);
        }
    }

    /// <summary>Probes a seekable stream. Never throws on malformed content: the result carries an error text instead.</summary>
    public static LogFileTimeInfo Probe(Stream stream, LogFormat format)
    {
        try
        {
            return format switch
            {
                LogFormat.Mf4 => ProbeMdf4(stream),
                LogFormat.Blf => ProbeBlf(stream),
                _ => LogFileTimeInfo.None
            };
        }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or ArgumentException
                                       or OverflowException)
        {
            return new LogFileTimeInfo(null, null, ex.Message);
        }
    }

    /// <summary>MDF4: the header block (##HD) sits at file offset 64; its data section starts after the link table
    /// (6 links = file offset 136) with <c>hd_start_time_ns</c> (u64), tz offset (i16, minutes), DST offset (i16),
    /// time flags (u8; bit 0 = start time is local, bit 1 = offsets valid). 0 means the logger did not record a time.</summary>
    public static LogFileTimeInfo ProbeMdf4(Stream stream)
    {
        if (stream.Length < MdfHeaderBlockOffset + 24)
            throw new InvalidDataException("Not an MDF file.");
        Span<byte> ident = stackalloc byte[16];
        stream.Position = 0;
        stream.ReadExactly(ident);
        var magic = Encoding.ASCII.GetString(ident[..8]);
        if (!magic.StartsWith("MDF", StringComparison.Ordinal) && magic != "UnFinMF ")
            throw new InvalidDataException("Not an MDF file.");
        if (!Encoding.ASCII.GetString(ident.Slice(8, 4)).Trim().StartsWith('4'))
            throw new InvalidDataException("Only MDF 4.x files carry a usable start time.");

        Span<byte> header = stackalloc byte[24];
        stream.Position = MdfHeaderBlockOffset;
        stream.ReadExactly(header);
        if (!header[..4].SequenceEqual("##HD"u8))
            throw new InvalidDataException("The MDF header block is missing.");
        var blockLength = BinaryPrimitives.ReadUInt64LittleEndian(header[8..]);
        var links = BinaryPrimitives.ReadUInt64LittleEndian(header[16..]);
        if (links > 64 || blockLength < 24 + links * 8)
            throw new InvalidDataException("The MDF header block is malformed.");
        var dataLength = (long)(blockLength - 24 - links * 8);
        var dataStart = MdfHeaderBlockOffset + 24 + (long)links * 8;
        if (dataLength < 8 || dataStart + 8 > stream.Length) return LogFileTimeInfo.None;

        var want = (int)Math.Min(dataLength, 13);
        Span<byte> data = stackalloc byte[13];
        stream.Position = dataStart;
        stream.ReadExactly(data[..want]);
        var start = BinaryPrimitives.ReadUInt64LittleEndian(data);
        if (start == 0 || start > long.MaxValue) return LogFileTimeInfo.None;
        var utc = (long)start;
        if (want >= 13)
        {
            var flags = data[12];
            if ((flags & 1) != 0 && (flags & 2) != 0)
            {
                var offsetMinutes = BinaryPrimitives.ReadInt16LittleEndian(data[8..]) +
                                    BinaryPrimitives.ReadInt16LittleEndian(data[10..]);
                utc -= offsetMinutes * NanosecondsPerMinute;
            }
        }

        return new LogFileTimeInfo(utc, null);
    }

    /// <summary>BLF: the LOGG header holds the measurement start (offset 40) and stop (offset 56)
    /// times as 16-byte SYSTEMTIME records (eight u16: year, month, weekday, day, hour, minute, second, ms), UTC.
    /// An all-zero or invalid value means "not recorded".</summary>
    public static LogFileTimeInfo ProbeBlf(Stream stream)
    {
        if (stream.Length < 8) throw new InvalidDataException("The file is too short to be a BLF log.");
        Span<byte> head = stackalloc byte[72];
        stream.Position = 0;
        stream.ReadExactly(head[..8]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(head) != 0x47474F4C)
            throw new InvalidDataException("Not a BLF file (missing LOGG signature).");
        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
        if (headerSize < 72 || headerSize > stream.Length)
            throw new InvalidDataException("Invalid BLF file header size.");
        stream.ReadExactly(head[8..]);
        // headerSize >= 72 guarantees these 72 bytes exist.
        var start = SystemTimeToUnixNs(head.Slice(40, 16));
        var end = SystemTimeToUnixNs(head.Slice(56, 16));
        if (start is null) return new LogFileTimeInfo(null, null);
        if (end is not null && end < start) end = null;
        return new LogFileTimeInfo(start, end);
    }

    internal static long? SystemTimeToUnixNs(ReadOnlySpan<byte> systemTime)
    {
        int year = BinaryPrimitives.ReadUInt16LittleEndian(systemTime),
            month = BinaryPrimitives.ReadUInt16LittleEndian(systemTime[2..]),
            day = BinaryPrimitives.ReadUInt16LittleEndian(systemTime[6..]),
            hour = BinaryPrimitives.ReadUInt16LittleEndian(systemTime[8..]),
            minute = BinaryPrimitives.ReadUInt16LittleEndian(systemTime[10..]),
            second = BinaryPrimitives.ReadUInt16LittleEndian(systemTime[12..]),
            millisecond = BinaryPrimitives.ReadUInt16LittleEndian(systemTime[14..]);
        if (year < 1970 || month is < 1 or > 12 || day is < 1 or > 31 || hour > 23 || minute > 59 ||
            second > 59 || millisecond > 999)
            return null;
        try
        {
            var time = new DateTime(year, month, day, hour, minute, second, millisecond, DateTimeKind.Utc);
            return (time - DateTime.UnixEpoch).Ticks * 100L;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
