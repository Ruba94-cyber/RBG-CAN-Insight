using System.Text;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using RbgCanInsight.Tests.Synthetic;

namespace RbgCanInsight.Tests.R2.C2;

/// <summary>Synthetic diagnostic traces shared by the C2 tests (reports, CLI workflow, queries, alignment).</summary>
internal static class C2Fixtures
{
    public const string Vin = "SYNTH0000TEST1234";
    public const uint Req = 0x7E0, Res = 0x7E8, Req2 = 0x7E1, Res2 = 0x7E9;

    public static byte[] ReadDid(int did) => [0x22, (byte)(did >> 8), (byte)did];

    public static byte[] DidResponse(int did, params byte[] data) => [0x62, (byte)(did >> 8), (byte)did, .. data];

    /// <summary>VIN read, a read of an unsupported DID (NRC 0x31), a DTC read, a security attempt that is rejected and a
    /// small download, all on one ECU, plus a second ECU answering a software-version read.</summary>
    public static List<CanFrame> DiagnosticTrace(double startMs = 100)
    {
        var b = new TraceBuilder().At(startMs);
        b.UdsExchange(Req, Res, ReadDid(0xF190), DidResponse(0xF190, Encoding.ASCII.GetBytes(Vin))).Advance(20);
        b.UdsNegative(Req, Res, ReadDid(0xF191), 0x31).Advance(20);
        b.UdsExchange(Req, Res, [0x19, 0x02, 0xFF], [0x59, 0x02, 0xFF, 0x04, 0x20, 0x00, 0x09]).Advance(20);
        b.UdsExchange(Req, Res, [0x27, 0x01], [0x67, 0x01, 0xAA, 0xBB]).Advance(5);
        b.UdsNegative(Req, Res, [0x27, 0x02, 0x11, 0x22], 0x35).Advance(20);
        b.UdsExchange(Req, Res, [0x34, 0x00, 0x44, 0x00, 0x00, 0x10, 0x00, 0x00, 0x00, 0x01, 0x00], [0x74, 0x20, 0x01, 0x00]).Advance(5);
        b.UdsExchange(Req, Res, [0x36, 0x01, 1, 2, 3, 4], [0x76, 0x01]).Advance(5);
        b.UdsExchange(Req, Res, [0x37], [0x77]).Advance(20);
        b.UdsNegative(Req, Res, ReadDid(0xF192), 0x24).Advance(20);
        b.UdsExchange(Req2, Res2, ReadDid(0xF189), DidResponse(0xF189, Encoding.ASCII.GetBytes("SW-1.2.3"))).Advance(20);
        return b.ToFrames();
    }

    public static async Task<string> WriteAscAsync(string path, IReadOnlyList<CanFrame> frames)
    {
        await TraceExporter.WriteAscAsync(path, frames);
        return path;
    }
}
