using RbgCanInsight.Diagnostics;
using Xunit;

namespace RbgCanInsight.Tests.R2.A1;

public sealed class UdsServiceParametersTests
{
    internal static byte[] H(string hex) =>
        hex.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(t => Convert.ToByte(t, 16)).ToArray();

    internal static IsoTpMessage Msg(string hex, uint id = 0x7E0, long t = 0) =>
        new(0, id, false, t, t, [0], H(hex), true, string.Empty);

    private static DecodedUdsOperation Decode(string request, string? response = null) =>
        UdsServiceDecoder.Decode(Msg(request), response is null ? [] : [Msg(response, 0x7E8, 1_000_000)], []);

    [Theory]
    [InlineData("11 01", "hardReset")]
    [InlineData("11 02", "keyOffOnReset")]
    [InlineData("11 03", "softReset")]
    [InlineData("11 04", "enableRapidPowerShutDown")]
    [InlineData("11 05", "disableRapidPowerShutDown")]
    [InlineData("11 81", "hardReset")]
    [InlineData("11 40", "resetType 0x40")]
    public void EcuResetNamesTheResetType(string request, string expected)
    {
        var op = Decode(request);
        Assert.Contains(expected, op.RequestSummary);
        Assert.DoesNotContain("sub 0x", op.RequestSummary);
    }

    [Fact]
    public void EcuResetResponseReportsPowerDownTime()
    {
        Assert.Contains("powerDownTime 12 s", Decode("11 04", "51 04 0C").ResponseSummary);
        Assert.Contains("not available", Decode("11 04", "51 04 FF").ResponseSummary);
        Assert.Contains("powerDownTime missing", Decode("11 04", "51 04").ResponseSummary);
        Assert.Contains("hardReset", Decode("11 01", "51 01").ResponseSummary);
    }

    [Theory]
    [InlineData("28 00 01", "enableRxAndTx", "normalCommunication", "all networks")]
    [InlineData("28 03 02", "disableRxAndTx", "networkManagement", "all networks")]
    [InlineData("28 01 03", "enableRxAndDisableTx", "normal+networkManagement", "all networks")]
    [InlineData("28 03 F1", "disableRxAndTx", "normalCommunication", "receiving network")]
    [InlineData("28 02 31", "disableRxAndEnableTx", "normalCommunication", "subnet 3")]
    public void CommunicationControlDecodesTypeAndSubnet(string request, string control, string kind, string net)
    {
        var text = Decode(request).RequestSummary;
        Assert.Contains(control, text);
        Assert.Contains(kind, text);
        Assert.Contains(net, text);
    }

    [Fact]
    public void CommunicationControlEnhancedAddressCarriesNodeIdentification()
    {
        Assert.Contains("nodeIdentificationNumber 0x1234", Decode("28 04 01 12 34").RequestSummary);
        Assert.Contains("nodeIdentificationNumber 0x00A5", Decode("28 05 01 00 A5").RequestSummary);
        Assert.Contains("truncated", Decode("28 04 01 12").RequestSummary);
        Assert.Contains("enableRxAndTx accepted", Decode("28 00 01", "68 00").ResponseSummary);
    }

    [Fact]
    public void DtcSettingShowsOnOffAndOptionRecord()
    {
        Assert.Contains("DTCSettingType on", Decode("85 01").RequestSummary);
        Assert.Contains("DTCSettingType off", Decode("85 82").RequestSummary);
        Assert.Contains("DTCSettingControlOptionRecord FF 00 11", Decode("85 02 FF 00 11").RequestSummary);
        Assert.Contains("DTCSettingType off accepted", Decode("85 02", "C5 02").ResponseSummary);
    }

    [Fact]
    public void ResponseOnEventDecodesWindowRecordAndServiceToRespond()
    {
        var text = Decode("86 01 02 08 19 02 08").RequestSummary;
        Assert.Contains("onDTCStatusChange", text);
        Assert.Contains("eventWindowTime infinite", text);
        Assert.Contains("DTCStatusMask 0x08", text);
        Assert.Contains("serviceToRespondTo SID 0x19", text);

        Assert.Contains("DID 0xF190", Decode("86 03 02 F1 90 22 F1 90").RequestSummary);
        Assert.Contains("stopResponseOnEvent", Decode("86 00 02").RequestSummary);
        Assert.Contains("reportActivatedEvents", Decode("86 04").RequestSummary);
        Assert.Contains("truncated", Decode("86 03 02 F1").RequestSummary);
        Assert.Contains("2 identified event(s)", Decode("86 04", "C6 04 02 02").ResponseSummary);
    }

    [Theory]
    [InlineData("87 01 12", "verifyBaudrateTransitionWithFixedBaudrate", "CAN 500 kBaud")]
    [InlineData("87 01 05", "verifyBaudrateTransitionWithFixedBaudrate", "PC 115.2 kBaud")]
    [InlineData("87 01 7F", "verifyBaudrateTransitionWithFixedBaudrate", "baudrateIdentifier 0x7F")]
    [InlineData("87 02 07 A1 20", "verifyBaudrateTransitionWithSpecificBaudrate", "500000 Baud")]
    [InlineData("87 03", "transitionBaudrate", "transitionBaudrate")]
    public void LinkControlDecodesBaudrate(string request, string name, string detail)
    {
        var text = Decode(request).RequestSummary;
        Assert.Contains(name, text);
        Assert.Contains(detail, text);
    }

    [Theory]
    [InlineData("2F F1 90 00", "returnControlToECU")]
    [InlineData("2F F1 90 01", "resetToDefault")]
    [InlineData("2F F1 90 02", "freezeCurrentState")]
    [InlineData("2F F1 90 03 FF 00", "shortTermAdjustment")]
    public void IoControlShowsParameterAndControlState(string request, string name)
    {
        var text = Decode(request).RequestSummary;
        Assert.Contains(name, text);
        Assert.Contains("F190", text.Replace("0x", string.Empty));
    }

    [Fact]
    public void IoControlControlStateAndResponseStatusAreShown()
    {
        Assert.Contains("controlState FF 00", Decode("2F F1 90 03 FF 00").RequestSummary);
        Assert.Contains("controlStatus 12 34", Decode("2F F1 90 03 FF", "6F F1 90 03 12 34").ResponseSummary);
        Assert.Contains("shortTermAdjustment accepted", Decode("2F F1 90 03 FF", "6F F1 90 03").ResponseSummary);
    }

    [Fact]
    public void ReadMemoryResponseEchoesAddressAndChecksLength()
    {
        var ok = Decode("23 22 08 00 00 02", "63 AA BB");
        Assert.Contains("2 data byte(s)", ok.ResponseSummary);
        Assert.Contains("address 0x0800", ok.ResponseSummary);
        Assert.Contains("matches requested size", ok.ResponseSummary);
        Assert.Contains("requested 2 byte(s)", Decode("23 22 08 00 00 02", "63 AA").ResponseSummary);
        Assert.Contains("1 data byte(s)", Decode("23 00", "63 AA").ResponseSummary);
    }

    [Fact]
    public void WriteMemoryResponseEchoesAddress()
    {
        var text = Decode("3D 22 08 00 00 02 AA BB", "7D 22 08 00 00 02").ResponseSummary;
        Assert.Contains("address 0x0800", text);
        Assert.Contains("size 2", text);
    }

    [Theory]
    [InlineData("74 20 04 00", 1024)]
    [InlineData("74 10 FF", 255)]
    [InlineData("75 30 01 00 00", 65536)]
    public void RequestDownloadUploadResponseGivesMaxBlockLength(string response, long expected)
    {
        Assert.True(UdsServiceParameters.TryReadMaxBlockLength(H(response), out var max));
        Assert.Equal(expected, max);
        var op = Decode(response[1] == '4' ? "34 00 22 08 00 00 10" : "35 00 22 08 00 00 10", response);
        Assert.Contains($"maxNumberOfBlockLength {expected} byte(s)", op.ResponseSummary);
    }

    [Fact]
    public void MalformedBlockLengthResponseStaysRaw()
    {
        Assert.False(UdsServiceParameters.TryReadMaxBlockLength(H("74"), out _));
        Assert.False(UdsServiceParameters.TryReadMaxBlockLength(H("74 00 01"), out _));
        Assert.False(UdsServiceParameters.TryReadMaxBlockLength(H("74 20 04"), out _));
        Assert.Contains("lengthFormatIdentifier 0x00", Decode("34 00 22 08 00 00 10", "74 00 01").ResponseSummary);
    }

    [Fact]
    public void TransferDataAndExitResponsesEchoParameterRecords()
    {
        Assert.Contains("block 0x05 acknowledged", Decode("36 05 AA", "76 05").ResponseSummary);
        Assert.Contains("transferResponseParameterRecord 2 byte(s)", Decode("36 05 AA", "76 05 01 02").ResponseSummary);
        Assert.Contains("transferResponseParameterRecord 0A 0B", Decode("37", "77 0A 0B").ResponseSummary);
        Assert.Contains("transferRequestParameterRecord 01", Decode("37 01").RequestSummary);
    }

    [Fact]
    public void PeriodicRequestNamesModeAndDids()
    {
        Assert.Contains("sendAtFastRate", Decode("2A 03 E4 E5").RequestSummary);
        Assert.Contains("0xF2E4, 0xF2E5", Decode("2A 03 E4 E5").RequestSummary);
        Assert.Contains("stopSending", Decode("2A 04 E4").RequestSummary);
        Assert.Contains("transmissionMode 0x09", Decode("2A 09").RequestSummary);
    }

    [Fact]
    public void DynamicDefineNamesDefinitionType()
    {
        Assert.Contains("defineByIdentifier · DID 0xF200", Decode("2C 01 F2 00 F1 90 01 02").RequestSummary);
        Assert.Contains("clearDynamicallyDefinedDataIdentifier", Decode("2C 03").RequestSummary);
    }

    [Fact]
    public void UnknownSubFunctionStaysRaw()
    {
        Assert.Contains("resetType 0x7E", Decode("11 7E").RequestSummary);
        Assert.Contains("sub 0x33", Decode("87 33 AA").RequestSummary);
        Assert.Contains("0x33", Decode("85 33 AA").RequestSummary);
    }

    [Fact]
    public void NoServicePayloadEverThrows()
    {
        byte[] services = [0x11, 0x28, 0x2A, 0x2C, 0x2F, 0x23, 0x3D, 0x34, 0x35, 0x36, 0x37, 0x85, 0x86, 0x87];
        foreach (var sid in services)
        {
            for (var length = 0; length <= 12; length++)
            {
                foreach (var fill in new byte[] { 0x00, 0x01, 0x04, 0x7F, 0xFF })
                {
                    var request = new byte[length + 1];
                    request[0] = sid;
                    Array.Fill(request, fill, 1, length);
                    var response = new byte[length + 1];
                    response[0] = (byte)(sid + 0x40);
                    Array.Fill(response, fill, 1, length);
                    var ex = Record.Exception(() =>
                    {
                        UdsServiceDecoder.Decode(new IsoTpMessage(0, 0x7E0, false, 0, 0, [0], request, true, string.Empty),
                            [new IsoTpMessage(0, 0x7E8, false, 1, 1, [1], response, true, string.Empty)], []);
                        UdsServiceParameters.DescribeRequest(sid, request, out _);
                        UdsServiceParameters.DescribeResponse(sid, response, request, out _);
                        UdsServiceParameters.DescribeRequest(sid, [], out _);
                    });
                    Assert.Null(ex);
                }
            }
        }
    }
}
