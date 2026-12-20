using System.Buffers.Binary;

namespace RbgCanInsight.Domain;

[Flags]
public enum CanFrameFlags : byte
{
    None = 0,
    Extended = 1,
    Remote = 2,
    Error = 4,
    FlexibleDataRate = 8,
    BitRateSwitch = 16,
    /// <summary>Frame was transmitted by the logging node (Tx). Absent = received (Rx) or direction unknown.
    /// Uses a spare bit of the existing flag byte: no size change and no extra per-frame work.</summary>
    Transmit = 32,
    /// <summary>The CAN-FD ESI bit is present in the source format. Without this bit, ESI is unknown.</summary>
    CanFdErrorStateKnown = 64,
    /// <summary>ESI is 1, meaning the transmitting node reported Error Passive. Requires CanFdErrorStateKnown.</summary>
    CanFdErrorPassive = 128
}

/// <summary>Values of <see cref="CanFrame.ErrorCode"/>. 1..5 follow the ASAM MDF4 bus-logging ErrorType.</summary>
public static class CanErrorCodes
{
    public const byte Unspecified = 0;
    public const byte BitError = 1;
    public const byte FormError = 2;
    public const byte StuffError = 3;
    public const byte CrcError = 4;
    public const byte AckError = 5;
    /// <summary>Not a bus error: a controller status / driver report carrying TEC and REC.</summary>
    public const byte DriverReport = 0x80;
}

/// <summary>
/// Immutable CAN / CAN-FD frame with inline payload storage (no heap allocation per frame),
/// suitable for holding multi-million-frame traces in memory.
/// </summary>
public readonly record struct CanFrame
{
    private readonly ulong _payload0;
    private readonly ulong _payload1;
    private readonly ulong _payload2;
    private readonly ulong _payload3;
    private readonly ulong _payload4;
    private readonly ulong _payload5;
    private readonly ulong _payload6;
    private readonly ulong _payload7;

    public CanFrame(
        int channel,
        uint identifier,
        ReadOnlySpan<byte> payload,
        long timestampNanoseconds,
        CanFrameFlags flags = CanFrameFlags.None,
        long sequence = 0,
        byte? declaredDataLength = null)
    {
        if (channel < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(channel));
        }

        var maxIdentifier = flags.HasFlag(CanFrameFlags.Extended) ? 0x1FFF_FFFFu : 0x7FFu;
        if (identifier > maxIdentifier)
        {
            throw new ArgumentOutOfRangeException(nameof(identifier));
        }

        if (payload.Length > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(payload), "CAN FD payloads cannot exceed 64 bytes.");
        }

        // Remote frames have no payload even when the wire DLC requests N bytes.
        // Preserve that length without inventing N zero-valued observed bytes.
        if (flags.HasFlag(CanFrameFlags.Remote) &&
            (payload.Length != 0 || (declaredDataLength is { } requested && requested > 8)))
        {
            throw new ArgumentException("Remote CAN frames must have an empty payload and a DLC of 0..8.");
        }
        if (!flags.HasFlag(CanFrameFlags.Remote) &&
            declaredDataLength is { } explicitLength && explicitLength != payload.Length)
        {
            throw new ArgumentException("A data frame's declared byte length must equal its actual payload.");
        }
        if (flags.HasFlag(CanFrameFlags.CanFdErrorStateKnown) &&
            !flags.HasFlag(CanFrameFlags.FlexibleDataRate))
            throw new ArgumentException("CAN-FD ESI is only valid on a CAN-FD frame.", nameof(flags));
        if (flags.HasFlag(CanFrameFlags.CanFdErrorPassive) &&
            !flags.HasFlag(CanFrameFlags.CanFdErrorStateKnown))
            throw new ArgumentException("A passive ESI value must be marked known.", nameof(flags));

        Span<byte> storage = stackalloc byte[64];
        storage.Clear(); // Stable equality: unused payload bytes must never contain stack garbage.
        payload.CopyTo(storage);

        Channel = channel;
        Identifier = identifier;
        TimestampNanoseconds = timestampNanoseconds;
        Flags = flags;
        DataLength = (byte)payload.Length;
        DeclaredDataLength = declaredDataLength ?? DataLength;
        Sequence = sequence;
        _payload0 = BinaryPrimitives.ReadUInt64LittleEndian(storage);
        _payload1 = BinaryPrimitives.ReadUInt64LittleEndian(storage[8..]);
        _payload2 = BinaryPrimitives.ReadUInt64LittleEndian(storage[16..]);
        _payload3 = BinaryPrimitives.ReadUInt64LittleEndian(storage[24..]);
        _payload4 = BinaryPrimitives.ReadUInt64LittleEndian(storage[32..]);
        _payload5 = BinaryPrimitives.ReadUInt64LittleEndian(storage[40..]);
        _payload6 = BinaryPrimitives.ReadUInt64LittleEndian(storage[48..]);
        _payload7 = BinaryPrimitives.ReadUInt64LittleEndian(storage[56..]);
    }

    public int Channel { get; }
    public uint Identifier { get; }
    public long TimestampNanoseconds { get; }
    public CanFrameFlags Flags { get; }
    public byte DataLength { get; }
    /// <summary>Decoded on-wire requested length (bytes), which can differ from the
    /// actual zero-byte payload only for a remote/RTR frame. Not an FD DLC nibble.</summary>
    public byte DeclaredDataLength { get; }
    // Declared after the three byte-sized members and before Sequence so the 4 bytes fill existing struct padding.
    // Error metadata packed into 4 bytes so the struct stays within its historical 96-byte footprint.
    private readonly byte _errorCode;
    private readonly byte _transmitErrors;
    private readonly byte _receiveErrors;
    private readonly byte _counterMask;
    public long Sequence { get; init; }
    /// <summary>For error frames: the source-reported error class (see <see cref="CanErrorCodes"/>); 0 = unspecified.</summary>
    public byte ErrorCode { get => _errorCode; init => _errorCode = value; }
    /// <summary>Transmit error counter (TEC) when the source reports one (driver/status records); otherwise null.</summary>
    public byte? TransmitErrorCount
    {
        get => (_counterMask & 1) != 0 ? _transmitErrors : null;
        init { _transmitErrors = value ?? 0; _counterMask = (byte)(value is null ? _counterMask & ~1 : _counterMask | 1); }
    }
    /// <summary>Receive error counter (REC) when the source reports one; otherwise null.</summary>
    public byte? ReceiveErrorCount
    {
        get => (_counterMask & 2) != 0 ? _receiveErrors : null;
        init { _receiveErrors = value ?? 0; _counterMask = (byte)(value is null ? _counterMask & ~2 : _counterMask | 2); }
    }
    /// <summary>True when this error-flagged record is a controller status/driver report carrying error counters
    /// rather than an error frame observed on the wire.</summary>
    public bool IsDriverReport => IsError && ErrorCode == CanErrorCodes.DriverReport;
    public bool IsExtended => Flags.HasFlag(CanFrameFlags.Extended);
    public bool IsError => Flags.HasFlag(CanFrameFlags.Error);
    /// <summary>True for a frame the log marks as transmitted (Tx). Rx and "unknown" both read false.</summary>
    public bool IsTransmit => Flags.HasFlag(CanFrameFlags.Transmit);
    /// <summary>True when the CAN-FD ESI bit was available in the input.</summary>
    public bool HasCanFdErrorState => Flags.HasFlag(CanFrameFlags.CanFdErrorStateKnown);
    /// <summary>Null when ESI was unavailable; otherwise true means the sender reported Error Passive.</summary>
    public bool? IsCanFdErrorPassive => HasCanFdErrorState
        ? Flags.HasFlag(CanFrameFlags.CanFdErrorPassive)
        : null;

    public void CopyPayloadTo(Span<byte> destination)
    {
        if (destination.Length < DataLength)
        {
            throw new ArgumentException("Destination is too small.", nameof(destination));
        }

        Span<byte> storage = stackalloc byte[64];
        BinaryPrimitives.WriteUInt64LittleEndian(storage, _payload0);
        BinaryPrimitives.WriteUInt64LittleEndian(storage[8..], _payload1);
        BinaryPrimitives.WriteUInt64LittleEndian(storage[16..], _payload2);
        BinaryPrimitives.WriteUInt64LittleEndian(storage[24..], _payload3);
        BinaryPrimitives.WriteUInt64LittleEndian(storage[32..], _payload4);
        BinaryPrimitives.WriteUInt64LittleEndian(storage[40..], _payload5);
        BinaryPrimitives.WriteUInt64LittleEndian(storage[48..], _payload6);
        BinaryPrimitives.WriteUInt64LittleEndian(storage[56..], _payload7);
        storage[..DataLength].CopyTo(destination);
    }

    public byte[] GetPayload()
    {
        var result = new byte[DataLength];
        CopyPayloadTo(result);
        return result;
    }

    public byte GetByte(int index)
    {
        if ((uint)index >= DataLength)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        var wordIndex = index / 8;
        var shift = (index % 8) * 8;
        var word = wordIndex switch
        {
            0 => _payload0,
            1 => _payload1,
            2 => _payload2,
            3 => _payload3,
            4 => _payload4,
            5 => _payload5,
            6 => _payload6,
            7 => _payload7,
            _ => throw new ArgumentOutOfRangeException(nameof(index))
        };
        return (byte)(word >> shift);
    }
}
