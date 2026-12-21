using RbgCanInsight.Analysis;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using Xunit;

namespace RbgCanInsight.Tests.R3.B1;

/// <summary>R3-05: ReadDTCInformation responses with DTCFormatIdentifier 0x02 (J1939 four-byte DTC) and WWH-OBD
/// routing. The byte placement of the fourth byte is unverified; these tests pin the documented layout and the
/// agreement with the J1939 DM1 decoder.</summary>
public sealed class DtcFormat02Tests
{
    private static readonly byte[] Dtc = [0x6E, 0x00, 0x03, 0x05]; // SPN 110, FMI 3, OC 5
    private static readonly byte[] Dtc2 = [0x64, 0x00, 0x04, 0x81]; // SPN 100, FMI 4, CM 1, OC 1

    private static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    [Fact]
    public void RenderIncludesOccurrenceAndConversionMethod()
    {
        Assert.Equal("SPN 110 FMI 3 OC 5", DtcFormats.Render(0x6E0003, DtcFormat.J1939, 0x05));
        Assert.Equal("SPN 100 FMI 4 OC 1 CM 1", DtcFormats.Render(0x640004, DtcFormat.J1939, 0x81));
        // Without a fourth byte or with another format the existing rendering is unchanged.
        Assert.Equal("SPN 110 FMI 3", DtcFormats.Render(0x6E0003, DtcFormat.J1939, null));
        Assert.Equal("SPN 110 FMI 3", DtcFormats.Render(0x6E0003, DtcFormat.J1939));
        Assert.Equal(DtcFormats.Render(0x0133AB, DtcFormat.Iso15031), DtcFormats.Render(0x0133AB, DtcFormat.Iso15031, 0x05));
        Assert.Equal(1, DtcFormats.ExtraBytes(DtcFormat.J1939));
        Assert.Equal(0, DtcFormats.ExtraBytes(DtcFormat.Iso15031));
        Assert.Equal(0, DtcFormats.ExtraBytes(null));
    }

    [Fact]
    public void StatusListWithLearnedJ1939Format_CarriesTheFourthByte()
    {
        var response = Concat([0x59, 0x02, 0xFF], Dtc, [0x09], Dtc2, [0x2F]);
        var report = DtcReportParser.Parse(response, DtcFormat.J1939)!;
        Assert.True(report.IsClean);
        Assert.Equal(2, report.Entries.Count);
        Assert.Equal(0x6E0003, report.Entries[0].Code);
        Assert.Equal((byte)0x05, report.Entries[0].Extra);
        Assert.Equal((byte)0x09, report.Entries[0].Status);
        Assert.Equal((byte)0x81, report.Entries[1].Extra);
        Assert.Equal((byte)0x2F, report.Entries[1].Status);
        Assert.Equal("SPN 100 FMI 4 OC 1 CM 1", DtcFormats.Render(report.Entries[1].Code, DtcFormat.J1939, report.Entries[1].Extra));
    }

    [Fact]
    public void MixedFormatsInOneTrace_AreParsedPerResponseFormat()
    {
        // Same 5-byte-per-record shape, interpreted with two different learned formats.
        var iso = Concat([0x59, 0x02, 0xFF], [0x01, 0x33, 0xAB, 0x09], [0x02, 0x44, 0xCD, 0x08]); // two 3-byte DTC + status
        var asIso = DtcReportParser.Parse(iso)!;
        Assert.Equal(2, asIso.Entries.Count);
        Assert.All(asIso.Entries, e => Assert.Null(e.Extra));
        var asJ1939 = DtcReportParser.Parse(Concat([0x59, 0x02, 0xFF], Dtc, [0x09]), DtcFormat.J1939)!;
        var entry = Assert.Single(asJ1939.Entries);
        Assert.Equal((byte)0x05, entry.Extra);
        // A count response names its own format and is unaffected by the learned one.
        var count = DtcReportParser.Parse([0x59, 0x01, 0xFF, 0x02, 0x00, 0x03], DtcFormat.Iso15031)!;
        Assert.Equal(DtcFormat.J1939, count.Format);
        Assert.Equal(3, count.Count);
    }

    [Fact]
    public void WwhReport_UsesItsOwnFormatIdentifier_ToWidenRecords()
    {
        // 0x42: group, status availability mask, severity availability mask, format id, then severity + DTC + status.
        var response = Concat([0x59, 0x42, 0x33, 0xFF, 0xFF, 0x02], [0x40], Dtc, [0x09]);
        var report = DtcReportParser.Parse(response)!;
        Assert.True(report.IsClean);
        var e = Assert.Single(report.Entries);
        Assert.Equal((byte)0x40, e.Severity);
        Assert.Equal((byte)0x05, e.Extra);
        Assert.Equal((byte)0x09, e.Status);
        var text = WwhObdDecoder.DescribeEntry(report, e);
        Assert.Contains("SPN 110 FMI 3 OC 5", text);
        Assert.Contains("checkAtNextHalt", text);
        Assert.Contains("emissions-system group", WwhObdDecoder.DescribeReport(report));
        Assert.Contains("SAE J1939-73", WwhObdDecoder.DescribeReport(report));
        Assert.Single(WwhObdDecoder.DescribeEntries(report));
    }

    [Fact]
    public void TruncatedFormat02Records_ReportAnIssueAndKeepWholeRecords()
    {
        var full = Concat([0x59, 0x02, 0xFF], Dtc, [0x09], Dtc2, [0x2F]);
        for (var cut = 3; cut < full.Length; cut++)
        {
            var report = DtcReportParser.Parse(full.AsSpan(0, cut), DtcFormat.J1939)!;
            var whole = (cut - 3) / 5;
            Assert.Equal(whole, report.Entries.Count);
            Assert.Equal((cut - 3) % 5 == 0, report.IsClean);
        }
        // Snapshot identification and fault counter shapes widen too and never throw when truncated.
        for (var cut = 0; cut <= 14; cut++)
        {
            var bytes = Concat([0x59, 0x03], Dtc, [0x01], Dtc2, [0x02]).Take(cut).ToArray();
            Assert.Null(Record.Exception(() => DtcReportParser.Parse(bytes, DtcFormat.J1939)));
            var counters = Concat([0x59, 0x14], Dtc, [0x10]).Take(cut).ToArray();
            Assert.Null(Record.Exception(() => DtcReportParser.Parse(counters, DtcFormat.J1939)));
        }
        var snap = DtcReportParser.Parse(Concat([0x59, 0x03], Dtc, [0x07]), DtcFormat.J1939)!;
        var s = Assert.Single(snap.Entries);
        Assert.Equal((byte)0x07, s.RecordNumber);
        Assert.Equal((byte)0x05, s.Extra);
    }

    [Fact]
    public void RecordDecoder_SnapshotWithJ1939Format_ReadsStatusAfterTheFourthByte()
    {
        var response = Concat([0x59, 0x04], Dtc, [0x09], [0x01, 0x00]); // record 1, no identifiers
        var request = new byte[] { 0x19, 0x04, 0x6E, 0x00, 0x03, 0xFF };
        var record = Assert.Single(DtcRecordDecoder.Decode(response, request, [], null, DtcFormat.J1939));
        Assert.Equal(0x6E0003, record.Code);
        Assert.Equal((byte)0x09, record.Status);
        Assert.Equal((byte)0x05, record.DtcExtraByte);
        Assert.Equal(1, record.RecordNumber);
        Assert.Equal("SPN 110 FMI 3 OC 5", record.DtcText);
        // Default (no format) keeps the three-byte layout and a hexadecimal DTC text.
        var plain = DtcRecordDecoder.Decode(Concat([0x59, 0x04, 0x6E, 0x00, 0x03, 0x09], [0x01, 0x00]), request, [], null);
        Assert.Equal("0x6E0003", Assert.Single(plain).DtcText);
        Assert.Null(plain[0].DtcExtraByte);
    }

    [Fact]
    public void RecordDecoder_StoredDataAndExtendedRecords_FollowTheWiderDtc()
    {
        var stored = Concat([0x59, 0x05], [0x02], Dtc, [0x09], [0x00]); // record number, DTC4, status, 0 identifiers
        var s = Assert.Single(DtcRecordDecoder.Decode(stored, [0x19, 0x05, 0xFF], [], null, DtcFormat.J1939));
        Assert.Equal(2, s.RecordNumber);
        Assert.Equal((byte)0x05, s.DtcExtraByte);
        Assert.Equal((byte)0x09, s.Status);

        var ext = Concat([0x59, 0x06], Dtc, [0x09], [0x03, 0xAA, 0xBB]);
        var e = Assert.Single(DtcRecordDecoder.Decode(ext, [0x19, 0x06, 0x6E, 0x00, 0x03, 0x03], [], null, DtcFormat.J1939));
        Assert.Equal(3, e.RecordNumber);
        Assert.Equal((byte)0x09, e.Status);
        Assert.Equal(DtcRecordKind.ExtendedData, e.Kind);
        Assert.Equal("SPN 110 FMI 3 OC 5", e.DtcText);
    }

    [Fact]
    public void RecordDecoder_TruncatedJ1939Responses_NeverThrow()
    {
        var full = Concat([0x59, 0x04], Dtc, [0x09], [0x01, 0x01, 0xF4, 0x0C, 0x0F, 0xA0]);
        for (var cut = 0; cut <= full.Length; cut++)
        {
            var bytes = full.Take(cut).ToArray();
            foreach (byte sub in new byte[] { 0x04, 0x05, 0x06, 0x10, 0x18, 0x19 })
            {
                var b = bytes.ToArray();
                if (b.Length > 1) b[1] = sub;
                Assert.Null(Record.Exception(() => DtcRecordDecoder.Decode(b, [0x19, sub, 0x6E, 0x00, 0x03, 0xFF], [], null, DtcFormat.J1939)));
            }
        }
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
        Assert.Equal(WwhObdDecoder.DescribeDid(0xF40C, [0x0F, 0xA0]), $"{value.Name} = {value.Physical}");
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
    public void FourthByte_AgreesWithTheJ1939DiagnosticDecoder_ForAllOccurrenceCounts()
    {
        for (var oc = 0; oc < 128; oc++)
        foreach (var cm in new[] { false, true })
        {
            var fourth = (byte)((cm ? 0x80 : 0) | oc);
            Assert.True(J1939DiagnosticDecoder.TryDecode(J1939DiagnosticDecoder.Dm1Pgn, [0x00, 0xFF, 0x6E, 0x00, 0x23, fourth], out var dm1));
            var d = Assert.Single(dm1!.Dtcs);
            var (spn, fmi) = DtcFormats.J1939Parts(0x6E0023);
            Assert.Equal(d.Spn, spn);
            Assert.Equal(d.Fmi, fmi);
            Assert.Equal(DtcFormats.J1939Extra(fourth), (d.ConversionMethod, d.OccurrenceCount));
        }
    }
}
