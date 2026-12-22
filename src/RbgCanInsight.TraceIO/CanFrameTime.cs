using RbgCanInsight.Domain;

namespace RbgCanInsight.TraceIO;

public static class CanFrameTime
{
    /// <summary>A copy of <paramref name="frame"/> with <paramref name="shiftNanoseconds"/> added to its timestamp.</summary>
    public static CanFrame Shifted(in CanFrame frame, long shiftNanoseconds)
    {
        if (shiftNanoseconds == 0) return frame;
        Span<byte> payload = stackalloc byte[64];
        frame.CopyPayloadTo(payload);
        return new CanFrame(
            frame.Channel, frame.Identifier, payload[..frame.DataLength],
            checked(frame.TimestampNanoseconds + shiftNanoseconds), frame.Flags, frame.Sequence,
            frame.DeclaredDataLength)
        {
            ErrorCode = frame.ErrorCode,
            TransmitErrorCount = frame.TransmitErrorCount,
            ReceiveErrorCount = frame.ReceiveErrorCount
        };
    }
}
