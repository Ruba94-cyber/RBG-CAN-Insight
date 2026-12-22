using RbgCanInsight.Tests.Synthetic;

namespace RbgCanInsight.Tests.Events.B3;

/// <summary>Synthetic programming-sequence pieces (no real software, seeds or keys).</summary>
internal static class FlashScenario
{
    public static TraceBuilder Prologue(TraceBuilder t, uint req = B3TestSupport.Req, uint resp = B3TestSupport.Resp) => t
        .UdsExchange(req, resp, [0x10, 0x02], [0x50, 0x02, 0x00, 0x32, 0x01, 0xF4]).Advance(20)
        .UdsExchange(req, resp, [0x27, 0x01], [0x67, 0x01, 0x11, 0x22, 0x33, 0x44]).Advance(10)
        .UdsExchange(req, resp, [0x27, 0x02, 0xAA, 0xBB, 0xCC, 0xDD], [0x67, 0x02]).Advance(10)
        .UdsExchange(req, resp, [0x28, 0x03, 0x01], [0x68, 0x03]).Advance(10)
        .UdsExchange(req, resp, [0x85, 0x02], [0xC5, 0x02]).Advance(10)
        .UdsExchange(req, resp, [0x31, 0x01, 0xFF, 0x00, 0x01], [0x71, 0x01, 0xFF, 0x00, 0x00], p2Milliseconds: 40).Advance(20);

    public static TraceBuilder RequestDownload(TraceBuilder t, uint req = B3TestSupport.Req, uint resp = B3TestSupport.Resp,
        uint address = 0x00080000, uint size = 30, int maxBlock = 64, byte dfi = 0x00) => t
        .UdsExchange(req, resp, [0x34, dfi, 0x44, (byte)(address >> 24), (byte)(address >> 16), (byte)(address >> 8), (byte)address,
            (byte)(size >> 24), (byte)(size >> 16), (byte)(size >> 8), (byte)size],
            [0x74, 0x20, (byte)(maxBlock >> 8), (byte)maxBlock]).Advance(10);

    public static TraceBuilder Block(TraceBuilder t, byte counter, int dataBytes = 10, uint req = B3TestSupport.Req,
        uint resp = B3TestSupport.Resp, double p2 = 5, byte? echo = null)
    {
        var data = new byte[2 + dataBytes];
        data[0] = 0x36;
        data[1] = counter;
        for (var i = 0; i < dataBytes; i++) data[2 + i] = (byte)(i * 7);
        return t.UdsExchange(req, resp, data, [0x76, echo ?? counter], p2).Advance(2);
    }

    public static TraceBuilder BlockRefused(TraceBuilder t, byte counter, byte nrc, int dataBytes = 10,
        uint req = B3TestSupport.Req, uint resp = B3TestSupport.Resp)
    {
        var data = new byte[2 + dataBytes];
        data[0] = 0x36;
        data[1] = counter;
        return t.UdsNegative(req, resp, data, nrc).Advance(2);
    }

    public static TraceBuilder Exit(TraceBuilder t, uint req = B3TestSupport.Req, uint resp = B3TestSupport.Resp) => t
        .UdsExchange(req, resp, [0x37], [0x77]).Advance(10);

    public static TraceBuilder Epilogue(TraceBuilder t, uint req = B3TestSupport.Req, uint resp = B3TestSupport.Resp) => t
        .UdsExchange(req, resp, [0x31, 0x01, 0x02, 0x02, 0x01], [0x71, 0x01, 0x02, 0x02, 0x00]).Advance(10)
        .UdsExchange(req, resp, [0x11, 0x01], [0x51, 0x01]);

    /// <summary>A complete, clean flash of <paramref name="blocks"/> blocks of 10 data bytes.</summary>
    public static TraceBuilder Clean(int blocks = 3, uint req = B3TestSupport.Req, uint resp = B3TestSupport.Resp)
    {
        var t = new TraceBuilder().At(0);
        Prologue(t, req, resp);
        RequestDownload(t, req, resp, size: (uint)(blocks * 10));
        for (var i = 1; i <= blocks; i++) Block(t, (byte)(i & 0xFF), 10, req, resp);
        Exit(t, req, resp);
        return Epilogue(t, req, resp);
    }
}
