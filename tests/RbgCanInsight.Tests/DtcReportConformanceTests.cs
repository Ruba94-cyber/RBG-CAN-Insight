using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>Conformance matrix for every ISO 14229-1 ReadDTCInformation sub-function: one golden response each,
/// truncation at every length, DTC format rendering and the readable request arguments.</summary>
public sealed class DtcReportConformanceTests
{
    private static IsoTpMessage Message(uint id, byte[] payload, long time = 0) =>
        new(0, id, false, time, time, [0], payload, true, string.Empty);

    private static DecodedUdsOperation Decode(byte[] request, byte[] response) =>
        UdsServiceDecoder.Decode(Message(0x7E0, request), [Message(0x7E8, response, 1_000_000)], []);

    private static readonly byte[] Dtc = [0x12, 0x34, 0x56];

    /// <summary>Golden responses (sub, response, expected entry count, availability mask, format).</summary>
    public static IEnumerable<object?[]> StatusLists() =>
    [
        [(byte)0x02, new byte[] { 0x59, 0x02, 0xFF, 0x12, 0x34, 0x56, 0x2F, 0xAA, 0xBB, 0xCC, 0x08 }, 2, (byte)0xFF, null],
        [(byte)0x0A, new byte[] { 0x59, 0x0A, 0x7F, 0x12, 0x34, 0x56, 0x00 }, 1, (byte)0x7F, null],
        [(byte)0x0B, new byte[] { 0x59, 0x0B, 0x7F, 0x12, 0x34, 0x56, 0x2F }, 1, (byte)0x7F, null],
        [(byte)0x0C, new byte[] { 0x59, 0x0C, 0x7F, 0x12, 0x34, 0x56, 0x2F }, 1, (byte)0x7F, null],
        [(byte)0x0D, new byte[] { 0x59, 0x0D, 0x7F, 0x12, 0x34, 0x56, 0x2F }, 1, (byte)0x7F, null],
        [(byte)0x0E, new byte[] { 0x59, 0x0E, 0x7F, 0x12, 0x34, 0x56, 0x2F }, 1, (byte)0x7F, null],
        [(byte)0x0F, new byte[] { 0x59, 0x0F, 0xFF, 0x12, 0x34, 0x56, 0x2F }, 1, (byte)0xFF, null],
        [(byte)0x13, new byte[] { 0x59, 0x13, 0xFF, 0x12, 0x34, 0x56, 0x2F }, 1, (byte)0xFF, null],
        [(byte)0x15, new byte[] { 0x59, 0x15, 0xFF, 0x12, 0x34, 0x56, 0x2F }, 1, (byte)0xFF, null],
        [(byte)0x08, new byte[] { 0x59, 0x08, 0xFF, 0x20, 0x01, 0x12, 0x34, 0x56, 0x2F }, 1, (byte)0xFF, null],
        [(byte)0x09, new byte[] { 0x59, 0x09, 0xFF, 0x40, 0x02, 0x12, 0x34, 0x56, 0x2F }, 1, (byte)0xFF, null],
        [(byte)0x17, new byte[] { 0x59, 0x17, 0x01, 0xFF, 0x12, 0x34, 0x56, 0x2F }, 1, (byte)0xFF, null],
        [(byte)0x1A, new byte[] { 0x59, 0x1A, 0xFF, 0x05, 0x12, 0x34, 0x56, 0x2F }, 1, (byte)0xFF, null],
        [(byte)0x42, new byte[] { 0x59, 0x42, 0x33, 0x7F, 0xE0, 0x04, 0x20, 0x12, 0x34, 0x56, 0x2F }, 1, (byte)0x7F, (byte)0x04],
        [(byte)0x55, new byte[] { 0x59, 0x55, 0x33, 0x7F, 0x04, 0x12, 0x34, 0x56, 0x2F }, 1, (byte)0x7F, (byte)0x04],
        [(byte)0x56, new byte[] { 0x59, 0x56, 0x33, 0x7F, 0x00, 0x11, 0x12, 0x34, 0x56, 0x2F }, 1, (byte)0x7F, (byte)0x00],
    ];

    [Theory]
    [MemberData(nameof(StatusLists))]
    public void StatusListSubFunction_ParsesEveryRecord(
        byte sub, byte[] response, int entries, byte availability, byte? format)
    {
        var report = DtcReportParser.Parse(response);
        Assert.NotNull(report);
        Assert.True(report.IsClean, string.Join("; ", report.Issues));
        Assert.Equal(sub, report.SubFunction);
        Assert.Equal(DtcResponseKind.StatusList, report.Kind);
        Assert.Equal(entries, report.Entries.Count);
        Assert.Equal(availability, report.AvailabilityMask);
        Assert.Equal(format, report.FormatIdentifier);
        Assert.Equal(0x123456, report.Entries[0].Code);
    }

    [Theory]
    [MemberData(nameof(StatusLists))]
    public void StatusListSubFunction_ReachesTheDecodedOperation(
        byte sub, byte[] response, int entries, byte availability, byte? format)
    {
        _ = availability; _ = format;
        var decoded = Decode([0x19, sub, 0xFF], response);
        Assert.Equal(entries, decoded.Dtcs.Count);
        Assert.Equal(0x123456, decoded.Dtcs[0].Code);
        Assert.Contains(DtcReportCatalog.Find(sub)!.Name, decoded.ResponseSummary);
    }

    [Fact]
    public void SeverityRecords_KeepSeverityAndFunctionalUnit()
    {
        var report = DtcReportParser.Parse([0x59, 0x08, 0xFF, 0x20, 0x01, 0x12, 0x34, 0x56, 0x2F])!;
        var entry = Assert.Single(report.Entries);
        Assert.Equal((byte)0x20, entry.Severity);
        Assert.Equal((byte)0x01, entry.FunctionalUnit);
        Assert.Equal((byte)0x2F, entry.Status);
    }

    [Theory]
    [InlineData((byte)0x01)]
    [InlineData((byte)0x07)]
    [InlineData((byte)0x11)]
    [InlineData((byte)0x12)]
    public void CountSubFunction_ReadsAvailabilityFormatAndCount(byte sub)
    {
        var response = new byte[] { 0x59, sub, 0xFF, 0x01, 0x01, 0x2C };
        var report = DtcReportParser.Parse(response)!;
        Assert.True(report.IsClean);
        Assert.Equal(DtcResponseKind.Count, report.Kind);
        Assert.Equal(300, report.Count);
        Assert.Equal((byte)0xFF, report.AvailabilityMask);
        Assert.Equal(DtcFormat.Iso14229, report.Format);
        var decoded = Decode([0x19, sub, 0x08], response);
        Assert.Contains("300 DTC(s)", decoded.ResponseSummary);
        Assert.Contains("ISO 14229-1", decoded.ResponseSummary);
    }

    [Fact]
    public void CountResponse_WithTrailingBytes_IsFlagged()
    {
        var report = DtcReportParser.Parse([0x59, 0x01, 0xFF, 0x00, 0x00, 0x02, 0xEE])!;
        Assert.Equal(2, report.Count);
        Assert.Single(report.Issues);
    }

    [Fact]
    public void SnapshotIdentification_ListsDtcAndRecordNumbers()
    {
        var report = DtcReportParser.Parse([0x59, 0x03, 0x12, 0x34, 0x56, 0x01, 0xAA, 0xBB, 0xCC, 0x02])!;
        Assert.Equal([0x123456, 0xAABBCC], report.Entries.Select(e => e.Code));
        Assert.Equal<byte?>([0x01, 0x02], report.Entries.Select(e => e.RecordNumber).ToArray());
    }

    [Fact]
    public void FaultDetectionCounters_ListDtcAndCounter()
    {
        var report = DtcReportParser.Parse([0x59, 0x14, 0x12, 0x34, 0x56, 0x7F, 0x00, 0x00, 0x01, 0x80])!;
        Assert.Equal<byte?>([0x7F, 0x80], report.Entries.Select(e => e.Counter).ToArray());
    }

    [Fact]
    public void RecordDataSubFunctions_ExposeTheLeadingDtc()
    {
        var by04 = DtcReportParser.Parse([0x59, 0x04, 0x12, 0x34, 0x56, 0x09, 0x01, 0x00])!;
        Assert.Equal(0x123456, Assert.Single(by04.Entries).Code);
        var by05 = DtcReportParser.Parse([0x59, 0x05, 0x03, 0x12, 0x34, 0x56, 0x09, 0x00])!;
        Assert.Equal<byte?>(0x03, Assert.Single(by05.Entries).RecordNumber);
        var by16 = DtcReportParser.Parse([0x59, 0x16, 0x02, 0x12, 0x34, 0x56, 0x09, 0xAA])!;
        Assert.Equal(0x123456, Assert.Single(by16.Entries).Code);
        var by18 = DtcReportParser.Parse([0x59, 0x18, 0x01, 0x12, 0x34, 0x56, 0x09, 0x01, 0x00])!;
        Assert.Equal(0x123456, Assert.Single(by18.Entries).Code);
        var by19 = DtcReportParser.Parse([0x59, 0x19, 0x01, 0x12, 0x34, 0x56, 0x09, 0x01, 0xAA])!;
        Assert.Equal<byte?>(0x09, Assert.Single(by19.Entries).Status);
    }

    [Fact]
    public void UserDefinedMemorySnapshot_IsDecodedByTheRecordDecoder()
    {
        var did = new DidParameter(0xF405, "Speed", "Vehicle speed", "", "km/h", 0, 255, 0.5, 0, "A_UINT8", 8,
            "ECM", "fixture.cdd");
        var catalog = new DidCatalog("fixture", "ECM", "fixture.cdd", [did], null);
        var response = new byte[] { 0x59, 0x18, 0x01, 0x12, 0x34, 0x56, 0x09, 0x01, 0x01, 0xF4, 0x05, 0x2A };
        var decoded = UdsServiceDecoder.Decode(
            Message(0x7E0, [0x19, 0x18, 0x12, 0x34, 0x56, 0xFF, 0x01]),
            [Message(0x7E8, response, 1)], [catalog], "ECM");
        var record = Assert.Single(decoded.DtcRecords);
        Assert.Equal(0x123456, record.Code);
        Assert.Equal(DtcRecordKind.Snapshot, record.Kind);
        Assert.Equal("21", Assert.Single(record.Values).Physical);
        Assert.Equal(0x123456, Assert.Single(decoded.Dtcs).Code);
    }

    [Fact]
    public void UserDefinedMemoryExtendedData_KeepsRawBytesWhenNoDefinitionExists()
    {
        var decoded = Decode([0x19, 0x19, 0x12, 0x34, 0x56, 0x01, 0x01],
            [0x59, 0x19, 0x01, 0x12, 0x34, 0x56, 0x09, 0x01, 0xAA, 0xBB]);
        var record = Assert.Single(decoded.DtcRecords);
        Assert.Equal(DtcRecordKind.ExtendedData, record.Kind);
        Assert.Equal(1, record.RecordNumber);
        Assert.Contains("no extended-data definition", record.Note);
        Assert.Equal(0x123456, Assert.Single(decoded.Dtcs).Code);
    }

    [Fact]
    public void Catalog_CoversEverySubFunctionOfTheConformanceList()
    {
        byte[] required =
        [
            0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10, 0x11,
            0x12, 0x13, 0x14, 0x15, 0x16, 0x17, 0x18, 0x19, 0x1A, 0x42, 0x55, 0x56
        ];
        foreach (var sub in required)
            Assert.NotNull(DtcReportCatalog.Find(sub));
        Assert.Equal(required.Length, DtcReportCatalog.All.Count);
        Assert.Equal(DtcReportCatalog.All.Count, DtcReportCatalog.All.Select(r => r.SubFunction).Distinct().Count());
    }

    [Fact]
    public void Catalog_IgnoresTheSuppressBit()
    {
        Assert.Equal("reportDTCByStatusMask", DtcReportCatalog.Find(0x82)!.Name);
        Assert.Null(DtcReportCatalog.Find(0x2B));
    }

    [Fact]
    public void UnknownSubFunction_IsReportedNotGuessed()
    {
        var report = DtcReportParser.Parse([0x59, 0x2B, 0x01, 0x02])!;
        Assert.Equal(DtcResponseKind.Other, report.Kind);
        Assert.Empty(report.Entries);
        Assert.False(report.IsClean);
    }

    [Fact]
    public void NonPositiveOrTooShortInput_ReturnsNull()
    {
        Assert.Null(DtcReportParser.Parse([]));
        Assert.Null(DtcReportParser.Parse([0x59]));
        Assert.Null(DtcReportParser.Parse([0x7F, 0x19, 0x31]));
    }

    [Fact]
    public void TrailingPartialRecord_IsReportedAndWholeRecordsKept()
    {
        var report = DtcReportParser.Parse([0x59, 0x02, 0xFF, 0x12, 0x34, 0x56, 0x2F, 0x01, 0x02])!;
        Assert.Single(report.Entries);
        Assert.Contains("trailing", Assert.Single(report.Issues));
    }

    public static IEnumerable<object[]> AllGoldenResponses() =>
        StatusLists().Select(row => new object[] { row[1]! })
            .Concat([
                [new byte[] { 0x59, 0x01, 0xFF, 0x01, 0x00, 0x02 }],
                [new byte[] { 0x59, 0x03, 0x12, 0x34, 0x56, 0x01 }],
                [new byte[] { 0x59, 0x04, 0x12, 0x34, 0x56, 0x09, 0x01, 0x01, 0xF4, 0x05, 0x2A }],
                [new byte[] { 0x59, 0x05, 0x01, 0x12, 0x34, 0x56, 0x09, 0x01, 0xF4, 0x05, 0x2A }],
                [new byte[] { 0x59, 0x06, 0x12, 0x34, 0x56, 0x09, 0x01, 0xAA }],
                [new byte[] { 0x59, 0x10, 0x12, 0x34, 0x56, 0x09, 0x01, 0xAA }],
                [new byte[] { 0x59, 0x14, 0x12, 0x34, 0x56, 0x7F }],
                [new byte[] { 0x59, 0x16, 0x01, 0x12, 0x34, 0x56, 0x09, 0xAA }],
                [new byte[] { 0x59, 0x18, 0x01, 0x12, 0x34, 0x56, 0x09, 0x01, 0x00 }],
                [new byte[] { 0x59, 0x19, 0x01, 0x12, 0x34, 0x56, 0x09, 0x01, 0xAA }],
            ]);

    [Theory]
    [MemberData(nameof(AllGoldenResponses))]
    public void EveryPrefixOfEveryResponse_NeverThrows(byte[] response)
    {
        for (var length = 0; length <= response.Length; length++)
        {
            var truncated = response[..length];
            var ex = Record.Exception(() =>
            {
                DtcReportParser.Parse(truncated);
                if (length > 1) Decode([0x19, response[1], 0xFF, 0x12, 0x34, 0x56, 0x01], truncated);
            });
            Assert.Null(ex);
        }
    }

    [Fact]
    public void RandomBytes_NeverThrow()
    {
        var random = new Random(1234);
        for (var i = 0; i < 2000; i++)
        {
            var data = new byte[random.Next(2, 24)];
            random.NextBytes(data);
            data[0] = 0x59;
            data[1] = (byte)random.Next(0, 0x60);
            var captured = data;
            var ex = Record.Exception(() =>
            {
                DtcReportParser.Parse(captured);
                Decode([0x19, captured[1], 0xFF, 0x12, 0x34, 0x56, 0x01], captured);
            });
            Assert.Null(ex);
        }
    }

    [Theory]
    [InlineData(0x013300, DtcFormat.Iso15031, "P0133-00")]
    [InlineData(0xC1001C, DtcFormat.Iso15031, "U0100-1C")]
    [InlineData(0x5234AB, DtcFormat.J2012Da04, "C1234-AB")]
    [InlineData(0xAABC10, DtcFormat.Iso15031, "B2ABC-10")]
    [InlineData(0x123456, DtcFormat.Iso14229, "0x123456")]
    [InlineData(0x123456, DtcFormat.Iso11992, "0x123456")]
    [InlineData(0x123456, DtcFormat.Unknown, "0x123456")]
    public void DtcNumbers_RenderPerFormat(int code, DtcFormat format, string expected) =>
        Assert.Equal(expected, DtcFormats.Render(code, format));

    [Fact]
    public void NoFormat_FallsBackToTheHexNumber() =>
        Assert.Equal("0x00ABCD", DtcFormats.Render(0xABCD, null));

    [Fact]
    public void J1939Format_SplitsSpnAndFmi()
    {
        // SPN 110 = 0x00006E, FMI 3 -> bytes 6E 00 03.
        Assert.Equal((110, 3), DtcFormats.J1939Parts(0x6E0003));
        Assert.Equal("SPN 110 FMI 3", DtcFormats.Render(0x6E0003, DtcFormat.J1939));
        // SPN 0x7FFFF (19 bits) FMI 31.
        Assert.Equal((0x7FFFF, 31), DtcFormats.J1939Parts(0xFFFFFF));
    }

    [Theory]
    [InlineData((byte)0x00, DtcFormat.Iso15031)]
    [InlineData((byte)0x01, DtcFormat.Iso14229)]
    [InlineData((byte)0x02, DtcFormat.J1939)]
    [InlineData((byte)0x03, DtcFormat.Iso11992)]
    [InlineData((byte)0x04, DtcFormat.J2012Da04)]
    [InlineData((byte)0x7E, DtcFormat.Unknown)]
    public void FormatIdentifiers_AreMapped(byte id, DtcFormat expected)
    {
        Assert.Equal(expected, DtcFormats.FromIdentifier(id));
        Assert.False(string.IsNullOrWhiteSpace(DtcFormats.Name(id)));
    }

    [Fact]
    public void StatusMask_NamesTheBits()
    {
        Assert.Equal("0x08 (confirmedDTC)", DtcStatusMask.Describe(0x08));
        Assert.Equal("0x00 (no bits)", DtcStatusMask.Describe(0x00));
        Assert.Equal("0x09 (testFailed, confirmedDTC)", DtcStatusMask.Describe(0x09));
        Assert.Equal(8, DtcStatusMask.SetBits(0xFF).Count);
    }

    [Theory]
    [InlineData(new byte[] { 0x19, 0x02, 0x08 }, "status mask 0x08 (confirmedDTC)")]
    [InlineData(new byte[] { 0x19, 0x04, 0x12, 0x34, 0x56, 0xFF }, "DTC 0x123456 · record 0xFF")]
    [InlineData(new byte[] { 0x19, 0x06, 0x12, 0x34, 0x56, 0x01 }, "DTC 0x123456 · record 0x01")]
    [InlineData(new byte[] { 0x19, 0x09, 0x12, 0x34, 0x56 }, "DTC 0x123456")]
    [InlineData(new byte[] { 0x19, 0x05, 0x01 }, "record 0x01")]
    [InlineData(new byte[] { 0x19, 0x07, 0x20, 0x08 }, "severity mask 0x20 · status mask 0x08 (confirmedDTC)")]
    public void RequestArguments_AreReadable(byte[] request, string expected)
    {
        var decoded = UdsServiceDecoder.Decode(Message(0x7E0, request), [], []);
        Assert.Contains(expected, decoded.RequestSummary);
    }

    [Fact]
    public void RequestArguments_OfOddLength_FallBackToRawHex()
    {
        var decoded = UdsServiceDecoder.Decode(Message(0x7E0, [0x19, 0x02, 0x08, 0x01]), [], []);
        Assert.Contains("mask/record 08 01", decoded.RequestSummary);
    }

    [Fact]
    public void NegativeResponse_StillReportsTheNrc()
    {
        var decoded = Decode([0x19, 0x02, 0x08], [0x7F, 0x19, 0x31]);
        Assert.Equal<byte?>(0x31, decoded.NegativeResponseCode);
        Assert.Empty(decoded.Dtcs);
    }
}
