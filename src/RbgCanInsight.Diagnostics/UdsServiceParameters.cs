using System.Globalization;

namespace RbgCanInsight.Diagnostics;

/// <summary>Parameter-level decode of UDS services that carry sub-function and parameter records
/// (ISO 14229-1: 0x11, 0x28, 0x2A, 0x2C, 0x2F, 0x23, 0x3D, 0x34/0x35/0x36/0x37 responses, 0x85,
/// 0x86, 0x87). Everything is observed-only text: values that are not understood stay raw hex and
/// no method throws for short or odd-length payloads. Returns <c>null</c> when a service is not
/// handled so the caller keeps its generic presentation.</summary>
public static class UdsServiceParameters
{
    private static readonly IReadOnlyDictionary<byte, string> ResetTypes = new Dictionary<byte, string>
    {
        [0x01] = "hardReset", [0x02] = "keyOffOnReset", [0x03] = "softReset",
        [0x04] = "enableRapidPowerShutDown", [0x05] = "disableRapidPowerShutDown"
    };

    private static readonly IReadOnlyDictionary<byte, string> CommunicationControlTypes = new Dictionary<byte, string>
    {
        [0x00] = "enableRxAndTx", [0x01] = "enableRxAndDisableTx", [0x02] = "disableRxAndEnableTx",
        [0x03] = "disableRxAndTx", [0x04] = "enableRxAndDisableTxWithEnhancedAddressInformation",
        [0x05] = "enableRxAndTxWithEnhancedAddressInformation"
    };

    private static readonly IReadOnlyDictionary<byte, string> PeriodicTransmissionModes = new Dictionary<byte, string>
    {
        [0x01] = "sendAtSlowRate", [0x02] = "sendAtMediumRate", [0x03] = "sendAtFastRate", [0x04] = "stopSending"
    };

    private static readonly IReadOnlyDictionary<byte, string> DynamicDefinitionTypes = new Dictionary<byte, string>
    {
        [0x01] = "defineByIdentifier", [0x02] = "defineByMemoryAddress", [0x03] = "clearDynamicallyDefinedDataIdentifier"
    };

    private static readonly IReadOnlyDictionary<byte, string> DtcSettingTypes = new Dictionary<byte, string>
    {
        [0x01] = "on", [0x02] = "off"
    };

    private static readonly IReadOnlyDictionary<byte, string> EventTypes = new Dictionary<byte, string>
    {
        [0x00] = "stopResponseOnEvent", [0x01] = "onDTCStatusChange", [0x02] = "onTimerInterrupt",
        [0x03] = "onChangeOfDataIdentifier", [0x04] = "reportActivatedEvents",
        [0x05] = "startResponseOnEvent", [0x06] = "clearResponseOnEvent", [0x07] = "onComparisonOfValues"
    };

    private static readonly IReadOnlyDictionary<byte, string> LinkControlTypes = new Dictionary<byte, string>
    {
        [0x01] = "verifyBaudrateTransitionWithFixedBaudrate",
        [0x02] = "verifyBaudrateTransitionWithSpecificBaudrate",
        [0x03] = "transitionBaudrate"
    };

    // Fixed baudrate identifiers of ISO 14229-1 (LinkControl).
    private static readonly IReadOnlyDictionary<byte, string> FixedBaudrates = new Dictionary<byte, string>
    {
        [0x01] = "PC 9.6 kBaud", [0x02] = "PC 19.2 kBaud", [0x03] = "PC 38.4 kBaud",
        [0x04] = "PC 57.6 kBaud", [0x05] = "PC 115.2 kBaud",
        [0x10] = "CAN 125 kBaud", [0x11] = "CAN 250 kBaud", [0x12] = "CAN 500 kBaud", [0x13] = "CAN 1 MBaud"
    };

    private static readonly IReadOnlyDictionary<byte, string> IoControlParameters = new Dictionary<byte, string>
    {
        [0x00] = "returnControlToECU", [0x01] = "resetToDefault",
        [0x02] = "freezeCurrentState", [0x03] = "shortTermAdjustment"
    };

    public static string ResetTypeName(byte sub) =>
        ResetTypes.GetValueOrDefault((byte)(sub & 0x7F), $"resetType 0x{sub & 0x7F:X2}");

    public static string IoControlParameterName(byte value) =>
        IoControlParameters.GetValueOrDefault(value, $"inputOutputControlParameter 0x{value:X2}");

    /// <summary>Request text for the services handled here, or <c>null</c> when not handled.</summary>
    public static string? DescribeRequest(byte sid, byte[] data, out string objectText)
    {
        objectText = string.Empty;
        if (data.Length == 0) return null;
        switch (sid)
        {
            case 0x11:
                if (data.Length < 2) return "Truncated EcuReset request";
                objectText = ResetTypeName(data[1]);
                return Join(objectText, data.AsSpan(2));
            case 0x28:
                return DescribeCommunicationControlRequest(data, out objectText);
            case 0x85:
                if (data.Length < 2) return "Truncated ControlDTCSetting request";
                objectText = $"DTCSettingType {Name(DtcSettingTypes, (byte)(data[1] & 0x7F))}";
                return data.Length > 2
                    ? $"{objectText} · DTCSettingControlOptionRecord {Hex(data.AsSpan(2))}"
                    : objectText;
            case 0x86:
                return DescribeRoeRequest(data, out objectText);
            case 0x87:
                return DescribeLinkControlRequest(data, out objectText);
            case 0x2A:
                return DescribePeriodicRequest(data, out objectText);
            case 0x2C:
                return DescribeDynamicDefineRequest(data, out objectText);
            case 0x37:
                return data.Length > 1 ? $"transferRequestParameterRecord {Hex(data.AsSpan(1))}" : "RequestTransferExit";
            default:
                return null;
        }
    }

    /// <summary>Text appended to a 0x2F request after the DataIdentifier:
    /// inputOutputControlParameter, controlState and (when present) controlMask bytes.</summary>
    public static string DescribeIoControlTail(byte[] data)
    {
        if (data.Length < 4) return string.Empty;
        var parameter = IoControlParameterName(data[3]);
        if (data.Length == 4) return parameter;
        var state = data.AsSpan(4);
        return $"{parameter} · controlState {Hex(state)}";
    }

    /// <summary>Response text for the services handled here, or <c>null</c> when not handled.</summary>
    public static string? DescribeResponse(byte sid, byte[] data, byte[] request, out string objectText)
    {
        objectText = string.Empty;
        if (data.Length == 0) return null;
        switch (sid)
        {
            case 0x11:
                if (data.Length < 2) return "Truncated EcuReset response";
                objectText = ResetTypeName(data[1]);
                if ((data[1] & 0x7F) == 0x04)
                {
                    return data.Length > 2
                        ? data[2] == 0xFF
                            ? $"{objectText} · powerDownTime not available (0xFF)"
                            : $"{objectText} · powerDownTime {data[2]} s"
                        : $"{objectText} · powerDownTime missing";
                }
                return Join(objectText, data.AsSpan(2));
            case 0x28:
                if (data.Length < 2) return "Truncated CommunicationControl response";
                return $"{Name(CommunicationControlTypes, (byte)(data[1] & 0x7F))} accepted";
            case 0x85:
                if (data.Length < 2) return "Truncated ControlDTCSetting response";
                return $"DTCSettingType {Name(DtcSettingTypes, (byte)(data[1] & 0x7F))} accepted";
            case 0x86:
                return DescribeRoeResponse(data);
            case 0x87:
                return data.Length > 1
                    ? $"{Name(LinkControlTypes, (byte)(data[1] & 0x7F))} accepted"
                    : "Truncated LinkControl response";
            case 0x2A:
                return "Periodic transmission request accepted";
            case 0x2C:
                if (data.Length < 2) return "Truncated DynamicallyDefineDataIdentifier response";
                return data.Length >= 4
                    ? $"{Name(DynamicDefinitionTypes, (byte)(data[1] & 0x7F))} accepted · DID 0x{(data[2] << 8) | data[3]:X4}"
                    : $"{Name(DynamicDefinitionTypes, (byte)(data[1] & 0x7F))} accepted";
            case 0x2F:
                if (data.Length < 4) return "Truncated InputOutputControl response";
                objectText = $"DID 0x{(data[1] << 8) | data[2]:X4}";
                return data.Length == 4
                    ? $"{IoControlParameterName(data[3])} accepted"
                    : $"{IoControlParameterName(data[3])} · controlStatus {Hex(data.AsSpan(4))}";
            case 0x23:
                return DescribeReadMemoryResponse(data, request, out objectText);
            case 0x3D:
                if (data.Length < 2) return "Truncated WriteMemoryByAddress response";
                return "Write accepted · echo " + AddressAndLength(data.AsSpan(1), out objectText);
            case 0x34 or 0x35:
                return DescribeBlockLengthResponse(data);
            case 0x36:
                if (data.Length < 2) return "Truncated TransferData response";
                objectText = $"block 0x{data[1]:X2}";
                return data.Length > 2
                    ? $"{objectText} acknowledged · transferResponseParameterRecord {data.Length - 2} byte(s)"
                    : $"{objectText} acknowledged";
            case 0x37:
                return data.Length > 1
                    ? $"Transfer exit accepted · transferResponseParameterRecord {Hex(data.AsSpan(1))}"
                    : "Transfer exit accepted";
            default:
                return null;
        }
    }

    /// <summary>maxNumberOfBlockLength of a 0x34/0x35 response, or null when the response is malformed.</summary>
    public static bool TryReadMaxBlockLength(byte[] response, out long maxBlockLength)
    {
        maxBlockLength = 0;
        if (response.Length < 2) return false;
        var count = response[1] >> 4;
        if (count is 0 or > 8 || response.Length < 2 + count) return false;
        ulong value = 0;
        for (var i = 0; i < count; i++) value = (value << 8) | response[2 + i];
        if (value > long.MaxValue) return false;
        maxBlockLength = (long)value;
        return true;
    }

    private static string DescribeBlockLengthResponse(byte[] data)
    {
        if (data.Length < 2) return "Truncated transfer response";
        var count = data[1] >> 4;
        if (count is 0 or > 8 || data.Length < 2 + count)
            return $"lengthFormatIdentifier 0x{data[1]:X2} · {Hex(data.AsSpan(2))}".TrimEnd(' ', '·');
        TryReadMaxBlockLength(data, out var max);
        var text = $"maxNumberOfBlockLength {max} byte(s) (incl. SID and block counter)";
        return data.Length > 2 + count ? $"{text} · {Hex(data.AsSpan(2 + count))}" : text;
    }

    private static string DescribeCommunicationControlRequest(byte[] data, out string objectText)
    {
        objectText = string.Empty;
        if (data.Length < 2) return "Truncated CommunicationControl request";
        var control = (byte)(data[1] & 0x7F);
        objectText = Name(CommunicationControlTypes, control);
        if (data.Length < 3) return objectText;
        var type = data[2];
        var kind = (type & 0x03) switch { 1 => "normalCommunication", 2 => "networkManagement", 3 => "normal+networkManagement", _ => "reserved type" };
        var subnet = type >> 4;
        var network = subnet switch { 0 => "all networks", 0xF => "receiving network", _ => $"subnet {subnet}" };
        var text = $"{objectText} · {kind} · {network}";
        if (control is 0x04 or 0x05)
        {
            text += data.Length >= 5
                ? $" · nodeIdentificationNumber 0x{(data[3] << 8) | data[4]:X4}"
                : " · nodeIdentificationNumber truncated";
        }
        else if (data.Length > 3)
        {
            text += $" · {Hex(data.AsSpan(3))}";
        }
        return text;
    }

    private static string DescribeRoeRequest(byte[] data, out string objectText)
    {
        objectText = string.Empty;
        if (data.Length < 2) return "Truncated ResponseOnEvent request";
        // ISO 14229-1: bit 6 is storageState, bits 5-0 are the eventType (bit 7 is suppressPosRspMsgIndicationBit).
        var type = (byte)(data[1] & 0x3F);
        objectText = Name(EventTypes, type) + ((data[1] & 0x40) != 0 ? " (storeEvent)" : string.Empty);
        return RoeBody(objectText, type, data.AsSpan(2), hasEventCount: false);
    }

    private static string DescribeRoeResponse(byte[] data)
    {
        if (data.Length < 2) return "Truncated ResponseOnEvent response";
        var type = (byte)(data[1] & 0x3F);
        var name = Name(EventTypes, type) + ((data[1] & 0x40) != 0 ? " (storeEvent)" : string.Empty);
        if (data.Length < 3) return name;
        return RoeBody(name, type, data.AsSpan(2), hasEventCount: true);
    }

    private static string RoeBody(string name, byte type, ReadOnlySpan<byte> rest, bool hasEventCount)
    {
        var parts = new List<string> { name };
        if (hasEventCount)
        {
            parts.Add($"{rest[0]} identified event(s)");
            rest = rest[1..];
        }
        if (type == 0x04 && !hasEventCount) return name;
        if (rest.Length == 0) return string.Join(" · ", parts);
        parts.Add(rest[0] switch
        {
            0x00 => "eventWindowTime 0x00 (reserved)",
            0x02 => "eventWindowTime infinite",
            0x03 => "eventWindowTime current cycle",
            0x04 => "eventWindowTime current + following cycle",
            var w => $"eventWindowTime 0x{w:X2}"
        });
        rest = rest[1..];
        var recordLength = type switch { 0x01 => 1, 0x02 => 1, 0x03 => 2, 0x07 => 10, _ => 0 };
        if (recordLength > 0)
        {
            if (rest.Length < recordLength)
            {
                parts.Add($"eventTypeRecord truncated ({rest.Length}/{recordLength} byte(s))");
                return string.Join(" · ", parts);
            }
            var record = rest[..recordLength];
            parts.Add(type switch
            {
                0x01 => $"DTCStatusMask 0x{record[0]:X2}",
                0x02 => $"timerSchedule 0x{record[0]:X2}",
                0x03 => $"DID 0x{(record[0] << 8) | record[1]:X4}",
                _ => $"eventTypeRecord {Hex(record)}"
            });
            rest = rest[recordLength..];
        }
        if (rest.Length > 0)
        {
            var sid = rest[0];
            parts.Add($"serviceToRespondTo SID 0x{sid:X2}" + (rest.Length > 1 ? $" · {Hex(rest[1..])}" : string.Empty));
        }
        return string.Join(" · ", parts);
    }

    private static string DescribeLinkControlRequest(byte[] data, out string objectText)
    {
        objectText = string.Empty;
        if (data.Length < 2) return "Truncated LinkControl request";
        var sub = (byte)(data[1] & 0x7F);
        objectText = Name(LinkControlTypes, sub);
        switch (sub)
        {
            case 0x01:
                if (data.Length < 3) return $"{objectText} · baudrateIdentifier missing";
                return $"{objectText} · {Name(FixedBaudrates, data[2], "baudrateIdentifier")}";
            case 0x02:
                if (data.Length < 5) return $"{objectText} · linkBaudrateRecord truncated";
                return $"{objectText} · {((data[2] << 16) | (data[3] << 8) | data[4]).ToString(CultureInfo.InvariantCulture)} Baud (linkBaudrateRecord 0x{data[2]:X2}{data[3]:X2}{data[4]:X2})";
            default:
                return Join(objectText, data.AsSpan(2));
        }
    }

    private static string DescribePeriodicRequest(byte[] data, out string objectText)
    {
        objectText = string.Empty;
        if (data.Length < 2) return "Truncated ReadDataByPeriodicIdentifier request";
        objectText = Name(PeriodicTransmissionModes, data[1], "transmissionMode");
        if (data.Length == 2) return objectText;
        var ids = string.Join(", ", data.Skip(2).Take(32).Select(b => $"0xF2{b:X2}"));
        var more = data.Length - 2 > 32 ? $" (+{data.Length - 34} more)" : string.Empty;
        return $"{objectText} · periodicDataIdentifier {ids}{more}";
    }

    private static string DescribeDynamicDefineRequest(byte[] data, out string objectText)
    {
        objectText = string.Empty;
        if (data.Length < 2) return "Truncated DynamicallyDefineDataIdentifier request";
        var sub = (byte)(data[1] & 0x7F);
        objectText = Name(DynamicDefinitionTypes, sub);
        if (data.Length >= 4) return $"{objectText} · DID 0x{(data[2] << 8) | data[3]:X4}" + (data.Length > 4 ? $" · {data.Length - 4} definition byte(s)" : string.Empty);
        return Join(objectText, data.AsSpan(2));
    }

    private static string DescribeReadMemoryResponse(byte[] data, byte[] request, out string objectText)
    {
        objectText = string.Empty;
        var count = data.Length - 1;
        if (request.Length >= 2 && request[0] == 0x23 &&
            TryParseAddressAndLength(request.AsSpan(1), out var address, out var size, out var addressBytes, out _))
        {
            objectText = $"address 0x{address.ToString("X" + (addressBytes * 2), CultureInfo.InvariantCulture)}";
            var note = (ulong)count == size ? "matches requested size" : $"requested {size} byte(s)";
            return $"{count} data byte(s) from {objectText} ({note}) · {Hex(data.AsSpan(1, Math.Min(count, 32)))}" +
                   (count > 32 ? " ..." : string.Empty);
        }
        return $"{count} data byte(s) · {Hex(data.AsSpan(1, Math.Min(count, 32)))}" + (count > 32 ? " ..." : string.Empty);
    }

    private static string AddressAndLength(ReadOnlySpan<byte> data, out string objectText)
    {
        objectText = string.Empty;
        if (!TryParseAddressAndLength(data, out var address, out var size, out var addressBytes, out _))
            return $"addressAndLengthFormat 0x{data[0]:X2} · {Hex(data[1..])}".TrimEnd(' ', '·');
        objectText = $"address 0x{address.ToString("X" + (addressBytes * 2), CultureInfo.InvariantCulture)}";
        return $"{objectText} · size {size} byte(s)";
    }

    internal static bool TryParseAddressAndLength(ReadOnlySpan<byte> data, out ulong address, out ulong size,
        out int addressBytes, out int sizeBytes)
    {
        address = size = 0;
        addressBytes = sizeBytes = 0;
        if (data.Length < 1) return false;
        sizeBytes = data[0] >> 4;
        addressBytes = data[0] & 0x0F;
        if (addressBytes is 0 or > 8 || sizeBytes is 0 or > 8 || data.Length < 1 + addressBytes + sizeBytes) return false;
        for (var i = 0; i < addressBytes; i++) address = (address << 8) | data[1 + i];
        for (var i = 0; i < sizeBytes; i++) size = (size << 8) | data[1 + addressBytes + i];
        return true;
    }

    private static string Name(IReadOnlyDictionary<byte, string> table, byte value, string fallbackLabel = "sub") =>
        table.GetValueOrDefault(value, $"{fallbackLabel} 0x{value:X2}");

    private static string Join(string head, ReadOnlySpan<byte> rest) =>
        rest.Length == 0 ? head : $"{head} · {Hex(rest)}";

    private static string Hex(ReadOnlySpan<byte> data) => UdsServiceDecoder.FormatHex(data);
}
