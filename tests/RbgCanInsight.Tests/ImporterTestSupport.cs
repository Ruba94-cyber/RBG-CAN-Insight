using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;

namespace RbgCanInsight.Tests;

/// <summary>Shared synthetic file builders and read helpers for the importer completeness / fuzz / performance tests.</summary>
internal static class ImporterTestSupport
{
    public static string TempPath(string extension) =>
        Path.Combine(Path.GetTempPath(), $"rbg-imp-{Guid.NewGuid():N}{extension}");

    public static async Task<List<CanFrame>> ReadFileAsync(string path, TraceImportHealth? health = null,
        CancellationToken cancellationToken = default)
    {
        var frames = new List<CanFrame>();
        await foreach (var frame in TraceImporter.ReadAsync(path, cancellationToken, health)) frames.Add(frame);
        return frames;
    }

    public static async Task<List<CanFrame>> ReadBytesAsync(byte[] content, string extension, TraceImportHealth? health = null)
    {
        var path = TempPath(extension);
        await File.WriteAllBytesAsync(path, content);
        try { return await ReadFileAsync(path, health); }
        finally { File.Delete(path); }
    }

    public static async Task<List<CanFrame>> ReadTextAsync(string text, string extension, TraceImportHealth? health = null)
        => await ReadBytesAsync(Encoding.UTF8.GetBytes(text), extension, health);

    public static async Task<byte[]> WriteMf4Async(IEnumerable<CanFrame> frames, Mdf4WriteOptions? options = null)
    {
        var path = TempPath(".mf4");
        try
        {
            await Mdf4Writer.WriteAsync(path, frames, options: options);
            return await File.ReadAllBytesAsync(path);
        }
        finally { File.Delete(path); }
    }

    // ------------------------------------------------------------------ BLF

    public static byte[] WrapObject(uint objectType, byte[] body, ushort headerSize = 16)
    {
        var result = new byte[16 + body.Length];
        "LOBJ"u8.CopyTo(result);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(4), headerSize);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(6), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), (uint)result.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12), objectType);
        body.CopyTo(result.AsSpan(16));
        return result;
    }

    /// <summary>V1 object header remainder (16 bytes, nanosecond timestamp) followed by <paramref name="payload"/>.</summary>
    public static byte[] ObjectBody(ulong timestampNs, byte[] payload)
    {
        var body = new byte[16 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(body, 2);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(6), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(8), timestampNs);
        payload.CopyTo(body.AsSpan(16));
        return body;
    }

    public static byte[] BlfCanMessage(ushort channel, uint id, ulong timestampNs, byte[] data)
    {
        var p = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(p, channel);
        p[3] = (byte)data.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4), id);
        data.CopyTo(p.AsSpan(8));
        return WrapObject(1, ObjectBody(timestampNs, p), 32);
    }

    /// <summary>CAN_ERROR (type 2): channel + length.</summary>
    public static byte[] BlfCanError(ushort channel, ulong timestampNs)
    {
        var p = new byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(p, channel);
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(2), 8);
        return WrapObject(2, ObjectBody(timestampNs, p), 32);
    }

    /// <summary>CAN_ERROR_EXT (type 73).</summary>
    public static byte[] BlfCanErrorExt(ushort channel, ulong timestampNs, uint id, byte ecc, bool eccValid,
        byte[]? data = null)
    {
        data ??= [];
        var p = new byte[32];
        BinaryPrimitives.WriteUInt16LittleEndian(p, channel);
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(2), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4), eccValid ? 1u : 0u);
        p[8] = ecc;
        p[10] = (byte)data.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(16), id);
        data.CopyTo(p.AsSpan(24));
        return WrapObject(73, ObjectBody(timestampNs, p), 32);
    }

    /// <summary>CAN_DRIVER_ERROR (31) or CAN_DRIVER_ERROR_EXT (74).</summary>
    public static byte[] BlfDriverError(ushort channel, ulong timestampNs, byte tec, byte rec, bool extended)
    {
        var p = new byte[extended ? 32 : 8];
        BinaryPrimitives.WriteUInt16LittleEndian(p, channel);
        p[2] = tec;
        p[3] = rec;
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4), 0x1234);
        return WrapObject(extended ? 74u : 31u, ObjectBody(timestampNs, p), 32);
    }

    /// <summary>CAN_FD_ERROR_64 (104) with a V2 (40 byte) object header.</summary>
    public static byte[] BlfFdError64(byte channel, ulong timestampNs, uint id, byte ecc, ushort flags, byte[] data)
    {
        var p = new byte[44 + data.Length];
        p[0] = channel;
        p[2] = (byte)data.Length;
        p[3] = ecc;
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(4), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(12), id);
        data.CopyTo(p.AsSpan(44));
        var body = new byte[24 + p.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(body, 2);
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(8), timestampNs);
        p.CopyTo(body.AsSpan(24));
        return WrapObject(104, body, 40);
    }

    public static byte[] BuildBlf(params byte[][] objects)
    {
        using var stream = new MemoryStream();
        var header = new byte[144];
        "LOGG"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 144);
        stream.Write(header);
        foreach (var obj in objects)
        {
            stream.Write(obj);
            stream.Write(new byte[(4 - obj.Length % 4) % 4]);
        }
        return stream.ToArray();
    }

    /// <summary>Wraps already-built objects into one zlib LOG_CONTAINER.</summary>
    public static byte[] ZlibContainer(params byte[][] contained)
    {
        using var inner = new MemoryStream();
        foreach (var obj in contained)
        {
            inner.Write(obj);
            inner.Write(new byte[(4 - obj.Length % 4) % 4]);
        }
        var raw = inner.ToArray();
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true)) zlib.Write(raw);
        var payload = compressed.ToArray();
        var body = new byte[16 + payload.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(body, 2);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), (uint)raw.Length);
        payload.CopyTo(body.AsSpan(16));
        return WrapObject(10, body);
    }

    // ------------------------------------------------------------------ synthetic traffic

    public static IEnumerable<CanFrame> SyntheticFrames(int count, int errorEvery = 0)
    {
        var payload = new byte[8];
        for (var i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(payload, i);
            var ts = 1_000_000L + i * 1_000L;
            if (errorEvery > 0 && i % errorEvery == errorEvery - 1)
                yield return new CanFrame(i % 2, 0, [], ts, CanFrameFlags.Error);
            else
                yield return new CanFrame(i % 2, (uint)(0x100 + i % 64), payload, ts);
        }
    }
}
