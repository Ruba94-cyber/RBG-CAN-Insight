using RbgCanInsight.Domain;

namespace RbgCanInsight.Diagnostics;

/// <summary>The fields of a 29-bit ISO 15765-2 identifier: normal fixed addressing (PF 0xDA physical / 0xDB
/// functional) or mixed addressing (PF 0xCE physical / 0xCD functional).</summary>
public readonly record struct IsoTpFixedAddress(
    byte Priority, bool IsFunctional, bool IsMixed, byte TargetAddress, byte SourceAddress);

/// <summary>Pure identifier rules of ISO 15765-2 / 15765-4: which addressing format an identifier belongs to and
/// which response identifiers answer a request identifier (including functional requests answered by several ECUs).</summary>
public static class IsoTpAddressingRules
{
    public const uint FunctionalRequestId11Bit = 0x7DF;

    /// <summary>Decodes a 29-bit identifier with a fixed-addressing PDU format; null for anything else.</summary>
    public static IsoTpFixedAddress? TryDecodeFixed(uint identifier, bool isExtended)
    {
        if (!isExtended || identifier > 0x1FFF_FFFF) return null;
        var pf = (byte)((identifier >> 16) & 0xFF);
        if (pf is not (0xDA or 0xDB or 0xCD or 0xCE)) return null;
        return new IsoTpFixedAddress(
            (byte)((identifier >> 26) & 0x7),
            IsFunctional: pf is 0xDB or 0xCD,
            IsMixed: pf is 0xCD or 0xCE,
            TargetAddress: (byte)((identifier >> 8) & 0xFF),
            SourceAddress: (byte)(identifier & 0xFF));
    }

    /// <summary>The addressing format implied by the identifier and the detected address-byte prefix.
    /// 11-bit identifiers with a prefix byte are reported as extended addressing; extended and 11-bit mixed
    /// addressing share the same frame layout and cannot be told apart from the data alone.</summary>
    public static RecognitionAddressing Classify(uint identifier, bool isExtended, int prefixBytes)
    {
        var fixedAddress = TryDecodeFixed(identifier, isExtended);
        if (fixedAddress is { IsMixed: true }) return RecognitionAddressing.Mixed;
        if (fixedAddress is not null) return RecognitionAddressing.NormalFixed;
        return prefixBytes == 1 ? RecognitionAddressing.Extended : RecognitionAddressing.Normal;
    }

    /// <summary>True for the functional (broadcast) request identifiers: 0x7DF and 29-bit PF 0xDB / 0xCD.</summary>
    public static bool IsFunctionalRequest(uint identifier, bool isExtended) =>
        isExtended ? TryDecodeFixed(identifier, true) is { IsFunctional: true } : identifier == FunctionalRequestId11Bit;

    /// <summary>Whether <paramref name="responseId"/> can be an ECU answer to <paramref name="requestId"/>:
    /// 11-bit physical 0x7E0+n is answered on 0x7E8+n and the functional 0x7DF by any of 0x7E8-0x7EF;
    /// 29-bit fixed addressing swaps target and source (a functional request is answered by any ECU addressing
    /// the tester's source address).</summary>
    public static bool IsResponseIdFor(uint requestId, uint responseId, bool isExtended)
    {
        if (!isExtended)
        {
            if (requestId == FunctionalRequestId11Bit) return responseId is >= 0x7E8 and <= 0x7EF;
            return requestId is >= 0x7E0 and <= 0x7E7 && responseId == requestId + 8;
        }
        if (TryDecodeFixed(requestId, true) is not { } request ||
            TryDecodeFixed(responseId, true) is not { } response)
            return false;
        if (request.IsMixed != response.IsMixed || response.IsFunctional) return false;
        if (response.TargetAddress != request.SourceAddress) return false;
        return request.IsFunctional || response.SourceAddress == request.TargetAddress;
    }

    /// <summary>The transport identity of every frame: the address-byte prefix (1 for extended / mixed) per identifier,
    /// plus the format classification, derived from the whole trace.</summary>
    public static IReadOnlyDictionary<(int Channel, uint Identifier, bool Extended), RecognitionAddressing> ClassifyAll(
        IReadOnlyList<CanFrame> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        var prefixes = IsoTpAddressingDetector.DetectPrefixes(frames);
        var result = new Dictionary<(int, uint, bool), RecognitionAddressing>();
        foreach (var frame in frames)
        {
            if (frame.IsError || frame.Flags.HasFlag(CanFrameFlags.Remote)) continue;
            var key = (frame.Channel, frame.Identifier, frame.IsExtended);
            if (result.ContainsKey(key)) continue;
            prefixes.TryGetValue(key, out var prefix);
            result[key] = Classify(frame.Identifier, frame.IsExtended, prefix);
        }
        return result;
    }
}
