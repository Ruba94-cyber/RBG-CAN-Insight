namespace RbgCanInsight.Diagnostics;

/// <summary>How a negative response code relates to the service it answers (ISO 14229-1 NRC applicability).</summary>
public enum UdsNrcVerdict
{
    /// <summary>The code is permitted for this service.</summary>
    Allowed,
    /// <summary>The code is defined by the standard but not listed for this service.</summary>
    NotAllowedForService,
    /// <summary>The code is reserved by ISO 14229-1 (no meaning is assigned).</summary>
    ReservedByIso,
    /// <summary>Manufacturer / supplier / secure-transmission range or a service this table does not cover:
    /// cannot be judged offline, never reported.</summary>
    NotVerifiable
}

/// <summary>Which negative response codes ISO 14229-1 allows per service. The table is data: services that are not
/// listed (OEM services, KWP) are <see cref="UdsNrcVerdict.NotVerifiable"/>, never wrongly flagged.</summary>
public static class UdsNrcRules
{
    /// <summary>Verification state of this table: it is written from memory of ISO 14229-1 (applicability annex), not
    /// checked against the licensed text. NRC 0x25 (noResponseFromSubnetComponent) and 0x26 (failurePreventsExecutionOfRequestedAction) are treated as allowed
    /// for every service, which is the open question; shown with every NRC rule so a finding is read as "possible deviation".</summary>
    public const string Caveat =
        "NRC applicability follows a table written from memory of ISO 14229-1 and not verified against the standard; " +
        "NRC 0x25 and 0x26 are treated as allowed for every service.";

    // Allowed for every service.
    private static readonly HashSet<byte> Universal = [0x10, 0x11, 0x21, 0x25, 0x26, 0x78, 0x7F];

    // 0x81..0x94 specialise conditionsNotCorrect (rpm, temperature, speed, voltage ...).
    private const byte ConditionRangeStart = 0x81;
    private const byte ConditionRangeEnd = 0x94;

    private static readonly HashSet<byte> StandardCodes =
    [
        0x10, 0x11, 0x12, 0x13, 0x14, 0x21, 0x22, 0x24, 0x25, 0x26, 0x31, 0x33, 0x34, 0x35, 0x36, 0x37,
        0x70, 0x71, 0x72, 0x73, 0x78, 0x7E, 0x7F
    ];

    // Service -> NRCs beyond the universal set. Sub-function services also allow 0x12 and 0x7E.
    private static readonly Dictionary<byte, byte[]> PerService = new()
    {
        [0x10] = [0x12, 0x13, 0x22, 0x7E],
        [0x11] = [0x12, 0x13, 0x22, 0x33, 0x7E],
        [0x14] = [0x13, 0x22, 0x31, 0x72],
        [0x19] = [0x12, 0x13, 0x22, 0x31, 0x7E],
        [0x22] = [0x13, 0x14, 0x22, 0x31, 0x33, 0x34],
        [0x23] = [0x13, 0x14, 0x22, 0x31, 0x33, 0x34],
        [0x24] = [0x13, 0x22, 0x31, 0x33],
        [0x27] = [0x12, 0x13, 0x22, 0x24, 0x31, 0x35, 0x36, 0x37, 0x7E],
        [0x28] = [0x12, 0x13, 0x22, 0x31, 0x33, 0x7E],
        [0x29] = [0x12, 0x13, 0x22, 0x24, 0x31, 0x34, 0x7E],
        [0x2A] = [0x13, 0x22, 0x31, 0x33],
        [0x2C] = [0x12, 0x13, 0x22, 0x24, 0x31, 0x33, 0x7E],
        [0x2E] = [0x13, 0x22, 0x24, 0x31, 0x33, 0x34, 0x72],
        [0x2F] = [0x13, 0x22, 0x31, 0x33, 0x34],
        [0x31] = [0x12, 0x13, 0x22, 0x24, 0x31, 0x33, 0x34, 0x72, 0x7E],
        [0x34] = [0x13, 0x22, 0x31, 0x33, 0x34, 0x70],
        [0x35] = [0x13, 0x22, 0x31, 0x33, 0x34, 0x70],
        [0x36] = [0x13, 0x24, 0x31, 0x71, 0x72, 0x73],
        [0x37] = [0x13, 0x24, 0x72],
        [0x38] = [0x12, 0x13, 0x22, 0x31, 0x33, 0x34, 0x70],
        [0x3D] = [0x13, 0x22, 0x31, 0x33, 0x34, 0x70],
        [0x3E] = [0x12, 0x13],
        [0x83] = [0x12, 0x13, 0x22, 0x31, 0x7E],
        [0x84] = [0x13, 0x22, 0x31, 0x34],
        [0x85] = [0x12, 0x13, 0x22, 0x31, 0x7E],
        [0x86] = [0x12, 0x13, 0x22, 0x31, 0x7E],
        [0x87] = [0x12, 0x13, 0x22, 0x31, 0x7E],
    };

    /// <summary>Services whose second request byte is a sub-function (bit 7 = suppressPosRspMsgIndication).</summary>
    public static bool HasSubFunction(byte serviceId) => serviceId is
        0x10 or 0x11 or 0x19 or 0x27 or 0x28 or 0x29 or 0x2C or 0x31 or 0x3E or 0x83 or 0x85 or 0x86 or 0x87;

    public static bool IsKnownService(byte serviceId) => PerService.ContainsKey(serviceId);

    public static UdsNrcVerdict Judge(byte serviceId, byte nrc)
    {
        // 0x38-0x5D (secure data transmission / authentication, all named in UdsServiceDecoder) and 0xF0-0xFE (manufacturer) are not judged.
        if (nrc is >= 0x38 and <= 0x5D or >= 0xF0 and <= 0xFE)
            return UdsNrcVerdict.NotVerifiable;
        if (!StandardCodes.Contains(nrc) && nrc is not (>= ConditionRangeStart and <= ConditionRangeEnd))
            return UdsNrcVerdict.ReservedByIso;
        if (!PerService.TryGetValue(serviceId, out var allowed))
            return UdsNrcVerdict.NotVerifiable;
        if (Universal.Contains(nrc) || Array.IndexOf(allowed, nrc) >= 0)
            return UdsNrcVerdict.Allowed;
        if (nrc is >= ConditionRangeStart and <= ConditionRangeEnd)
        {
            if (Array.IndexOf(allowed, (byte)0x22) >= 0 || serviceId == 0x36) return UdsNrcVerdict.Allowed;
            return UdsNrcVerdict.NotAllowedForService;
        }
        return UdsNrcVerdict.NotAllowedForService;
    }

    /// <summary>The NRCs the table lists for a service (universal ones included), or empty for an unlisted service.</summary>
    public static IReadOnlyList<byte> AllowedFor(byte serviceId) =>
        PerService.TryGetValue(serviceId, out var allowed)
            ? Universal.Concat(allowed).Distinct().OrderBy(code => code).ToArray()
            : [];
}
