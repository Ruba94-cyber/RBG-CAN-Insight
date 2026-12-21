namespace RbgCanInsight.TraceIO.Doip;

/// <summary>DoIP payload type (ISO 13400-2). Values not listed stay <see cref="Unknown"/> with the raw number kept.</summary>
public enum DoipPayloadType : ushort
{
    GenericHeaderNack = 0x0000,
    VehicleIdentificationRequest = 0x0001,
    VehicleIdentificationRequestByEid = 0x0002,
    VehicleIdentificationRequestByVin = 0x0003,
    VehicleAnnouncement = 0x0004,
    RoutingActivationRequest = 0x0005,
    RoutingActivationResponse = 0x0006,
    AliveCheckRequest = 0x0007,
    AliveCheckResponse = 0x0008,
    EntityStatusRequest = 0x4001,
    EntityStatusResponse = 0x4002,
    PowerModeInformationRequest = 0x4003,
    PowerModeInformationResponse = 0x4004,
    DiagnosticMessage = 0x8001,
    DiagnosticPositiveAck = 0x8002,
    DiagnosticNegativeAck = 0x8003,
    Unknown = 0xFFFF
}

public enum DoipTransport { Tcp, Udp }

/// <summary>One DoIP message found in a capture. <see cref="SourceAddress"/> / <see cref="TargetAddress"/> are the
/// logical addresses of diagnostic messages and acknowledgments (and the tester address of routing activation).</summary>
public sealed record DoipMessage(
    long TimestampNanoseconds,
    DoipTransport Transport,
    string SourceEndpoint,
    string DestinationEndpoint,
    byte ProtocolVersion,
    ushort RawPayloadType,
    DoipPayloadType PayloadType,
    string Name,
    byte[] Payload,
    ushort? SourceAddress,
    ushort? TargetAddress,
    string Detail,
    int PacketIndex);

/// <summary>One UDS message carried by a DoIP diagnostic message (0x8001).</summary>
public sealed record DoipUdsMessage(
    long TimestampNanoseconds,
    ushort SourceAddress,
    ushort TargetAddress,
    byte[] Payload,
    string SourceEndpoint,
    string DestinationEndpoint,
    int PacketIndex);

public sealed record DoipCaptureResult(
    IReadOnlyList<DoipMessage> Messages,
    IReadOnlyList<DoipUdsMessage> UdsMessages,
    IReadOnlyList<string> Issues,
    long PacketCount,
    long SkippedPackets)
{
    public static DoipCaptureResult Empty { get; } = new([], [], [], 0, 0);
    public bool HasDoip => Messages.Count > 0;
}
