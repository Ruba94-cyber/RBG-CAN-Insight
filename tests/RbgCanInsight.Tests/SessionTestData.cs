using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;

namespace RbgCanInsight.Tests;

/// <summary>Synthetic log files and a disposable folder for the log-session tests. Nothing here is real log data.</summary>
internal sealed class TempLogFolder : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "rbg-sessions-" + Guid.NewGuid().ToString("N"));

    public TempLogFolder() => Directory.CreateDirectory(Root);

    public string PathOf(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    public string Ensure(string relative)
    {
        var path = PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    public async Task<string> Mf4Async(string relative, long? startUnixNs, params (long Ns, uint Id)[] frames)
    {
        var path = Ensure(relative);
        var list = frames.Select((f, i) => new CanFrame(0, f.Id, [(byte)i], f.Ns)).ToList();
        await Mdf4Writer.WriteAsync(path, list,
            options: new Mdf4WriteOptions(StartTimeUtcNanoseconds: startUnixNs ?? 0));
        return path;
    }

    public string Blf(string relative, DateTime? start, DateTime? stop, params (long Ns, uint Id)[] frames)
    {
        var path = Ensure(relative);
        File.WriteAllBytes(path, SessionTestData.BuildBlf(start, stop, frames));
        return path;
    }

    public string Asc(string relative, params (double Seconds, uint Id)[] frames)
    {
        var path = Ensure(relative);
        var sb = new StringBuilder("date Mon Jan 1 00:00:00.000 am 2024\nbase hex  timestamps absolute\n");
        foreach (var (seconds, id) in frames)
            sb.Append(System.Globalization.CultureInfo.InvariantCulture,
                $"   {seconds:F6} 1  {id:X3}             Rx   d 1 AA\n");
        File.WriteAllText(path, sb.ToString());
        return path;
    }

    public string Text(string relative, string content = "x")
    {
        var path = Ensure(relative);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { }
    }
}

internal static class SessionTestData
{
    public static readonly DateTime T0 = new(2024, 3, 5, 10, 0, 0, DateTimeKind.Utc);

    public static long UnixNs(DateTime utc) => (utc - DateTime.UnixEpoch).Ticks * 100L;

    public static byte[] SystemTime(DateTime? time)
    {
        var bytes = new byte[16];
        if (time is not { } t) return bytes;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)t.Year);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), (ushort)t.Month);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), (ushort)t.DayOfWeek);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), (ushort)t.Day);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), (ushort)t.Hour);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(10), (ushort)t.Minute);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), (ushort)t.Second);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(14), (ushort)t.Millisecond);
        return bytes;
    }

    public static byte[] BuildBlf(DateTime? start, DateTime? stop, params (long Ns, uint Id)[] frames)
    {
        using var stream = new MemoryStream();
        var header = new byte[144];
        "LOGG"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 144);
        SystemTime(start).CopyTo(header, 40);
        SystemTime(stop).CopyTo(header, 56);
        stream.Write(header);
        foreach (var (ns, id) in frames)
        {
            var body = new byte[32];
            BinaryPrimitives.WriteUInt32LittleEndian(body, 2);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(6), 1);
            BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(8), (ulong)ns);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(16), 1);
            body[19] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(20), id);
            body[24] = 0x5A;
            var obj = new byte[16 + body.Length];
            "LOBJ"u8.CopyTo(obj);
            BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(4), 32);
            BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(6), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(8), (uint)obj.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(12), 1);
            body.CopyTo(obj.AsSpan(16));
            stream.Write(obj);
            stream.Write(new byte[(4 - obj.Length % 4) % 4]);
        }

        return stream.ToArray();
    }

    /// <summary>Patches the MDF4 header block time fields of an existing file (offsets per the MDF 4.1 header block).</summary>
    public static void PatchMdfTime(string path, long startNs, short tzMinutes, short dstMinutes, byte flags)
    {
        var bytes = File.ReadAllBytes(path);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(136), (ulong)startNs);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(144), tzMinutes);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(146), dstMinutes);
        bytes[148] = flags;
        File.WriteAllBytes(path, bytes);
    }

    public static async Task<List<CanFrame>> ReadAllAsync(string path)
    {
        var list = new List<CanFrame>();
        await foreach (var frame in TraceImporter.ReadAsync(path)) list.Add(frame);
        return list;
    }
}
