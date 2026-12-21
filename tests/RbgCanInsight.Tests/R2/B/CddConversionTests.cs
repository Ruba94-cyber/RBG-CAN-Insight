using System.Buffers.Binary;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.R2.B;

/// <summary>R2-08: CDD physical conversion completeness (float, BCD, piecewise, tables, text ranges, arrays,
/// multi-record DTC data). Synthetic documents only.</summary>
public sealed class CddConversionTests
{
    private const string Ecu = "SYNTH_ECU";

    private static DidCatalog Catalog(Action<CddBuilder> configure)
    {
        var builder = new CddBuilder().Ecu(Ecu);
        configure(builder);
        return builder.Load();
    }

    private static DecodedUdsOperation Read(DidCatalog catalog, int did, params byte[] data)
    {
        var request = new IsoTpMessage(0, 0x7E0, false, 0, 0, [0], [0x22, (byte)(did >> 8), (byte)did], true, "");
        byte[] payload = [0x62, (byte)(did >> 8), (byte)did, .. data];
        var response = new IsoTpMessage(0, 0x7E8, false, 1, 1, [1], payload, true, "");
        return UdsServiceDecoder.Decode(request, [response], [catalog], Ecu);
    }

    private static byte[] Float32(float value, bool little = false)
    {
        var b = new byte[4];
        if (little) BinaryPrimitives.WriteSingleLittleEndian(b, value); else BinaryPrimitives.WriteSingleBigEndian(b, value);
        return b;
    }

    private static byte[] Float64(double value, bool little)
    {
        var b = new byte[8];
        if (little) BinaryPrimitives.WriteDoubleLittleEndian(b, value); else BinaryPrimitives.WriteDoubleBigEndian(b, value);
        return b;
    }

    private static DidParameter Single(DidCatalog c) => Assert.Single(c.Parameters);

    // ------------------------------------------------------------------ float

    [Fact]
    public void Float32_BigEndian_DecodesGoldenValue()
    {
        var catalog = Catalog(b => b.DidRecord(0xF200, "F",
            new CddField { Name = "V", Bits = 32, Encoding = "flt", Endian = "big" }));
        var field = Single(catalog).Fields[0];
        Assert.True(field.SupportsPhysicalConversion);
        Assert.Equal("A_FLOAT32", field.DataType);
        Assert.Equal(1.5, Read(catalog, 0xF200, Float32(1.5f)).Values[0].NumericValue);
        Assert.Equal(-2.25, Read(catalog, 0xF200, Float32(-2.25f)).Values[0].NumericValue);
    }

    [Fact]
    public void Float32_LittleEndian_AndDefaultBigEndian()
    {
        var little = Catalog(b => b.DidRecord(0xF201, "F",
            new CddField { Name = "V", Bits = 32, Encoding = "flt", Endian = "little" }));
        Assert.Equal(6.25, Read(little, 0xF201, Float32(6.25f, little: true)).Values[0].NumericValue);
        var undeclared = Catalog(b => b.DidRecord(0xF202, "F", new CddField { Name = "V", Bits = 32, Encoding = "flt" }));
        Assert.Equal(6.25, Read(undeclared, 0xF202, Float32(6.25f)).Values[0].NumericValue);
    }

    [Fact]
    public void Float64_BothByteOrders()
    {
        foreach (var little in new[] { false, true })
        {
            var catalog = Catalog(b => b.DidRecord(0xF203, "F",
                new CddField { Name = "V", Bits = 64, Encoding = "dbl", Endian = little ? "little" : "big" }));
            Assert.Equal("A_FLOAT64", Single(catalog).Fields[0].DataType);
            Assert.Equal(1234.5678, Read(catalog, 0xF203, Float64(1234.5678, little)).Values[0].NumericValue);
        }
    }

    [Fact]
    public void Float_WithLinearScaling_AppliesFactorAndOffset()
    {
        var catalog = Catalog(b => b.DidRecord(0xF204, "F",
            new CddField { Name = "V", Bits = 32, Encoding = "flt", Endian = "big", Factor = 2, Offset = 1, Unit = "V" }));
        Assert.Equal(21, Read(catalog, 0xF204, Float32(10f)).Values[0].NumericValue);
    }

    [Fact]
    public void Float_NaN_StaysRaw()
    {
        var catalog = Catalog(b => b.DidRecord(0xF205, "F",
            new CddField { Name = "V", Bits = 32, Encoding = "flt", Endian = "big" }));
        Assert.Null(Read(catalog, 0xF205, Float32(float.NaN)).Values[0].NumericValue);
    }

    [Fact]
    public void Float_WithUnsupportedWidth_StaysRawWithReason()
    {
        var catalog = Catalog(b => b.DidRecord(0xF206, "F",
            new CddField { Name = "V", Bits = 16, Encoding = "flt", Endian = "big" }));
        var did = Single(catalog);
        Assert.False(did.Fields[0].SupportsPhysicalConversion);
        Assert.Contains(did.EngineeringIssues, i => i.Contains("16 bit wide"));
        Assert.Null(Read(catalog, 0xF206, 0x3C, 0x00).Values[0].NumericValue);
    }

    // -------------------------------------------------------------------- BCD

    [Fact]
    public void Bcd8_DecodesGoldenValues()
    {
        var catalog = Catalog(b => b.DidRecord(0xF210, "B", new CddField { Name = "D", Bits = 8, Encoding = "bcd" }));
        Assert.Equal(42, Read(catalog, 0xF210, 0x42).Values[0].NumericValue);
        Assert.Equal(99, Read(catalog, 0xF210, 0x99).Values[0].NumericValue);
        Assert.Equal(0, Read(catalog, 0xF210, 0x00).Values[0].NumericValue);
    }

    [Fact]
    public void Bcd_InvalidNibble_StaysRaw()
    {
        var catalog = Catalog(b => b.DidRecord(0xF211, "B", new CddField { Name = "D", Bits = 8, Encoding = "bcd" }));
        foreach (byte raw in new byte[] { 0x4A, 0xA0, 0xFF })
        {
            var value = Read(catalog, 0xF211, raw).Values[0];
            Assert.Null(value.NumericValue);
        }
    }

    [Fact]
    public void Bcd_WithScaling()
    {
        var catalog = Catalog(b => b.DidRecord(0xF212, "B",
            new CddField { Name = "D", Bits = 8, Encoding = "bcd", Factor = 0.5, Offset = 1 }));
        Assert.Equal(22, Read(catalog, 0xF212, 0x42).Values[0].NumericValue);
    }

    [Fact]
    public void Bcd_WiderThanEightBits_IsConverted_AndHelperDecodes()
    {
        // R3-09: whole-nibble BCD up to 64 bit is converted by the field layer (previously raw only).
        var catalog = Catalog(b => b.DidRecord(0xF213, "B", new CddField { Name = "D", Bits = 32, Encoding = "bcd" }));
        var did = Single(catalog);
        Assert.True(did.Fields[0].SupportsPhysicalConversion);
        Assert.Equal(12345678, Read(catalog, 0xF213, 0x12, 0x34, 0x56, 0x78).Values[0].NumericValue);
        Assert.True(CddBcd.TryDecode([0x12, 0x34, 0x56, 0x78], out var value));
        Assert.Equal(12345678, value);
        Assert.False(CddBcd.TryDecode([0x12, 0x3C], out _));
        Assert.False(CddBcd.TryDecode([], out _));
    }

    // -------------------------------------------------------------- piecewise

    private static CddField Pw(params (double Lo, double Hi, double F, double O)[] segments) =>
        new() { Name = "P", Bits = 8, Segments = segments };

    [Fact]
    public void PiecewiseChain_ConvertsEachSegment()
    {
        var catalog = Catalog(b => b.DidRecord(0xF220, "P", Pw((0, 99, 1, 0), (100, 255, 2, -100))));
        Assert.True(Single(catalog).Fields[0].SupportsPhysicalConversion);
        Assert.Equal(50, Read(catalog, 0xF220, 50).Values[0].NumericValue);
        Assert.Equal(99, Read(catalog, 0xF220, 99).Values[0].NumericValue);
        Assert.Equal(100, Read(catalog, 0xF220, 100).Values[0].NumericValue);
        Assert.Equal(410, Read(catalog, 0xF220, 255).Values[0].NumericValue);
    }

    [Fact]
    public void PiecewiseChain_ValueOutsideEverySegment_IsFlagged()
    {
        var catalog = Catalog(b => b.DidRecord(0xF221, "P", Pw((0, 9, 1, 0), (20, 29, 1, 0))));
        Assert.Null(Read(catalog, 0xF221, 15).Values[0].NumericValue);
        Assert.Equal(25, Read(catalog, 0xF221, 25).Values[0].NumericValue);
    }

    [Fact]
    public void PiecewiseChain_Overlapping_StaysRaw()
    {
        var catalog = Catalog(b => b.DidRecord(0xF222, "P", Pw((0, 100, 1, 0), (100, 255, 2, 0))));
        var did = Single(catalog);
        Assert.False(did.Fields[0].SupportsPhysicalConversion);
        Assert.Contains(did.EngineeringIssues, i => i.Contains("overlap"));
    }

    [Fact]
    public void PiecewiseChain_WithoutRanges_StaysRaw()
    {
        var catalog = Catalog(b => b.DidRecord(0xF223, "P",
            new CddField { Name = "P", Bits = 8, Piecewise = true, Factor = 1 }));
        var did = Single(catalog);
        Assert.False(did.Fields[0].SupportsPhysicalConversion);
        Assert.Contains(did.EngineeringIssues, i => i.Contains("validity range"));
    }

    [Fact]
    public void InterpolationTable_InterpolatesAndDoesNotExtrapolate()
    {
        var catalog = Catalog(b => b.DidRecord(0xF224, "T", new CddField
        {
            Name = "T", Bits = 8, Points = [(0, 0), (100, 50), (200, 300)]
        }));
        Assert.Equal(25, Read(catalog, 0xF224, 50).Values[0].NumericValue);
        Assert.Equal(175, Read(catalog, 0xF224, 150).Values[0].NumericValue);
        Assert.Equal(300, Read(catalog, 0xF224, 200).Values[0].NumericValue);
        Assert.Null(Read(catalog, 0xF224, 250).Values[0].NumericValue);
    }

    [Fact]
    public void InterpolationTable_DuplicateX_StaysRaw()
    {
        var catalog = Catalog(b => b.DidRecord(0xF225, "T", new CddField { Name = "T", Bits = 8, Points = [(0, 0), (0, 5)] }));
        Assert.False(Single(catalog).Fields[0].SupportsPhysicalConversion);
    }

    [Fact]
    public void FloatWithPiecewiseChain_Converts()
    {
        var catalog = Catalog(b => b.DidRecord(0xF226, "P", new CddField
        {
            Name = "P", Bits = 32, Encoding = "flt", Endian = "big", Segments = [(0, 10, 10, 0), (10.5, 100, 1, 90)]
        }));
        Assert.Equal(15, Read(catalog, 0xF226, Float32(1.5f)).Values[0].NumericValue);
        Assert.Equal(100.5, Read(catalog, 0xF226, Float32(10.5f)).Values[0].NumericValue);
    }

    // -------------------------------------------------------- text and arrays

    [Fact]
    public void TextTable_WithRanges_MapsAnyValueInRange()
    {
        var catalog = Catalog(b => b.DidRecord(0xF230, "E", new CddField
        {
            Name = "E", Bits = 8, EnumRanges = [(0, 9, "Low"), (10, 19, "Mid"), (255, 255, "Invalid")]
        }));
        Assert.Equal("Low", Read(catalog, 0xF230, 3).Values[0].Physical);
        Assert.Equal("Mid", Read(catalog, 0xF230, 19).Values[0].Physical);
        Assert.Equal("Invalid", Read(catalog, 0xF230, 255).Values[0].Physical);
        Assert.Null(Read(catalog, 0xF230, 100).Values[0].NumericValue);
    }

    [Fact]
    public void NumericArray_ExpandsToOneFieldPerElement()
    {
        var catalog = Catalog(b => b.DidRecord(0xF231, "A",
            new CddField { Name = "Arr", Bits = 16, Count = 3, Endian = "big" }, new CddField { Name = "Tail", Bits = 8 }));
        var fields = Single(catalog).Fields;
        Assert.Equal(["Arr[0]", "Arr[1]", "Arr[2]", "Tail"], fields.Select(f => f.Name));
        Assert.Equal([0, 16, 32, 48], fields.Select(f => f.BitOffset));
        var values = Read(catalog, 0xF231, 0, 1, 0, 2, 1, 0, 9).Values;
        Assert.Equal([1d, 2d, 256d, 9d], values.Select(v => v.NumericValue!.Value));
    }

    [Fact]
    public void FloatArray_ExpandsAndDecodes()
    {
        var catalog = Catalog(b => b.DidRecord(0xF232, "A",
            new CddField { Name = "Arr", Bits = 32, Count = 2, Encoding = "flt", Endian = "big" }));
        var values = Read(catalog, 0xF232, [.. Float32(1f), .. Float32(2f)]).Values;
        Assert.Equal([1d, 2d], values.Select(v => v.NumericValue!.Value));
    }

    [Fact]
    public void StructArray_RepeatsMembersWithIndexedNames()
    {
        var catalog = Catalog(b => b.DidRecord(0xF233, "S", CddField.StructArray("Ch", 2,
            new CddField { Name = "Id", Bits = 8 }, new CddField { Name = "Val", Bits = 16, Endian = "big" })));
        var fields = Single(catalog).Fields;
        Assert.Equal(["Ch[0].Id", "Ch[0].Val", "Ch[1].Id", "Ch[1].Val"], fields.Select(f => f.Name));
        Assert.Equal([0, 8, 24, 32], fields.Select(f => f.BitOffset));
        Assert.Equal([1d, 0x0203, 4d, 0x0506], Read(catalog, 0xF233, 1, 2, 3, 4, 5, 6).Values.Select(v => v.NumericValue!.Value));
    }

    [Fact]
    public void StructArray_WithExplicitMemberPositions_IsNotRepeated()
    {
        var catalog = Catalog(b => b.DidRecord(0xF234, "S", CddField.StructArray("Ch", 2,
            new CddField { Name = "Id", Bits = 8, TemplateBitOffset = 24 })));
        var did = Single(catalog);
        Assert.Contains(did.EngineeringIssues, i => i.Contains("explicit positions"));
        Assert.Single(did.Fields);
    }

    [Fact]
    public void SignedAndUnsigned_AcrossWidths()
    {
        foreach (var bits in new[] { 8, 16, 24, 32, 48, 64 })
        {
            var catalog = Catalog(b => b.DidRecord(0xF235, "W",
                new CddField { Name = "S", Bits = bits, Signed = true, Endian = "big" }));
            var bytes = Enumerable.Repeat((byte)0xFF, bits / 8).ToArray();
            Assert.Equal(-1, Read(catalog, 0xF235, bytes).Values[0].NumericValue);
        }
    }

    [Fact]
    public void UnknownEncoding_StaysRaw()
    {
        var catalog = Catalog(b => b.DidRecord(0xF236, "U",
            new CddField { Name = "X", Bits = 8, Encoding = "zzz" }, new CddField { Name = "Y", Bits = 8 }));
        var fields = Single(catalog).Fields;
        Assert.False(fields[0].SupportsPhysicalConversion);
        Assert.Equal(8, fields[1].BitOffset);
        Assert.True(fields[1].SupportsPhysicalConversion);
    }

    // ------------------------------------------------------- multi-record DTC

    private static IReadOnlyList<(int? No, IReadOnlyList<CddField> Fields)> Recs(
        params (int? No, CddField[] Fields)[] records) =>
        records.Select(r => (r.No, (IReadOnlyList<CddField>)r.Fields)).ToArray();

    [Fact]
    public void Dtc_KeepsEveryRecordKeyedByNumber()
    {
        var catalog = Catalog(b => b.DtcWithRecordSets(0x123456, "DTC",
            snapshots: Recs((1, [new CddField { Name = "Speed", Bits = 8 }]),
                            (2, [new CddField { Name = "Temp", Bits = 16, Endian = "big" }])),
            extended: Recs((0x10, [new CddField { Name = "Count", Bits = 8 }]))));
        var dtc = Assert.Single(catalog.DtcDefinitions);
        Assert.Equal(3, dtc.Records.Count);
        Assert.Equal(["Speed"], dtc.FindRecord(DtcLayoutKind.Snapshot, 1)!.Fields.Select(f => f.Name));
        Assert.Equal(["Temp"], dtc.FindRecord(DtcLayoutKind.Snapshot, 2)!.Fields.Select(f => f.Name));
        Assert.Equal(["Count"], dtc.FindRecord(DtcLayoutKind.Extended, 0x10)!.Fields.Select(f => f.Name));
        Assert.True(dtc.FindRecord(DtcLayoutKind.Snapshot, 1)!.NumberDeclared);
        Assert.Null(dtc.FindRecord(DtcLayoutKind.Snapshot, 3));
        // The first record of each kind stays in the existing members.
        Assert.Equal(["Speed"], dtc.SnapshotFields.Select(f => f.Name));
        Assert.Equal(["Count"], dtc.ExtendedDataFields.Select(f => f.Name));
    }

    [Fact]
    public void Dtc_UnnumberedRecords_KeepOrdinalsAsPositionsNotRecordNumbers()
    {
        var catalog = Catalog(b => b.DtcWithRecordSets(0x123457, "DTC",
            snapshots: Recs((null, [new CddField { Name = "A", Bits = 8 }]), (null, [new CddField { Name = "B", Bits = 8 }]))));
        var dtc = Assert.Single(catalog.DtcDefinitions);
        Assert.All(dtc.Records, r => Assert.False(r.NumberDeclared));
        // R3-10: an ordinal is a position; it is never matched against a trace record number.
        Assert.Null(dtc.FindRecord(DtcLayoutKind.Snapshot, 1));
        Assert.Null(dtc.FindRecord(DtcLayoutKind.Snapshot, 2));
        Assert.Equal(["A"], dtc.Records[0].Fields.Select(f => f.Name));
        Assert.Equal(["B"], dtc.Records[1].Fields.Select(f => f.Name));
    }

    [Fact]
    public void Dtc_DuplicateRecordNumber_KeepsFirstAndReports()
    {
        var catalog = Catalog(b => b.DtcWithRecordSets(0x123458, "DTC",
            snapshots: Recs((1, [new CddField { Name = "A", Bits = 8 }]), (1, [new CddField { Name = "B", Bits = 8 }]))));
        var dtc = Assert.Single(catalog.DtcDefinitions);
        Assert.Single(dtc.Records);
        Assert.Contains(dtc.RecordIssues, i => i.Contains("Duplicate"));
    }

    [Fact]
    public void Dtc_RecordWithUnconvertedField_ReportsReason()
    {
        var catalog = Catalog(b => b.DtcWithRecordSets(0x123459, "DTC",
            snapshots: Recs((1, [new CddField { Name = "F", Bits = 16, Encoding = "flt" }]))));
        var dtc = Assert.Single(catalog.DtcDefinitions);
        Assert.Contains(dtc.RecordIssues, i => i.Contains("16 bit wide"));
    }

    // ------------------------------------------------------ cross-format parity

    [Fact]
    public void CddAndOdx_DecodeTheSameLogicalDid_Identically()
    {
        var cdd = Catalog(b => b.Did(0xF240, "Volt", bits: 16, unit: "V", factor: 0.5, offset: -10));
        var odx = new OdxBuilder().Ecu(Ecu).Did(0xF240, "Volt", "V", 0.5, -10, 16).ToCatalog();
        byte[] data = [0x01, 0x90];
        var c = Read(cdd, 0xF240, data).Values[0];
        var o = Read(odx, 0xF240, data).Values[0];
        Assert.Equal(190, c.NumericValue);
        Assert.Equal(c.NumericValue, o.NumericValue);
    }
}
