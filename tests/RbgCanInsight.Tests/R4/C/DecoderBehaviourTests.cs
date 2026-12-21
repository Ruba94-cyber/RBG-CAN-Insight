using System.Xml.Linq;
using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Xcp;
using RbgCanInsight.Dbc;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Diagnostics.Obd;
using RbgCanInsight.Domain;
using Xunit;

namespace RbgCanInsight.Tests.R4.C;

/// <summary>Direct behaviour tests for public helpers that were only covered indirectly (synthetic inputs only).</summary>
public sealed class DecoderBehaviourTests
{
    // ---- OBD mode 06 ----

    [Fact]
    public void Mode06RecordIsScaledAndPassesInsideItsLimits()
    {
        // MID 0x01, TID 0x05, UASID 0x07 (rpm, 0.25), value 16, min 0, max 64.
        var t = ObdMode06Decoder.DecodeRecord([0x01, 0x05, 0x07, 0x00, 0x10, 0x00, 0x00, 0x00, 0x40]);
        Assert.Equal(16, t.RawValue);
        Assert.True(t.UnitScalingKnown);
        Assert.Equal("rpm", t.Unit);
        Assert.Equal(4d, t.Value);
        Assert.Equal(0d, t.Min);
        Assert.Equal(16d, t.Max);
        Assert.StartsWith("pass", t.Verdict, StringComparison.Ordinal);
        Assert.Equal(
            "O2 sensor monitor bank 1 sensor 1 / Rich-to-lean sensor switch time: 4 rpm [min 0, max 16] pass (computed from the reported limits)",
            ObdMode06Decoder.Describe(t));
    }

    [Fact]
    public void Mode06VerdictReportsBelowMinimumAndAboveMaximum()
    {
        var below = ObdMode06Decoder.DecodeRecord([0x21, 0x01, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00, 0x05]);
        Assert.Equal("fail (below minimum) (computed from the reported limits)", below.Verdict);
        var above = ObdMode06Decoder.DecodeRecord([0x21, 0x01, 0x01, 0x00, 0x09, 0x00, 0x00, 0x00, 0x05]);
        Assert.Equal("fail (above maximum) (computed from the reported limits)", above.Verdict);
    }

    [Fact]
    public void Mode06SignedUasidReadsTwosComplementValues()
    {
        // 0x81 is the signed variant of UASID 0x01: value -2 lies in [-16, 16]; unsigned it would be 65534.
        var signed = ObdMode06Decoder.DecodeRecord([0x01, 0x01, 0x81, 0xFF, 0xFE, 0xFF, 0xF0, 0x00, 0x10]);
        Assert.True(signed.UnitScalingKnown);
        Assert.Equal(-2, signed.RawValue);
        Assert.StartsWith("pass", signed.Verdict, StringComparison.Ordinal);
    }

    [Fact]
    public void Mode06UnknownScalingKeepsRawValuesAndSaysSo()
    {
        var t = ObdMode06Decoder.DecodeRecord([0x99, 0x77, 0x55, 0x00, 0x09, 0x00, 0x00, 0x00, 0x05]);
        Assert.False(t.UnitScalingKnown);
        Assert.Null(t.Value);
        Assert.Equal("", t.Unit);
        Assert.Equal("Monitor 0x99 / Test 0x77: raw 9 [min raw 0, max raw 5] fail (above maximum) (computed from the reported limits); UASID 0x55 not in the catalog",
            ObdMode06Decoder.Describe(t));
    }

    [Fact]
    public void Mode06NamesFallBackToNumericIdentifiers()
    {
        Assert.Equal("Monitor 0x99", ObdMode06Decoder.MonitorName(0x99));
        Assert.Equal("Test 0x77", ObdMode06Decoder.TestName(0x77));
        Assert.Equal("Manufacturer test 0x90", ObdMode06Decoder.TestName(0x90));
        Assert.Equal("Misfire cylinder 1 data", ObdMode06Decoder.MonitorName(0xA2));
    }

    [Theory]
    [InlineData(0x00, true)]
    [InlineData(0x20, true)]
    [InlineData(0xC0, true)]
    [InlineData(0x21, false)]
    [InlineData(0x01, false)]
    public void SupportedMonitorBitmapIdentifiersAreMultiplesOf0x20(byte mid, bool expected) =>
        Assert.Equal(expected, ObdMode06Decoder.IsSupportedMonitorBitmap(mid));

    // ---- UDS 0x29 / 0x83 / 0x84 ----

    [Fact]
    public void AuthenticationAndTimingNamesIgnoreTheSuppressBit()
    {
        Assert.Equal("verifyCertificateUnidirectional", UdsExtendedServices.AuthenticationSubFunctionName(0x81));
        Assert.Equal("sub 0x7F", UdsExtendedServices.AuthenticationSubFunctionName(0x7F));
        Assert.Equal("deAuthentication successful", UdsExtendedServices.AuthenticationReturnName(0x10));
        Assert.Equal("authenticationReturnParameter 0x99", UdsExtendedServices.AuthenticationReturnName(0x99));
        Assert.Equal("setTimingParametersToGivenValues", UdsExtendedServices.TimingSubFunctionName(0x84));
    }

    [Fact]
    public void AuthenticationRequestsAreDescribedAndTruncationIsReported()
    {
        Assert.Equal("Truncated Authentication request", UdsExtendedServices.DescribeRequest(0x29, [0x29], out var none));
        Assert.Equal("", none);

        var text = UdsExtendedServices.DescribeRequest(0x29, [0x29, 0x05, 1, 2], out var name);
        Assert.Equal("requestChallengeForAuthentication", name);
        Assert.Equal("requestChallengeForAuthentication · 2 parameter byte(s)", text);
    }

    [Fact]
    public void TimingWriteRequestCarriesTheDecodedRecord()
    {
        // P2 = 0x0010 ms, P2* = 0x0100 * 10 ms.
        var text = UdsExtendedServices.DescribeRequest(0x83, [0x83, 0x04, 0x00, 0x10, 0x01, 0x00], out var name);
        Assert.Equal("setTimingParametersToGivenValues", name);
        Assert.Equal("setTimingParametersToGivenValues · P2 16 ms, P2* 2560 ms", text);

        Assert.Equal("readCurrentlyActiveTimingParameters",
            UdsExtendedServices.DescribeRequest(0x83, [0x83, 0x03], out _));
    }

    [Fact]
    public void SecuredDataRequestSplitsAdministrativeParameterFromPayload()
    {
        var text = UdsExtendedServices.DescribeRequest(0x84, [0x84, 0x12, 0x34, 1, 2, 3], out var obj);
        Assert.Equal("administrative parameter 0x1234", obj);
        Assert.Equal("administrative parameter 0x1234 · 3 security data byte(s)", text);
        Assert.Equal("Truncated SecuredDataTransmission request", UdsExtendedServices.DescribeRequest(0x84, [0x84, 0x12], out _));
    }

    [Fact]
    public void AuthenticationResponseNamesTheReturnParameterOrSaysItIsMissing()
    {
        Assert.Equal("requestChallengeForAuthentication: certificateVerified",
            UdsExtendedServices.DescribeResponse(0x29, [0x29, 0x05, 0x13], []));
        Assert.Equal("requestChallengeForAuthentication: no returnParameter",
            UdsExtendedServices.DescribeResponse(0x29, [0x29, 0x05], []));
        Assert.Equal("Truncated Authentication response", UdsExtendedServices.DescribeResponse(0x29, [0x29], []));
    }

    [Fact]
    public void TimingResponsesDecodeOnlyForReadSubFunctions()
    {
        Assert.Equal("readExtendedTimingParameterSet: P2 16 ms, P2* 2560 ms",
            UdsExtendedServices.DescribeResponse(0x83, [0x83, 0x01, 0x00, 0x10, 0x01, 0x00], []));
        // Sub-function 0x02 has no timing record in its response: the payload is only counted.
        Assert.Equal("setTimingParametersToDefaultValues · 4 byte(s)",
            UdsExtendedServices.DescribeResponse(0x83, [0x83, 0x02, 0x00, 0x10, 0x01, 0x00], []));
    }

    [Fact]
    public void SecuredDataResponseWithoutPayloadIsPlainText()
    {
        Assert.Equal("Secured data response", UdsExtendedServices.DescribeResponse(0x84, [0x84, 0x12, 0x34], []));
        Assert.Equal("Secured data response · administrative parameter 0x1234 · 1 byte(s)",
            UdsExtendedServices.DescribeResponse(0x84, [0x84, 0x12, 0x34, 0xAA], []));
    }

    [Fact]
    public void TimingValuesAreBigEndianMillisecondsAndTenMillisecondUnits()
    {
        Assert.True(UdsExtendedServices.TryReadTimingValues([0x00, 0x01, 0x00, 0x02], out var p2, out var p2Star));
        Assert.Equal(1d, p2);
        Assert.Equal(20d, p2Star);

        Assert.False(UdsExtendedServices.TryReadTimingValues([0x00, 0x01, 0x00], out _, out _));
        Assert.False(UdsExtendedServices.TryReadTimingRecord([0x00], out _));
    }

    [Fact]
    public void SessionTimingNeedsSixBytesAndReadsBytesTwoToFive()
    {
        Assert.True(UdsExtendedServices.TryReadSessionTiming([0x50, 0x02, 0x00, 0x32, 0x00, 0x64], out var text));
        Assert.Equal("P2 50 ms, P2* 1000 ms", text);
        Assert.False(UdsExtendedServices.TryReadSessionTiming([0x50, 0x02, 0x00, 0x32, 0x00], out _));
    }

    // ---- ODX communication parameters ----

    private static Dictionary<string, XElement> Definitions() => new()
    {
        ["CP_P2"] = XElement.Parse("<COMPARAM><SHORT-NAME>P2_Server_Max</SHORT-NAME><DATA-OBJECT-PROP-REF ID-REF=\"DOP_P2\"/></COMPARAM>"),
        ["DOP_P2"] = XElement.Parse("<DATA-OBJECT-PROP><UNIT-REF ID-REF=\"U_MS\"/></DATA-OBJECT-PROP>"),
        ["U_MS"] = XElement.Parse("<UNIT><SHORT-NAME>ms</SHORT-NAME></UNIT>"),
        ["CP_STMIN"] = XElement.Parse("<COMPARAM><SHORT-NAME>STmin</SHORT-NAME><DATA-OBJECT-PROP-REF ID-REF=\"DOP_US\"/></COMPARAM>"),
        ["DOP_US"] = XElement.Parse("<DATA-OBJECT-PROP><UNIT-REF ID-REF=\"U_US\"/></DATA-OBJECT-PROP>"),
        ["U_US"] = XElement.Parse("<UNIT><SHORT-NAME>us</SHORT-NAME></UNIT>"),
        ["CP_REQ"] = XElement.Parse("<COMPARAM><SHORT-NAME>CanPhysReqId</SHORT-NAME></COMPARAM>"),
        ["CP_RESP"] = XElement.Parse("<COMPARAM><SHORT-NAME>CanRespUSDTId</SHORT-NAME></COMPARAM>"),
    };

    [Fact]
    public void ComparamReferencesKeepOnlySimpleValuesOfNamedReferences()
    {
        var layer = XElement.Parse("""
            <LAYER>
              <COMPARAM-REFS>
                <COMPARAM-REF ID-REF="CP_P2"><SIMPLE-VALUE> 50 </SIMPLE-VALUE></COMPARAM-REF>
                <COMPARAM-REF ID-REF="CP_X"><COMPLEX-VALUE/></COMPARAM-REF>
                <COMPARAM-REF><SIMPLE-VALUE>1</SIMPLE-VALUE></COMPARAM-REF>
              </COMPARAM-REFS>
            </LAYER>
            """);
        var refs = OdxCommParamReader.ReadRefs(layer);
        Assert.Equal([("CP_P2", "50")], refs);
    }

    [Fact]
    public void LaterReferencesOverrideEarlierOnesAndUnitsComeFromTheDataObject()
    {
        var resolved = OdxCommParamReader.Resolve(
            [("CP_P2", "50"), ("CP_P2", "60"), ("CP_UNKNOWN", "1")], Definitions());
        var p2 = Assert.Single(resolved);
        Assert.Equal(new DiagnosticCommParam("P2_Server_Max", "60", "ms"), p2);
        Assert.Equal(60d, p2.Number);
    }

    [Fact]
    public void TimingLimitsAreConvertedOnlyWhenTheUnitIsDeclared()
    {
        var timing = OdxCommParamReader.Timing([
            new DiagnosticCommParam("P2_Server_Max", "50", "ms"),
            new DiagnosticCommParam("P2*_Server_Max", "500", "ms"),
            new DiagnosticCommParam("STmin", "2000", "us"),
        ]);
        Assert.Equal(new DiagnosticTimingLimits(50, 500, 2), timing);

        Assert.Null(OdxCommParamReader.Timing([new DiagnosticCommParam("P2_Server_Max", "50", "")]));
        Assert.Null(OdxCommParamReader.Timing([new DiagnosticCommParam("STmin", "2", "furlongs")]));
    }

    [Fact]
    public void CanIdentifiersAcceptHexAndDecimalButRejectNegativeOrOversizedValues()
    {
        var found = OdxCommParamReader.CanIdentifiers([
            new DiagnosticCommParam("CanPhysReqId", "0x7E0", ""),
            new DiagnosticCommParam("CanRespUSDTId", "2024", ""),
        ]);
        Assert.Equal((0x7E0u, 2024u), found);

        Assert.Equal((null, null), OdxCommParamReader.CanIdentifiers([
            new DiagnosticCommParam("CanPhysReqId", "-1", ""),
            new DiagnosticCommParam("CanRespUSDTId", "0x100000000", ""),
        ]));
    }

    // ---- XCP / CCP ----

    [Fact]
    public void XcpNamesAreLookedUpByCodeAndUnknownCodesAreNull()
    {
        Assert.Equal("CONNECT", XcpCatalog.XcpCommandName(0xFF));
        Assert.Equal("DOWNLOAD", XcpCatalog.XcpCommandName(0xF0));
        Assert.Null(XcpCatalog.XcpCommandName(0x00));
        Assert.Equal("CONNECT", XcpCatalog.CcpCommandName(0x01));
        Assert.Null(XcpCatalog.CcpErrorName(0x7F));
    }

    [Fact]
    public void HexFormatsUpperCaseAndMarksTruncation()
    {
        Assert.Equal("0A FF 00", XcpCatalog.Hex([0x0A, 0xFF, 0x00]));
        Assert.Equal("01 02 ...", XcpCatalog.Hex([1, 2, 3], max: 2));
        Assert.Equal("", XcpCatalog.Hex([]));
    }

    [Fact]
    public void ByteOrderComesFromTheCommModeBitOfAConnectResponse()
    {
        Assert.True(XcpParameterDecoder.ByteOrderFromConnectResponse([0xFF, 0x00, 0x01]));
        Assert.False(XcpParameterDecoder.ByteOrderFromConnectResponse([0xFF, 0x00, 0x00]));
        Assert.Null(XcpParameterDecoder.ByteOrderFromConnectResponse([0x00, 0x00, 0x01]));
        Assert.Null(XcpParameterDecoder.ByteOrderFromConnectResponse([0xFF, 0x00]));
    }

    [Fact]
    public void ConnectResponseListsResourcesAndByteOrder()
    {
        // Resources 0x05 = CAL/PAG and DAQ; COMM_MODE 0x01 = Motorola.
        var text = XcpParameterDecoder.DescribeXcpResponse(0xFF, [0xFF, 0x05, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00], true);
        Assert.Contains("CAL/PAG", text);
        Assert.Contains("DAQ", text);
        Assert.Contains("Motorola", text);
        Assert.DoesNotContain("STIM", text);
        Assert.Equal("", XcpParameterDecoder.DescribeXcpResponse(0xFF, [], null));
    }

    [Fact]
    public void ShortConnectResponseIsReportedAsShort()
    {
        Assert.StartsWith("(short CONNECT response)",
            XcpParameterDecoder.DescribeXcpResponse(0xFF, [0xFF, 0x05, 0x01], null), StringComparison.Ordinal);
    }

    // ---- fault / DBC name hints ----

    private static FaultMemoryEntry Fault(string name) => new(
        0x123456, "123456", name, "", "ECM", 0, 0, 1, 0x09, "testFailed", false, null, []);

    private static SignalTimeline Timeline(string messageName, string signalName)
    {
        var signal = new DbcSignal(signalName, 0, 8, DbcByteOrder.Intel,
            false, 1, 0, 0, 1, "", "ECM");
        var message = new DbcMessage(0x100, messageName, 8, "ECM", false, [signal]);
        return new SignalTimeline(message, signal, "fixture", channel: 0);
    }

    [Fact]
    public void FaultWordsSplitCamelCaseAndNormaliseAbbreviations()
    {
        var words = FaultSignalNameHints.FaultWords(Fault("Engine RPM plausibility"));
        Assert.True(words.SetEquals(new HashSet<string>(["engine", "speed"])));
    }

    [Fact]
    public void SignalNameOverlapScoresFourPerWordAndMessageOverlapOne()
    {
        var words = FaultSignalNameHints.FaultWords(Fault("Engine RPM plausibility"));

        var exact = FaultSignalNameHints.Evaluate(words, Timeline("EngineData", "EngineSpeed"));
        Assert.Equal(8, exact.Score);
        Assert.Equal("Unverified DTC/DBC label overlap: engine, speed (discovery hint, NOT a proven fault dependency)",
            exact.Explanation);

        var messageOnly = FaultSignalNameHints.Evaluate(words, Timeline("EngineData", "Cooling"));
        Assert.Equal(1, messageOnly.Score);

        var none = FaultSignalNameHints.Evaluate(words, Timeline("Brake", "Torque"));
        Assert.Equal(0, none.Score);
        Assert.Equal("Temporal proximity only; no DTC/DBC name match", none.Explanation);
    }

    [Fact]
    public void NullArgumentsAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => FaultSignalNameHints.FaultWords(null!));
        Assert.Throws<ArgumentNullException>(() => FaultSignalNameHints.Evaluate(new HashSet<string>(), null!));
    }
}
