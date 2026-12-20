using System.Text;
using RbgCanInsight.Diagnostics;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class StandardDidTableTests
{
    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    [Fact]
    public void Vin_DecodesAndIsSensitive()
    {
        var v = StandardDidTable.Decode(0xF190, Ascii("WXY12345678901234"))!;
        Assert.Equal("WXY12345678901234", v.Text);
        Assert.True(v.IsPlausible);
        Assert.False(v.IsPartial);
        Assert.True(v.IsSensitive);
        Assert.Equal("WXY**************", v.RedactedText);
        Assert.DoesNotContain("12345", v.RedactedText);
    }

    [Fact]
    public void Vin_PartialRead_IsFlaggedNotInvented()
    {
        var v = StandardDidTable.Decode(0xF190, Ascii("WXY123456"))!;
        Assert.True(v.IsPartial);
        Assert.Equal("WXY123456", v.Text);
        Assert.Contains("9 of 17", v.Note);
    }

    [Theory]
    [InlineData("WXY1234567890123I")]
    [InlineData("WXY1234567890123O")]
    [InlineData("wxy12345678901234")]
    public void Vin_WithForbiddenCharacters_IsImplausible(string vin)
    {
        var v = StandardDidTable.Decode(0xF190, Ascii(vin))!;
        Assert.False(v.IsPlausible);
        Assert.Equal(vin, v.Text);
    }

    [Fact]
    public void Vin_PaddedWithFf_IsTrimmedAndLongerThanDefinedIsNoted()
    {
        var bytes = Ascii("WXY12345678901234").Concat(new byte[] { 0xFF, 0xFF }).ToArray();
        var v = StandardDidTable.Decode(0xF190, bytes)!;
        Assert.Equal("WXY12345678901234", v.Text);
        Assert.Contains("beyond", v.Note);
    }

    [Fact]
    public void Ascii_TrailingNulAndSpacesAreTrimmed()
    {
        var v = StandardDidTable.Decode(0xF18C, [.. Ascii("SN0042"), 0x00, 0x00, 0x20])!;
        Assert.Equal("SN0042", v.Text);
        Assert.True(v.IsSensitive);
        Assert.Equal("******", v.RedactedText);
    }

    [Fact]
    public void Ascii_NonPrintableFallsBackToHex()
    {
        var v = StandardDidTable.Decode(0xF187, [0x01, 0x02, 0xAB])!;
        Assert.Equal("01 02 AB", v.Text);
        Assert.False(v.IsPlausible);
        Assert.Contains("hexadecimal", v.Note);
    }

    [Fact]
    public void EmptyData_IsHandled()
    {
        var v = StandardDidTable.Decode(0xF188, [])!;
        Assert.Equal("", v.Text);
        Assert.False(v.IsPlausible);
    }

    [Theory]
    [InlineData(new byte[] { 0x01 }, "defaultSession (0x01)")]
    [InlineData(new byte[] { 0x02 }, "programmingSession (0x02)")]
    [InlineData(new byte[] { 0x03 }, "extendedDiagnosticSession (0x03)")]
    [InlineData(new byte[] { 0x7F }, "session 0x7F")]
    public void ActiveSession_Decoded(byte[] data, string expected) =>
        Assert.Equal(expected, StandardDidTable.Decode(0xF186, data)!.Text);

    [Fact]
    public void ActiveSession_Empty_IsPartial()
    {
        var v = StandardDidTable.Decode(0xF186, [])!;
        Assert.True(v.IsPartial);
        Assert.False(v.IsPlausible);
    }

    [Theory]
    [InlineData(new byte[] { 0x24, 0x03, 0x17 }, "2024-03-17")]
    [InlineData(new byte[] { 0x20, 0x24, 0x12, 0x31 }, "2024-12-31")]
    public void BcdDates_Decoded(byte[] data, string expected)
    {
        var v = StandardDidTable.Decode(0xF199, data)!;
        Assert.Equal(expected, v.Text);
        Assert.True(v.IsPlausible);
    }

    [Theory]
    [InlineData(new byte[] { 0x24, 0x13, 0x01 })] // month 13
    [InlineData(new byte[] { 0x24, 0x00, 0x10 })] // month 0
    [InlineData(new byte[] { 0x24, 0x02, 0x32 })] // day 32
    [InlineData(new byte[] { 0x2A, 0x03, 0x17 })] // not BCD
    [InlineData(new byte[] { 0x24, 0x03 })]       // truncated
    [InlineData(new byte[] { 0x24 })]
    public void InvalidDates_StayHex(byte[] data)
    {
        var v = StandardDidTable.Decode(0xF18B, data)!;
        Assert.False(v.IsPlausible);
        Assert.Matches("^[0-9A-F ]+$", v.Text);
    }

    [Fact]
    public void BinaryIdentifiers_AreShownAsHex()
    {
        var v = StandardDidTable.Decode(0xF180, [0xDE, 0xAD, 0x01])!;
        Assert.Equal("DE AD 01", v.Text);
        Assert.Equal(StandardDidEncoding.Binary, v.Encoding);
    }

    [Fact]
    public void UnknownDid_ReturnsNull()
    {
        Assert.Null(StandardDidTable.Decode(0x1234, [1]));
        Assert.Null(StandardDidTable.NameOf(0x1234));
    }

    [Theory]
    [InlineData(0xF200, "PeriodicDataIdentifier 0x00")]
    [InlineData(0xF2FF, "PeriodicDataIdentifier 0xFF")]
    [InlineData(0xF300, "DynamicallyDefinedDataIdentifier 0xF300")]
    [InlineData(0xF40C, "ObdPid 0x0C")]
    [InlineData(0xF80A, "ObdInfoType 0x0A")]
    [InlineData(0xF601, "ObdMonitorId 0x01")]
    [InlineData(0xF190, "VehicleIdentificationNumber")]
    public void NameOf_CoversRanges(int did, string expected) => Assert.Equal(expected, StandardDidTable.NameOf(did));

    [Fact]
    public void RangePredicates_AreExclusive()
    {
        Assert.True(StandardDidTable.IsPeriodicDid(0xF2AB));
        Assert.False(StandardDidTable.IsPeriodicDid(0xF300));
        Assert.True(StandardDidTable.IsDynamicDid(0xF3FF));
        Assert.False(StandardDidTable.IsDynamicDid(0xF400));
        Assert.True(StandardDidTable.IsObdPidDid(0xF400));
    }

    [Fact]
    public void Table_IsInternallyConsistent()
    {
        Assert.All(StandardDidTable.All, i =>
        {
            Assert.InRange(i.Did, 0xF180, 0xF19F);
            Assert.False(string.IsNullOrWhiteSpace(i.Name));
        });
        Assert.Equal(StandardDidTable.All.Count, StandardDidTable.All.Select(i => i.Did).Distinct().Count());
        Assert.True(StandardDidTable.TryGet(StandardDidTable.Vin, out var vin));
        Assert.Equal(17, vin.FixedLength);
    }

    [Theory]
    [InlineData(0xFF00, "EraseMemory")]
    [InlineData(0xFF01, "CheckProgrammingDependencies")]
    [InlineData(0xFF02, "EraseMirrorMemoryDtcs")]
    [InlineData(0xE201, "ExecuteSpl")]
    [InlineData(0xE010, "ObdTest 0xE010")]
    [InlineData(0x0105, "TachographTest 0x0105")]
    public void StandardRoutines(int rid, string expected) => Assert.Equal(expected, StandardDidTable.RoutineName(rid));

    [Fact]
    public void ManufacturerRoutine_HasNoStandardName() => Assert.Null(StandardDidTable.RoutineName(0x0203 + 0x1000));

    [Theory]
    [InlineData("WXY12345678901234", true)]
    [InlineData("WXY1234567890123", false)]
    [InlineData("WXY123456789012345", false)]
    [InlineData("WXY1234567890123Q", false)]
    public void VinShape(string vin, bool expected) => Assert.Equal(expected, StandardDidTable.IsVinShape(vin));
}
