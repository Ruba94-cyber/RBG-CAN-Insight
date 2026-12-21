using RbgCanInsight.Diagnostics;
using Xunit;

namespace RbgCanInsight.Tests.R2.A2;

public sealed class WwhObdDecoderTests
{
    [Fact]
    public void F40CDecodesTwoByteEngineSpeed()
    {
        var r = WwhObdDecoder.DecodeDid(0xF40C, [0x1A, 0xF8])!;
        Assert.Equal(WwhDidKind.ObdPid, r.Kind);
        Assert.True(r.IsKnown);
        Assert.Equal("1726 rpm", r.Text);
        Assert.Equal(1726, r.Values[0].NumericValue);
        Assert.Contains("Engine speed", r.Name);
    }

    [Fact]
    public void F4PidTruncatedExtraAndUnknown()
    {
        var shortValue = WwhObdDecoder.DecodeDid(0xF40C, [0x1A])!;
        Assert.False(shortValue.IsKnown);
        Assert.Contains("Truncated", shortValue.Issue);
        var extra = WwhObdDecoder.DecodeDid(0xF40D, [0x32, 0x00])!;
        Assert.False(extra.IsKnown);
        Assert.Equal(50, extra.Values[0].NumericValue);
        Assert.Contains("beyond", extra.Issue);
        var unknown = WwhObdDecoder.DecodeDid(0xF4E0, [0x01, 0x02])!;
        Assert.False(unknown.IsKnown);
        Assert.Equal("Unknown PID: bytes kept raw.", unknown.Issue);
    }

    [Fact]
    public void F501TestResultRecordUsesLimits()
    {
        // TID 0x80, UASID 0x0B (0.001 V), value 1500, min 1000, max 2000
        var r = WwhObdDecoder.DecodeDid(0xF501, [0x80, 0x0B, 0x05, 0xDC, 0x03, 0xE8, 0x07, 0xD0])!;
        Assert.Equal(WwhDidKind.ObdTestResult, r.Kind);
        Assert.True(r.IsKnown);
        var t = Assert.Single(r.Values).Test!;
        Assert.Equal(1.5, t.Value!.Value, 6);
        Assert.StartsWith("pass", t.Verdict);
        Assert.Contains("O2 sensor monitor bank 1 sensor 1", r.Text);
        // two records, second out of limits
        var two = WwhObdDecoder.DecodeDid(0xF621, [0x80, 0x0B, 0x05, 0xDC, 0x03, 0xE8, 0x07, 0xD0,
            0x81, 0x0B, 0x00, 0x10, 0x03, 0xE8, 0x07, 0xD0])!;
        Assert.Equal(2, two.Values.Count);
        Assert.StartsWith("fail (below minimum)", two.Values[1].Test!.Verdict);
    }

    [Fact]
    public void TestResultWithTrailingBytesKeepsIssue()
    {
        var r = WwhObdDecoder.DecodeDid(0xF501, [0x80, 0x0B, 0x05])!;
        Assert.False(r.IsKnown);
        Assert.Empty(r.Values);
        Assert.Contains("trailing", r.Issue);
    }

    [Fact]
    public void F8InfoTypeDecodesVinAndCounts()
    {
        var vin = "TESTVIN0000000001"u8.ToArray();
        var r = WwhObdDecoder.DecodeDid(0xF802, vin)!;
        Assert.True(r.IsKnown);
        Assert.Equal("TESTVIN0000000001", r.Text);
        Assert.Equal(WwhDidKind.ObdInfoType, r.Kind);
        var unknown = WwhObdDecoder.DecodeDid(0xF8EE, [0x01])!;
        Assert.False(unknown.IsKnown);
    }

    [Fact]
    public void NonObdDidsAreNotClaimed()
    {
        Assert.Null(WwhObdDecoder.DecodeDid(0xF190, [0x41]));
        Assert.Null(WwhObdDecoder.DecodeDid(0xF900, [0x41]));
        Assert.True(WwhObdDecoder.IsWwhObdDid(0xF40C));
        Assert.False(WwhObdDecoder.IsWwhObdDid(0xF190));
    }

    [Fact]
    public void Report0x42RecordsWithSeverityAndFormatFour()
    {
        // 59 42 | group 0x33 | status avail 0xFF | severity avail 0xE0 | format 0x04 | sev 0x41 DTC 01 33 17 status 0x09
        byte[] response = [0x59, 0x42, 0x33, 0xFF, 0xE0, 0x04, 0x41, 0x01, 0x33, 0x17, 0x09,
            0x88, 0x01, 0x43, 0x00, 0x08];
        var report = DtcReportParser.Parse(response)!;
        Assert.True(report.IsClean);
        Assert.Equal((byte)0x33, report.FunctionalGroup);
        Assert.Equal(DtcFormat.J2012Da04, report.Format);
        Assert.Equal(2, report.Entries.Count);
        var text = WwhObdDecoder.DescribeEntry(report, report.Entries[0]);
        Assert.StartsWith("P0133-17 · checkAtNextHalt, class A", text);
        Assert.Contains("confirmedDTC", text);
        var second = WwhObdDecoder.DescribeEntry(report, report.Entries[1]);
        Assert.Contains("checkImmediately, class C", second);
        Assert.Empty(WwhObdDecoder.Validate(report, 0x33));
    }

    [Fact]
    public void WrongFunctionalGroupAndUnknownFormatAreReported()
    {
        byte[] response = [0x59, 0x42, 0x77, 0xFF, 0xE0, 0x7E, 0x40, 0x01, 0x33, 0x17, 0x09];
        var report = DtcReportParser.Parse(response)!;
        var issues = WwhObdDecoder.Validate(report, 0x33);
        Assert.Equal(3, issues.Count);
        Assert.Contains(issues, i => i.Contains("differs from the requested 0x33"));
        Assert.Contains(issues, i => i.Contains("unknown functional group 0x77"));
        Assert.Contains(issues, i => i.Contains("not defined"));
        // unknown format: raw hexadecimal, not P-code
        Assert.StartsWith("0x013317", WwhObdDecoder.DescribeEntry(report, report.Entries[0]));
    }

    [Fact]
    public void Report0x55And0x56CarryFunctionalGroup()
    {
        byte[] permanent = [0x59, 0x55, 0x33, 0xFF, 0x04, 0x01, 0x33, 0x17, 0x08];
        var p = DtcReportParser.Parse(permanent)!;
        Assert.Equal((byte)0x33, p.FunctionalGroup);
        Assert.Single(p.Entries);
        Assert.Null(DtcReportParser.Parse([0x59, 0x02, 0xFF, 0x01, 0x33, 0x17, 0x08])!.FunctionalGroup);
        Assert.Empty(WwhObdDecoder.Validate(DtcReportParser.Parse([0x59, 0x02, 0xFF])!, 0x33));
    }

    [Theory]
    [InlineData(0x33, "emissions-system group")]
    [InlineData(0xD0, "safety-system group")]
    [InlineData(0xFE, "VOBD system")]
    public void FunctionalGroupNames(int group, string name) =>
        Assert.Equal(name, WwhObdDecoder.FunctionalGroupName((byte)group));

    [Fact]
    public void SeverityBitsAreSplit()
    {
        Assert.Equal(("checkImmediately + maintenanceOnly", "B1 + B2"), WwhObdDecoder.DescribeSeverity(0xA6));
        Assert.Equal(("no severity", "no class"), WwhObdDecoder.DescribeSeverity(0x00));
    }
}
