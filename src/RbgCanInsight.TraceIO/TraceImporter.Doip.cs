using RbgCanInsight.TraceIO.Doip;

namespace RbgCanInsight.TraceIO;

public static partial class TraceImporter
{
    /// <summary>Reads DoIP / UDS-over-Ethernet traffic from a pcap or pcapng capture. This is a separate reader:
    /// CAN import of the same file is unaffected, and a capture without DoIP yields an empty result.</summary>
    public static Task<DoipCaptureResult> ReadDoipAsync(string path, CancellationToken cancellationToken = default) =>
        DoipFrameReader.ReadFileAsync(path, cancellationToken);
}
