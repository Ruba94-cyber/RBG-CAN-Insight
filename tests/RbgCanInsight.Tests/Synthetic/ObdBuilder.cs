using RbgCanInsight.Domain;

namespace RbgCanInsight.Tests.Synthetic;

/// <summary>Builds synthetic OBD-II / ISO-TP frames for decoder tests (no real vehicle data).</summary>
public sealed class ObdBuilder
{
    private long _ts;
    public List<CanFrame> Frames { get; } = [];

    public ObdBuilder Request(params byte[] payload) => Send(0x7DF, payload);
    public ObdBuilder Response(params byte[] payload) => Send(0x7E8, payload);

    public ObdBuilder Send(uint id, byte[] payload)
    {
        if (payload.Length <= 7)
        {
            var d = new byte[8];
            Array.Fill(d, (byte)0x55);
            d[0] = (byte)payload.Length;
            payload.CopyTo(d, 1);
            Frames.Add(new CanFrame(0, id, d, _ts += 1_000_000, CanFrameFlags.None));
            return this;
        }
        var first = new byte[8];
        first[0] = (byte)(0x10 | (payload.Length >> 8));
        first[1] = (byte)payload.Length;
        payload.AsSpan(0, 6).CopyTo(first.AsSpan(2));
        Frames.Add(new CanFrame(0, id, first, _ts += 1_000_000, CanFrameFlags.None));
        var offset = 6;
        var sn = 1;
        while (offset < payload.Length)
        {
            var d = new byte[8];
            Array.Fill(d, (byte)0x55);
            d[0] = (byte)(0x20 | (sn++ & 0xF));
            var n = Math.Min(7, payload.Length - offset);
            payload.AsSpan(offset, n).CopyTo(d.AsSpan(1));
            offset += n;
            Frames.Add(new CanFrame(0, id, d, _ts += 1_000_000, CanFrameFlags.None));
        }
        return this;
    }
}
