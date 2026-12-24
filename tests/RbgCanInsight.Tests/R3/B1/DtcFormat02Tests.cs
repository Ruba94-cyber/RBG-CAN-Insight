using RbgCanInsight.Analysis;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using Xunit;

namespace RbgCanInsight.Tests.R3.B1;

/// <summary>R3-05: ReadDTCInformation responses with DTCFormatIdentifier 0x02 and WWH-OBD routing. The DTC is three
/// bytes (SPN 19 bits + FMI 5 bits fill them; occurrence count and conversion method belong to J1939 DM messages only).
/// A response that fits only a four-byte layout is kept raw. Not verified against the standard.</summary>
public sealed class DtcFormat02Tests
{
    private static readonly byte[] Dtc = [0x6E, 0x00, 0x03]; // SPN 110, FMI 3
    private static readonly byte[] Dtc2 = [0x64, 0x00, 0x04]; // SPN 100, FMI 4

    private static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    [Fact]
    public void StatusListWithLearnedJ1939Format_UsesThreeByteDtcs()
    {
        var response = Concat([0x59, 0x02, 0xFF], Dtc, [0x09], Dtc2, [0x2F]);
        var report = DtcReportParser.Parse(response, DtcFormat.J1939)!;
        Assert.True(report.IsClean);
        Assert.Equal([(0x6E0003, (byte?)0x09), (0x640004, 0x2F)], report.Entries.Select(e => (e.Code, e.Status)));
        Assert.Equal("SPN 100 FMI 4", DtcFormats.Render(report.Entries[1].Code, DtcFormat.J1939));
    }

    [Fact]
    public void DecodedDtcsRecordsAndParserAgreeOnThreeByteDtcs()
    {
        var list = UdsServiceDecoder.Decode(Message([0x19, 0x02, 0xFF]), [Message(Concat([0x59, 0x02, 0xFF], Dtc, [0x09]))],
            [], null, DtcFormat.J1939);
        var dtc = Assert.Single(list.Dtcs);
        Assert.Equal((0x6E0003, "SPN 110 FMI 3", (byte?)0x09), (dtc.Code, dtc.CodeText, dtc.Status));

        var snapshot = UdsServiceDecoder.Decode(Message([0x19, 0x04, 0x6E, 0x00, 0x03, 0xFF]),
            [Message(Concat([0x59, 0x04], Dtc, [0x09], [0x01, 0x00]))], [], null, DtcFormat.J1939);
        var record = Assert.Single(snapshot.DtcRecords);
        Assert.Equal((0x6E0003, "SPN 110 FMI 3", (byte?)0x09, 1), (record.Code, record.DtcText, record.Status, record.RecordNumber));
        Assert.Equal("SPN 110 FMI 3", Assert.Single(snapshot.Dtcs).CodeText);
    }

    private static IsoTpMessage Message(byte[] payload) => new(0, 0x7E8, false, 0, 0, [0], payload, true, string.Empty);

    [Theory]
    [InlineData("59 02 FF 6E 00 03 05 09")] // one "four-byte DTC + status" record
    [InlineData("59 03 6E 00 03 05 01")]
    [InlineData("59 14 6E 00 03 05 10")]
    [InlineData("59 04 6E 00 03 05 09")]
    [InlineData("59 06 6E 00 03 05 09")]
    [InlineData("59 18 01 6E 00 03 05 09")]
    [InlineData("59 42 33 FF FF 02 40 6E 00 03 05 09")]
    public void LengthThatFitsOnlyAFourByteDtcStaysRawAndIsFlagged(string hex)
    {
        var response = Convert.FromHexString(hex.Replace(" ", ""));
        var report = DtcReportParser.Parse(response, DtcFormat.J1939)!;
        Assert.Empty(report.Entries);
        Assert.Contains(report.Issues, i => i.Contains("non-standard"));
        Assert.Empty(DtcRecordDecoder.Decode(response, [0x19, response[1], 0x6E, 0x00, 0x03, 0xFF], [], null, DtcFormat.J1939));
        var decoded = UdsServiceDecoder.Decode(Message([0x19, response[1], 0x6E, 0x00, 0x03, 0xFF]), [Message(response)],
            [], null, DtcFormat.J1939);
        Assert.Empty(decoded.Dtcs);
        Assert.Contains("non-standard", decoded.ResponseSummary);
    }

    [Fact]
    public void CountResponseNamesItsOwnFormat()
    {
        var count = DtcReportParser.Parse([0x59, 0x01, 0xFF, 0x02, 0x00, 0x03], DtcFormat.Iso15031)!;
        Assert.Equal(DtcFormat.J1939, count.Format);
        Assert.Equal(3, count.Count);
    }

    [Fact]
    public void WwhReport_WithJ1939FormatIdentifier_UsesThreeByteDtcs()
    {
        // 0x42: group, status availability mask, severity availability mask, format id, then severity + DTC + status.
        var response = Concat([0x59, 0x42, 0x33, 0xFF, 0xFF, 0x02], [0x40], Dtc, [0x09]);
        var report = DtcReportParser.Parse(response)!;
        Assert.True(report.IsClean);
        var e = Assert.Single(report.Entries);
        Assert.Equal((byte)0x40, e.Severity);
        Assert.Equal((byte)0x09, e.Status);
        var text = WwhObdDecoder.DescribeEntry(report, e);
        Assert.Contains("SPN 110 FMI 3", text);
        Assert.DoesNotContain(" OC ", text);
        Assert.Contains("checkAtNextHalt", text);
        Assert.Contains("emissions-system group", WwhObdDecoder.DescribeReport(report));
        Assert.Contains("SAE J1939-73", WwhObdDecoder.DescribeReport(report));
        Assert.Single(WwhObdDecoder.DescribeEntries(report));
    }

    [Fact]
    public void TruncatedFormat02Responses_NeverThrow()
    {
        var full = Concat([0x59, 0x04], Dtc, [0x09], [0x01, 0x01, 0xF4, 0x0C, 0x0F, 0xA0]);
        for (var cut = 0; cut <= full.Length; cut++)
        foreach (byte sub in new byte[] { 0x02, 0x03, 0x04, 0x05, 0x06, 0x10, 0x14, 0x18, 0x19 })
        {
            var bytes = full.Take(cut).ToArray();
            if (bytes.Length > 1) bytes[1] = sub;
            Assert.Null(Record.Exception(() => DtcReportParser.Parse(bytes, DtcFormat.J1939)));
            Assert.Null(Record.Exception(() => DtcRecordDecoder.Decode(bytes, [0x19, sub, 0x6E, 0x00, 0x03, 0xFF], [], null, DtcFormat.J1939)));
        }
    }

    [Fact]
    public void RecordDecoder_StoredDataAndExtendedRecords_UseThreeByteDtcs()
    {
        var stored = Concat([0x59, 0x05], [0x02], Dtc, [0x09], [0x00]); // record number, DTC, status, 0 identifiers
        var s = Assert.Single(DtcRecordDecoder.Decode(stored, [0x19, 0x05, 0xFF], [], null, DtcFormat.J1939));
        Assert.Equal(2, s.RecordNumber);
        Assert.Equal((byte)0x09, s.Status);

        var ext = Concat([0x59, 0x06], Dtc, [0x09], [0x03, 0xAA, 0xBB]);
        var e = Assert.Single(DtcRecordDecoder.Decode(ext, [0x19, 0x06, 0x6E, 0x00, 0x03, 0x03], [], null, DtcFormat.J1939));
        Assert.Equal(3, e.RecordNumber);
        Assert.Equal((byte)0x09, e.Status);
        Assert.Equal(DtcRecordKind.ExtendedData, e.Kind);
        Assert.Equal("SPN 110 FMI 3", e.DtcText);
    }

    [Fact]
    public void WwhObdIdentifiersInSnapshots_AreDecodedWithTheJ1979Tables()
    {
        // DID 0xF40C = OBD PID 0x0C engine speed (2 bytes): (256*A+B)/4 = 1000 rpm.
        var response = Concat([0x59, 0x04, 0x01, 0x33, 0xAB, 0x09], [0x01, 0x01, 0xF4, 0x0C, 0x0F, 0xA0]);
        var record = Assert.Single(DtcRecordDecoder.Decode(response, [0x19, 0x04, 0x01, 0x33, 0xAB, 0x01], [], null));
        var value = Assert.Single(record.Values);
        Assert.Contains("OBD PID 0x0C", value.Name);
        Assert.Contains("1000", value.Physical);
        Assert.Equal("rpm", value.Unit);
        Assert.Equal(1000.0, value.NumericValue);
        Assert.Equal(0xF40C, value.Did);
        Assert.Contains("WWH-OBD", value.Meaning);
        Assert.Equal(string.Empty, record.Note);
        Assert.Equal(WwhObdDecoder.DescribeDid(0xF40C, [0x0F, 0xA0]), $"{value.Name} = {value.Physical} {value.Unit}");
    }

    [Fact]
    public void NonWwhUnknownDid_StaysRawWithReason()
    {
        var response = Concat([0x59, 0x04, 0x01, 0x33, 0xAB, 0x09], [0x01, 0x01, 0x12, 0x34, 0x0F, 0xA0]);
        var record = Assert.Single(DtcRecordDecoder.Decode(response, [0x19, 0x04, 0x01, 0x33, 0xAB, 0x01], [], null));
        Assert.NotEmpty(record.Note);
        Assert.Null(WwhObdDecoder.DescribeDid(0x1234, [1, 2]));
    }

    [Fact]
    public void SpnAndFmiAgreeWithTheJ1939DiagnosticDecoder()
    {
        Assert.True(J1939DiagnosticDecoder.TryDecode(J1939DiagnosticDecoder.Dm1Pgn, [0x00, 0xFF, 0x6E, 0x00, 0x23, 0x05], out var dm1));
        var d = Assert.Single(dm1!.Dtcs);
        Assert.Equal((d.Spn, d.Fmi), DtcFormats.J1939Parts(0x6E0023));
    }
}
