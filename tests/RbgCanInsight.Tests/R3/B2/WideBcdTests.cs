using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.R3.B2;

public sealed class WideBcdTests
{
    private const string Ecu = "SYNTH_ECU";

    private static DecodedUdsOperation Read(CddField field, params byte[] data)
    {
        var catalog = new CddBuilder().Ecu(Ecu).DidRecord(0xF300, "B", field).Load();
        var request = new IsoTpMessage(0, 0x7E0, false, 0, 0, [0], [0x22, 0xF3, 0x00], true, "");
        var response = new IsoTpMessage(0, 0x7E8, false, 1, 1, [1], [0x62, 0xF3, 0x00, .. data], true, "");
        return UdsServiceDecoder.Decode(request, [response], [catalog], Ecu);
    }

    private static CddField Bcd(int bits, string endian = "", double? factor = null, double offset = 0) =>
        new() { Name = "D", Bits = bits, Encoding = "bcd", Endian = endian, Factor = factor, Offset = offset };

    [Fact]
    public void TwelveBitFieldIsNotByteAlignedAndNeverGuessed()
    {
        Assert.Null(Read(Bcd(12), 0x12, 0x30).Values[0].NumericValue);
    }

    [Theory]
    [InlineData(16, new byte[] { 0x12, 0x34 }, 1234)]
    [InlineData(24, new byte[] { 0x01, 0x23, 0x45 }, 12345)]
    [InlineData(32, new byte[] { 0x99, 0x99, 0x99, 0x99 }, 99999999)]
    [InlineData(32, new byte[] { 0x00, 0x00, 0x00, 0x00 }, 0)]
    [InlineData(48, new byte[] { 0x01, 0x23, 0x45, 0x67, 0x89, 0x01 }, 12345678901)]
    [InlineData(56, new byte[] { 0x00, 0x12, 0x34, 0x56, 0x78, 0x90, 0x12 }, 123456789012)]
    public void BigEndianWideBcdIsConverted(int bits, byte[] data, double expected) =>
        Assert.Equal(expected, Read(Bcd(bits), data).Values[0].NumericValue);

    [Fact]
    public void LittleEndianReadsTheWordLowByteFirst()
    {
        // Bytes 34 12 as a little-endian word are 0x1234 -> BCD 1234.
        Assert.Equal(1234, Read(Bcd(16, "little"), 0x34, 0x12).Values[0].NumericValue);
        Assert.Equal(12345678, Read(Bcd(32, "little"), 0x78, 0x56, 0x34, 0x12).Values[0].NumericValue);
    }

    [Theory]
    [InlineData(new byte[] { 0x12, 0x3A })]
    [InlineData(new byte[] { 0xA2, 0x34 })]
    [InlineData(new byte[] { 0xFF, 0xFF })]
    public void InvalidNibbleStaysRaw(byte[] data)
    {
        var value = Read(Bcd(16), data).Values[0];
        Assert.Null(value.NumericValue);
        Assert.Contains("invalid BCD", value.Physical);
        Assert.Contains("nibble above 9", value.Meaning);
    }

    [Fact]
    public void ScalingIsAppliedToTheDecimalValue()
    {
        Assert.Equal(1234 * 0.1 + 5, Read(Bcd(16, factor: 0.1, offset: 5), 0x12, 0x34).Values[0].NumericValue!.Value, 9);
    }

    [Fact]
    public void SixtyFourBitValueAboveTwoToThe53StaysRaw()
    {
        var value = Read(Bcd(64), 0x99, 0x99, 0x99, 0x99, 0x99, 0x99, 0x99, 0x99).Values[0];
        Assert.Null(value.NumericValue);
        var small = Read(Bcd(64), 0, 0, 0, 0, 0x12, 0x34, 0x56, 0x78).Values[0];
        Assert.Equal(12345678, small.NumericValue);
    }

    [Fact]
    public void NonNibbleWidthAndOver64BitStayRawWithReason()
    {
        var catalog = new CddBuilder().Ecu(Ecu).DidRecord(0xF301, "B", Bcd(14)).DidRecord(0xF302, "C", Bcd(72)).Load();
        Assert.All(catalog.Parameters, p => Assert.False(p.Fields[0].SupportsPhysicalConversion));
        Assert.Contains(catalog.Parameters.Single(p => p.Did == 0xF302).EngineeringIssues, i => i.Contains("BCD field"));
    }

    [Fact]
    public void TruncatedDataNeverThrows()
    {
        for (var len = 0; len < 4; len++)
            _ = Read(Bcd(32), new byte[len]);
    }

    [Fact]
    public void FieldLayerAgreesWithTheHelperForRandomBcdWords()
    {
        var rng = new Random(12345);
        for (var i = 0; i < 200; i++)
        {
            var bytes = new byte[4];
            for (var j = 0; j < 4; j++) bytes[j] = (byte)((rng.Next(10) << 4) | rng.Next(10));
            Assert.True(CddBcd.TryDecode(bytes, out var expected));
            Assert.Equal(expected, Read(Bcd(32), bytes).Values[0].NumericValue);
        }
    }
}
