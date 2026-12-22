using System.Diagnostics;
using RbgCanInsight.Analysis.Xcp;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Diagnostics.Obd;
using Xunit;

namespace RbgCanInsight.Tests.R4.B;

/// <summary>R4-10: seeded random payloads through every service/mode/PID decoder. Properties: never throws, the second
/// call gives the same answer, no text exposes NaN / Infinity, descriptions of known services are never empty.</summary>
public sealed class DecoderRandomPayloadTests
{
    [Fact]
    public void UdsServiceDecoder_AllServiceIdsAllLengths_NeverThrowsAndIsDeterministic()
    {
        var catalogs = FuzzSupport.Catalogs();
        var random = new Random(41001);
        var checkedCount = 0;
        for (var sid = 0; sid < 256; sid++)
        for (var length = 0; length <= 40; length++)
        for (var variant = 0; variant < 3; variant++)
        {
            var request = FuzzSupport.Message(0x7E0, FuzzSupport.WithPrefix(random, length, (byte)sid));
            var responsePayload = variant switch
            {
                0 => FuzzSupport.WithPrefix(random, length, (byte)(sid + 0x40)),
                1 => FuzzSupport.WithPrefix(random, Math.Max(length, 3), 0x7F, (byte)sid),
                _ => FuzzSupport.Bytes(random, length)
            };
            var response = FuzzSupport.Message(0x7E8, responsePayload, 1, 1);
            var cat = variant == 2 ? [] : catalogs;
            var context = $"SID {sid:X2} len {length} variant {variant}";
            var first = UdsServiceDecoder.Decode(request, [response], cat, FuzzSupport.Ecu);
            var second = UdsServiceDecoder.Decode(request, [response], cat, FuzzSupport.Ecu);
            Assert.Equal(FuzzSupport.Fingerprint(first), FuzzSupport.Fingerprint(second));
            FuzzSupport.AssertSane(first, context);
            Assert.False(string.IsNullOrWhiteSpace(first.ServiceName), "empty service name: " + context);
            checkedCount++;
        }
        Assert.Equal(256 * 41 * 3, checkedCount);
    }

    [Fact]
    public void UdsServiceDecoder_RequestOnlyAndResponseOnly_NeverThrow()
    {
        var random = new Random(41002);
        for (var sid = 0; sid < 256; sid++)
        for (var length = 0; length <= 24; length++)
        {
            var payload = FuzzSupport.WithPrefix(random, length, (byte)sid);
            var message = FuzzSupport.Message(0x7E0, payload);
            FuzzSupport.AssertSane(UdsServiceDecoder.Decode(message, [], [], null), $"request only {sid:X2}");
            FuzzSupport.AssertSane(UdsServiceDecoder.Decode(null, [message], [], null), $"response only {sid:X2}");
        }
        FuzzSupport.AssertSane(UdsServiceDecoder.Decode(null, [], [], null), "nothing");
    }

    [Fact]
    public void UdsServiceDecoder_DtcFormatJ1939_NeverThrows()
    {
        var random = new Random(41003);
        for (var length = 0; length <= 40; length++)
        for (var iteration = 0; iteration < 20; iteration++)
        {
            var sub = (byte)random.Next(0, 256);
            var request = FuzzSupport.Message(0x7E0, FuzzSupport.WithPrefix(random, 3 + random.Next(0, 6), 0x19, sub));
            var response = FuzzSupport.Message(0x7E8, FuzzSupport.WithPrefix(random, length, 0x59, sub), 1, 1);
            var format = iteration % 2 == 0 ? DtcFormat.J1939 : DtcFormat.Iso15031;
            var result = UdsServiceDecoder.Decode(request, [response], FuzzSupport.Catalogs(), FuzzSupport.Ecu, format);
            FuzzSupport.AssertSane(result, $"0x19 sub {sub:X2} len {length}");
        }
    }

    [Fact]
    public void DtcRecordDecoder_AllSubFunctions_NeverThrowsAndIsDeterministic()
    {
        var catalogs = FuzzSupport.Catalogs();
        var random = new Random(41004);
        for (var sub = 0; sub < 256; sub++)
        for (var length = 0; length <= 40; length++)
        for (var iteration = 0; iteration < 2; iteration++)
        {
            var response = FuzzSupport.WithPrefix(random, length, 0x59, (byte)sub);
            var request = FuzzSupport.WithPrefix(random, random.Next(0, 8), 0x19, (byte)sub);
            var format = iteration == 0 ? (DtcFormat?)null : DtcFormat.J1939;
            var a = DtcRecordDecoder.Decode(response, request, catalogs, FuzzSupport.Ecu, format);
            var b = DtcRecordDecoder.Decode(response, request, catalogs, FuzzSupport.Ecu, format);
            Assert.Equal(a.Select(r => r.SummaryText), b.Select(r => r.SummaryText));
            foreach (var record in a) FuzzSupport.AssertSane(record.SummaryText, $"sub {sub:X2} len {length}");
        }
        Assert.Empty(DtcRecordDecoder.Decode([], [], catalogs, null));
        Assert.Empty(DtcRecordDecoder.Decode([0x62, 0x01, 0x02], [], catalogs, null));
    }

    [Fact]
    public void KwpServiceDecoder_AllServiceIdsAllLengths_NeverThrowsAndIsDeterministic()
    {
        var catalogs = FuzzSupport.Catalogs();
        var random = new Random(41005);
        for (var sid = 0; sid < 256; sid++)
        for (var length = 0; length <= 40; length++)
        {
            var data = FuzzSupport.Bytes(random, length);
            var request1 = KwpServiceDecoder.DescribeRequest((byte)sid, data, catalogs, out var object1);
            var request2 = KwpServiceDecoder.DescribeRequest((byte)sid, data, catalogs, out var object2);
            Assert.Equal(request1, request2);
            Assert.Equal(object1, object2);
            FuzzSupport.AssertSane(request1, $"kwp request {sid:X2}");
            FuzzSupport.AssertSane(object1, $"kwp object {sid:X2}");
            var response1 = KwpServiceDecoder.DescribeResponse((byte)sid, data);
            Assert.Equal(response1, KwpServiceDecoder.DescribeResponse((byte)sid, data));
            FuzzSupport.AssertSane(response1, $"kwp response {sid:X2}");
        }
    }

    [Fact]
    public void ObdDecoder_AllModesAndPids_NeverThrowsAndIsDeterministic()
    {
        var random = new Random(41006);
        for (var mode = 1; mode <= 2; mode++)
        for (var pid = 0; pid < 256; pid++)
        for (var length = 0; length <= 40; length += length < 12 ? 1 : 7)
        {
            var data = FuzzSupport.Bytes(random, length);
            var a = ObdDecoder.DecodePid((byte)mode, (byte)pid, data);
            var b = ObdDecoder.DecodePid((byte)mode, (byte)pid, data);
            Assert.Equal(a.Text, b.Text);
            Assert.Equal(a.NumericValue, b.NumericValue);
            Assert.Equal(a.Name, b.Name);
            Assert.False(string.IsNullOrWhiteSpace(a.Name), $"empty name mode {mode} pid {pid:X2}");
            FuzzSupport.AssertSane(a.Text, $"obd text {mode:X2}/{pid:X2}");
            FuzzSupport.AssertSane(a.Name, "obd name");
            FuzzSupport.AssertSane(a.Issue, "obd issue");
            FuzzSupport.AssertSane(a.NumericValue, $"obd value {mode:X2}/{pid:X2}");
        }
    }

    [Fact]
    public void ObdDecoder_InfoTypesReadinessAndDtcText_NeverThrow()
    {
        var random = new Random(41007);
        for (var infoType = 0; infoType < 256; infoType++)
        for (var length = 0; length <= 40; length++)
        {
            var data = FuzzSupport.Bytes(random, length);
            var value = ObdDecoder.DecodeInfoType((byte)infoType, data);
            Assert.Equal(value.Text, ObdDecoder.DecodeInfoType((byte)infoType, data).Text);
            FuzzSupport.AssertSane(value.Text, $"info type {infoType:X2}");
            FuzzSupport.AssertSane(value.NumericValue, $"info type {infoType:X2}");
        }
        for (var length = 4; length <= 12; length++)
        for (var iteration = 0; iteration < 50; iteration++)
        {
            var readiness = ObdDecoder.DecodeReadiness(FuzzSupport.Bytes(random, length));
            Assert.NotEmpty(readiness.Monitors);
        }
        for (var a = 0; a < 256; a++)
        for (var b = 0; b < 256; b += 5)
            Assert.False(string.IsNullOrWhiteSpace(ObdDecoder.DtcText((byte)a, (byte)b)));
    }

    [Fact]
    public void ObdMode06Decoder_RandomRecords_NeverThrowAndHaveFiniteValues()
    {
        var random = new Random(41008);
        for (var iteration = 0; iteration < 20000; iteration++)
        {
            var record = FuzzSupport.Bytes(random, ObdMode06Decoder.RecordLength + random.Next(0, 8));
            var a = ObdMode06Decoder.DecodeRecord(record);
            var text = ObdMode06Decoder.Describe(a);
            Assert.Equal(text, ObdMode06Decoder.Describe(ObdMode06Decoder.DecodeRecord(record)));
            Assert.False(string.IsNullOrWhiteSpace(text));
            FuzzSupport.AssertSane(text, "mode 06");
            FuzzSupport.AssertSane(a.Value, "mode 06 value");
        }
        for (var id = 0; id < 256; id++)
        {
            Assert.False(string.IsNullOrWhiteSpace(ObdMode06Decoder.MonitorName((byte)id)));
            Assert.False(string.IsNullOrWhiteSpace(ObdMode06Decoder.TestName((byte)id)));
        }
    }

    [Fact]
    public void WwhObdDecoder_RandomDids_NeverThrowAndAreDeterministic()
    {
        var random = new Random(41009);
        for (var did = 0xF400; did <= 0xF8FF; did += 3)
        for (var length = 0; length <= 20; length += 2)
        {
            var data = FuzzSupport.Bytes(random, length);
            var a = WwhObdDecoder.DecodeDid(did, data);
            var b = WwhObdDecoder.DecodeDid(did, data);
            Assert.Equal(a?.Text, b?.Text);
            Assert.Equal(a?.Name, b?.Name);
            FuzzSupport.AssertSane(a?.Text, $"wwh {did:X4}");
            FuzzSupport.AssertSane(WwhObdDecoder.DescribeDid(did, data), $"wwh describe {did:X4}");
            Assert.True(WwhObdDecoder.IsWwhObdDid(did) || did >> 8 == 0xF9);
        }
        for (var value = 0; value < 256; value++)
        {
            var (severity, cls) = WwhObdDecoder.DescribeSeverity((byte)value);
            Assert.False(string.IsNullOrWhiteSpace(severity));
            Assert.False(string.IsNullOrWhiteSpace(cls));
            Assert.False(string.IsNullOrWhiteSpace(WwhObdDecoder.FunctionalGroupName((byte)value)));
        }
    }

    [Fact]
    public void XcpAndCcpDescriptions_AllCodesAllLengths_NeverThrowAndAreDeterministic()
    {
        var random = new Random(41010);
        for (var code = 0; code < 256; code++)
        for (var length = 0; length <= 40; length++)
        foreach (bool? mot in new bool?[] { null, true, false })
        {
            var packet = FuzzSupport.WithPrefix(random, length, (byte)code);
            var texts = new[]
            {
                XcpParameterDecoder.DescribeXcpRequest(packet, mot),
                XcpParameterDecoder.DescribeXcpResponse(code, packet, mot),
                XcpParameterDecoder.DescribeCcpRequest(packet),
                XcpParameterDecoder.DescribeCcpResponse(code, packet)
            };
            var again = new[]
            {
                XcpParameterDecoder.DescribeXcpRequest(packet, mot),
                XcpParameterDecoder.DescribeXcpResponse(code, packet, mot),
                XcpParameterDecoder.DescribeCcpRequest(packet),
                XcpParameterDecoder.DescribeCcpResponse(code, packet)
            };
            Assert.Equal(texts, again);
            foreach (var text in texts) FuzzSupport.AssertSane(text, $"xcp/ccp code {code:X2} len {length}");
            XcpParameterDecoder.ByteOrderFromConnectResponse(packet);
        }
    }

    [Fact]
    public void ThisSuite_StaysFast()
    {
        // Guard for the 15 s budget of the whole R4/B folder: the heaviest decoder loop must stay well below it.
        var watch = Stopwatch.StartNew();
        var random = new Random(41011);
        var catalogs = FuzzSupport.Catalogs();
        for (var i = 0; i < 2000; i++)
        {
            var request = FuzzSupport.Message(0x7E0, FuzzSupport.Bytes(random, 1 + random.Next(0, 30)));
            var response = FuzzSupport.Message(0x7E8, FuzzSupport.Bytes(random, 1 + random.Next(0, 30)), 1, 1);
            UdsServiceDecoder.Decode(request, [response], catalogs, FuzzSupport.Ecu);
        }
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
    }
}
