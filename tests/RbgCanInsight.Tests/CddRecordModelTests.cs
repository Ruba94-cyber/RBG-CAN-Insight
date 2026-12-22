using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>C1: full CDD model reader - structured DID records, template BITOFFSET resolution, bit fields,
/// endianness, scaling, enums, routine parameters, DTC records, sessions and security, tolerance.</summary>
public sealed class CddRecordModelTests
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

    private static CddField U(string name, int bits, string endian = "", double? factor = null, double offset = 0,
        string unit = "", int? at = null, bool signed = false) =>
        new() { Name = name, Bits = bits, Endian = endian, Factor = factor, Offset = offset, Unit = unit,
                TemplateBitOffset = at, Signed = signed };

    // ---------------------------------------------------------------- layout

    [Fact]
    public void SequentialRecord_GetsPackedOffsets()
    {
        var catalog = Catalog(b => b.DidRecord(0xF100, "Multi", U("A", 8), U("B", 16, "big"), U("C", 8)));
        var fields = Assert.Single(catalog.Parameters).Fields;
        Assert.Equal([0, 8, 24], fields.Select(f => f.BitOffset));
        Assert.Equal([8, 16, 8], fields.Select(f => f.BitLength));
        Assert.All(fields, f => Assert.True(f.SupportsPhysicalConversion));
    }

    [Fact]
    public void SequentialRecord_DecodesEveryField()
    {
        var catalog = Catalog(b => b.DidRecord(0xF100, "Multi", U("A", 8), U("B", 16, "big"), U("C", 16, "little")));
        var values = Read(catalog, 0xF100, 0x01, 0x12, 0x34, 0x12, 0x34).Values;
        Assert.Equal([1d, 0x1234, 0x3412], values.Select(v => v.NumericValue!.Value));
    }

    [Fact]
    public void TemplateBitOffset_IsConvertedUsingTheResponseHeader()
    {
        // PDU positions: SID (8) + DID (16) = 24-bit header; the field at PDU bit 32 is record byte 1.
        var catalog = Catalog(b => b.DidRecord(0xF101, "Positioned",
            U("First", 8, at: 24), U("Third", 8, at: 40)));
        var fields = Assert.Single(catalog.Parameters).Fields;
        Assert.Equal([0, 16], fields.Select(f => f.BitOffset));
        var values = Read(catalog, 0xF101, 0xAA, 0xBB, 0xCC).Values;
        Assert.Equal([(double)0xAA, (double)0xCC], values.Select(v => v.NumericValue!.Value));
    }

    [Fact]
    public void TemplateBitOffset_InsideHeader_StaysRawOnly()
    {
        var catalog = Catalog(b => b.DidRecord(0xF102, "BadPos", U("Hdr", 8, at: 8), U("Next", 8)));
        var did = Assert.Single(catalog.Parameters);
        Assert.Contains(did.EngineeringIssues, i => i.Contains("inside the 24-bit response header"));
        Assert.DoesNotContain(did.Fields, f => f.SupportsPhysicalConversion && f.BitOffset >= 0);
    }

    [Fact]
    public void TemplateBitOffset_ReanchorsAfterGap()
    {
        var catalog = Catalog(b => b.DidRecord(0xF103, "Gap",
            U("A", 8), CddField.Gap(16), U("D", 8)));
        Assert.Equal([0, 24], Assert.Single(catalog.Parameters).Fields.Select(f => f.BitOffset));
    }

    [Fact]
    public void Struct_MembersArePackedAndNamedWithParentPath()
    {
        var catalog = Catalog(b => b.DidRecord(0xF104, "Nested",
            U("Lead", 8), CddField.Struct("Inner", U("X", 8), U("Y", 8))));
        var fields = Assert.Single(catalog.Parameters).Fields;
        Assert.Equal(["Lead", "Inner.X", "Inner.Y"], fields.Select(f => f.Name));
        Assert.Equal([0, 8, 16], fields.Select(f => f.BitOffset));
    }

    [Fact]
    public void ModeratelyNestedStructs_AreLaidOut()
    {
        var field = U("Leaf", 8);
        for (var i = 0; i < 15; i++) field = CddField.Struct("S" + i, field, U("Pad" + i, 8));
        var catalog = Catalog(b => b.DidRecord(0xF105, "Deep", field));
        Assert.Equal(16, Assert.Single(catalog.Parameters).Fields.Count);
    }

    [Fact]
    public void ExcessiveNesting_IsRejectedExplicitlyNotSilently()
    {
        var field = U("Leaf", 8);
        for (var i = 0; i < 60; i++) field = CddField.Struct("S" + i, field);
        Assert.Throws<InvalidDataException>(() => Catalog(b => b.DidRecord(0xF106, "TooDeep", field)));
    }

    // ---------------------------------------------------------------- bit fields

    [Fact]
    public void BitFieldsInsideOneByte_DecodeWithExplicitByteOrder()
    {
        var catalog = Catalog(b => b.DidRecord(0xF110, "Bits",
            U("Hi", 4, "big"), U("Mid", 3, "big"), U("Lo", 1, "big")));
        var values = Read(catalog, 0xF110, 0b1010_0110).Values;
        Assert.Equal([10d, 3d, 0d], values.Select(v => v.NumericValue!.Value));
    }

    [Fact]
    public void BitFieldCrossingByteBoundary_BigEndian()
    {
        var catalog = Catalog(b => b.DidRecord(0xF111, "Cross", U("Pre", 4, "big"), U("Wide", 12, "big")));
        var values = Read(catalog, 0xF111, 0xAB, 0xCD).Values;
        Assert.Equal((double)0xBCD, values[1].NumericValue);
    }

    [Fact]
    public void BitFieldCrossingByteBoundary_LittleEndian()
    {
        var catalog = Catalog(b => b.DidRecord(0xF112, "CrossLe", U("Pre", 4, "little"), U("Wide", 12, "little")));
        var values = Read(catalog, 0xF112, 0xAB, 0xCD).Values;
        // little-endian bit numbering starts at the LSB: pre = low nibble of byte0, wide = rest.
        Assert.Equal((double)0xCDA, values[1].NumericValue);
    }

    [Fact]
    public void UnalignedFieldWithoutByteOrder_IsRawOnly()
    {
        var catalog = Catalog(b => b.DidRecord(0xF113, "NoOrder", U("Pre", 4), U("Wide", 12)));
        var fields = Assert.Single(catalog.Parameters).Fields;
        Assert.All(fields.Where(f => f.BitLength != 8), f => Assert.False(f.SupportsPhysicalConversion));
        Assert.Contains("Byte order is not declared", fields[1].Description);
    }

    // ---------------------------------------------------------------- endianness / scaling / sign

    [Fact]
    public void ByteAlignedFieldWithoutByteOrder_DefaultsToBigEndian()
    {
        var catalog = Catalog(b => b.DidRecord(0xF120, "Def", U("V", 16), U("Pad", 8)));
        var field = Assert.Single(catalog.Parameters).Fields[0];
        Assert.Equal("BIG_ENDIAN", field.ByteOrder);
        Assert.Equal((double)0x0102, Read(catalog, 0xF120, 0x01, 0x02, 0x00).Values[0].NumericValue);
    }

    [Fact]
    public void LittleEndianMultiByte_Decodes()
    {
        var catalog = Catalog(b => b.DidRecord(0xF121, "Le", U("V", 32, "little"), U("Pad", 8)));
        Assert.Equal((double)0x04030201, Read(catalog, 0xF121, 1, 2, 3, 4, 0).Values[0].NumericValue);
    }

    [Fact]
    public void LinearScalingUnitAndOffset_AreApplied()
    {
        var catalog = Catalog(b => b.DidRecord(0xF122, "Temp", U("T", 8, factor: 0.5, offset: -40, unit: "degC"), U("Pad", 8)));
        var field = Assert.Single(catalog.Parameters).Fields[0];
        Assert.Equal("degC", field.Unit);
        Assert.Equal(0.5, field.Factor);
        Assert.Equal(-40d, field.Offset);
        Assert.Equal(60d, Read(catalog, 0xF122, 200, 0).Values[0].NumericValue);
    }

    [Fact]
    public void SignedField_IsSignExtended()
    {
        var catalog = Catalog(b => b.DidRecord(0xF123, "Sgn", U("S", 8, signed: true), U("W", 16, "big", signed: true)));
        var values = Read(catalog, 0xF123, 0xFF, 0xFF, 0x00).Values;
        Assert.Equal([-1d, -256d], values.Select(v => v.NumericValue!.Value));
    }

    [Fact]
    public void PiecewiseConversion_KeepsOffsetButNeverConverts()
    {
        var catalog = Catalog(b => b.DidRecord(0xF124, "Pw",
            new CddField { Name = "P", Bits = 8, Piecewise = true, Factor = 1 }, U("Next", 8)));
        var fields = Assert.Single(catalog.Parameters).Fields;
        Assert.False(fields[0].SupportsPhysicalConversion);
        Assert.Equal(0, fields[0].BitOffset);
        Assert.Equal(8, fields[1].BitOffset);
        Assert.True(fields[1].SupportsPhysicalConversion);
    }

    [Fact]
    public void FloatAndBcdEncodings_KeepOffsetsAndAreConvertedByTheConversionLayer()
    {
        // R2-08: float (32/64 bit) and 4/8-bit BCD are converted now; see R2/B/CddConversionTests.
        var catalog = Catalog(b => b.DidRecord(0xF125, "Enc",
            new CddField { Name = "F", Bits = 32, Encoding = "flt", Endian = "big" },
            new CddField { Name = "D", Bits = 8, Encoding = "bcd" }));
        var fields = Assert.Single(catalog.Parameters).Fields;
        Assert.All(fields, f => Assert.True(f.SupportsPhysicalConversion));
        Assert.Equal([0, 32], fields.Select(f => f.BitOffset));
    }

    [Fact]
    public void AsciiField_DecodesText()
    {
        var catalog = Catalog(b => b.DidRecord(0xF126, "Txt",
            new CddField { Name = "Tag", Bits = 24, Encoding = "asc", Endian = "big" }));
        Assert.Equal("ABC", Read(catalog, 0xF126, 0x41, 0x42, 0x43).Values[0].Physical);
    }

    // ---------------------------------------------------------------- enums

    [Fact]
    public void EnumeratedField_CarriesValueTexts()
    {
        var catalog = Catalog(b => b.DidRecord(0xF130, "State",
            new CddField { Name = "Mode", Bits = 8, Enum = [(0, "Off"), (1, "On"), (2, "Error")] }, U("X", 8)));
        var mode = Assert.Single(catalog.Parameters).Fields[0];
        Assert.Equal(["Off", "On", "Error"], mode.EnumValues.Select(e => e.Text));
        Assert.Equal([0L, 1L, 2L], mode.EnumValues.Select(e => e.Value));
    }

    [Fact]
    public void LoneEnumeratedDid_GetsAFieldWithValues()
    {
        var catalog = Catalog(b => b.DidRecord(0xF131, "Lone",
            new CddField { Name = "Mode", Bits = 8, Enum = [(5, "Five")] }));
        var field = Assert.Single(Assert.Single(catalog.Parameters).Fields);
        Assert.Equal("Five", Assert.Single(field.EnumValues).Text);
    }

    [Fact]
    public void LonePlainScalar_AlsoGetsAVerifiedField_AndKeepsTheWholeDidScalar()
    {
        var catalog = Catalog(b => b.Did(0xF132, "Plain", 16, "V", 0.1));
        var did = Assert.Single(catalog.Parameters);
        Assert.Equal(16, did.BitLength);
        Assert.Equal(0.1, did.Factor);
        var field = Assert.Single(did.Fields);
        Assert.Equal(0, field.BitOffset);
        Assert.Equal(0.1, field.Factor);
        Assert.True(field.SupportsPhysicalConversion);
    }

    // ---------------------------------------------------------------- unresolved / negative

    [Fact]
    public void UnresolvedDatatype_MakesFollowingLayoutRawOnly()
    {
        var catalog = Catalog(b => b.DidRecord(0xF140, "Broken",
            U("Good", 8), new CddField { Name = "Lost", Bits = 8, UnresolvedType = true }, U("After", 8)));
        var did = Assert.Single(catalog.Parameters);
        var fields = did.Fields;
        Assert.Equal(2, fields.Count); // Lost cannot be sized and is not invented
        Assert.Equal(0, fields[0].BitOffset);
        Assert.Equal(-1, fields[1].BitOffset);
        Assert.False(fields[1].SupportsPhysicalConversion);
        Assert.Contains(did.EngineeringIssues, i => i.Contains("missing or ambiguous"));
    }

    [Fact]
    public void ExplicitPositionRestoresLayoutAfterUnknownRegion()
    {
        var catalog = Catalog(b => b.DidRecord(0xF141, "Recover",
            new CddField { Name = "Lost", Bits = 8, UnresolvedType = true }, U("Anchored", 8, at: 48)));
        var field = Assert.Single(Assert.Single(catalog.Parameters).Fields);
        Assert.Equal(24, field.BitOffset);
        Assert.True(field.SupportsPhysicalConversion);
    }

    [Fact]
    public void ShortPayload_DoesNotThrowAndDoesNotInventValues()
    {
        var catalog = Catalog(b => b.DidRecord(0xF142, "Short", U("A", 8), U("B", 16, "big")));
        var op = Read(catalog, 0xF142, 0x01);
        Assert.NotNull(op);
        Assert.DoesNotContain(op.Values, v => v.NumericValue == 0x0001);
    }

    [Fact]
    public void LargeStructuredRecord_StaysFastAndExact()
    {
        var fields = Enumerable.Range(0, 400).Select(i => U("F" + i, 8)).ToArray();
        var catalog = Catalog(b => b.DidRecord(0xF143, "Big", fields));
        var layout = Assert.Single(catalog.Parameters).Fields;
        Assert.Equal(400, layout.Count);
        Assert.Equal(399 * 8, layout[^1].BitOffset);
    }

    // ---------------------------------------------------------------- routines

    [Fact]
    public void Routine_CarriesInputAndOutputParameters()
    {
        var catalog = Catalog(b => b.RoutineWithParams(0x0301, "Calibrate",
            [U("Target", 16, "big"), U("Mode", 8)],
            [U("Result", 8), U("Progress", 8, factor: 0.5, unit: "%")]));
        var routine = Assert.Single(catalog.RoutineDefinitions);
        Assert.Equal(0x0301, routine.Identifier);
        Assert.Equal(["Target", "Mode"], routine.InputFields.Select(f => f.Name));
        Assert.Equal([0, 16], routine.InputFields.Select(f => f.BitOffset));
        Assert.Equal(["Result", "Progress"], routine.OutputFields.Select(f => f.Name));
        Assert.Equal("%", routine.OutputFields[1].Unit);
    }

    [Fact]
    public void Routine_TemplatePositionUsesThe32BitRoutineHeader()
    {
        var catalog = Catalog(b => b.RoutineWithParams(0x0302, "Pos", [], [U("R", 8, at: 40)]));
        Assert.Equal(8, Assert.Single(Assert.Single(catalog.RoutineDefinitions).OutputFields).BitOffset);
    }

    [Fact]
    public void RoutineWithoutDirectionalContainers_KeepsNoParameters()
    {
        var catalog = Catalog(b => b.Routine(0x0303, "Plain"));
        var routine = Assert.Single(catalog.RoutineDefinitions);
        Assert.Empty(routine.InputFields);
        Assert.Empty(routine.OutputFields);
    }

    // ---------------------------------------------------------------- DTCs

    [Fact]
    public void Dtc_SnapshotAndExtendedRecordsAreLaidOut()
    {
        var catalog = Catalog(b => b.DtcWithRecords(0x123456, "P_TEST", "Test fault",
            snapshot: [U("Speed", 16, "big", 0.01, unit: "km/h"), U("Temp", 8)],
            extended: [U("Occurrences", 8)], severity: "Warning", statusMask: 0xFF));
        var dtc = Assert.Single(catalog.DtcDefinitions);
        Assert.Equal(0x123456, dtc.Code);
        Assert.Equal(["Speed", "Temp"], dtc.SnapshotFields.Select(f => f.Name));
        Assert.Equal([0, 16], dtc.SnapshotFields.Select(f => f.BitOffset));
        Assert.Equal("km/h", dtc.SnapshotFields[0].Unit);
        Assert.Equal("Occurrences", Assert.Single(dtc.ExtendedDataFields).Name);
        Assert.Equal("Warning", dtc.Severity);
        Assert.Equal(0xFF, dtc.StatusMask);
    }

    [Fact]
    public void Dtc_WithoutRecords_HasNoFieldsAndNoMask()
    {
        var catalog = Catalog(b => b.Dtc(0x010203, "P_PLAIN", "Plain"));
        var dtc = Assert.Single(catalog.DtcDefinitions);
        Assert.Empty(dtc.SnapshotFields);
        Assert.Empty(dtc.ExtendedDataFields);
        Assert.Equal("", dtc.Severity);
        Assert.Null(dtc.StatusMask);
    }

    [Fact]
    public void Dtc_OutOfRangeStatusMask_IsIgnored()
    {
        var catalog = Catalog(b => b.DtcWithRecords(0x010204, "P_MASK", statusMask: 0x1FF));
        Assert.Null(Assert.Single(catalog.DtcDefinitions).StatusMask);
    }

    // ---------------------------------------------------------------- sessions / security

    [Fact]
    public void Sessions_AreDerivedFromTheSessionControlServices()
    {
        var catalog = Catalog(b => b.Service("Default", 0x10, 0x01).Service("Extended", 0x10, 0x03).Service("Default", 0x10, 0x01));
        Assert.Equal([0x01, 0x03], catalog.SessionDefinitions.Select(s => (int)s.Id));
        Assert.Equal("Extended", catalog.SessionDefinitions[1].Name);
    }

    [Fact]
    public void SecurityLevels_PairSeedAndKeySubFunctions()
    {
        var catalog = Catalog(b => b.Service("Seed1", 0x27, 0x01).Service("Key1", 0x27, 0x02)
            .Service("Seed3", 0x27, 0x03));
        Assert.Equal(2, catalog.SecurityLevelDefinitions.Count);
        var level1 = catalog.SecurityLevelDefinitions[0];
        Assert.Equal(1, level1.Level);
        Assert.Equal((byte)0x02, level1.SendKeySubFunction);
        Assert.Equal(2, catalog.SecurityLevelDefinitions[1].Level);
        Assert.Null(catalog.SecurityLevelDefinitions[1].SendKeySubFunction);
    }

    [Fact]
    public void NoSessionServices_MeansNoSessionDefinitions()
    {
        var catalog = Catalog(b => b.Did(0xF001, "X"));
        Assert.Empty(catalog.SessionDefinitions);
        Assert.Empty(catalog.SecurityLevelDefinitions);
    }

    // ---------------------------------------------------------------- tolerance

    [Fact]
    public void UnknownElementsInsideContainers_AreIgnored()
    {
        var xml = new CddBuilder().Ecu(Ecu).DidRecord(0xF150, "Tol", U("A", 8)).Build()
            .Replace("<SIMPLECOMPCONT>", "<SIMPLECOMPCONT><VENDOREXT foo=\"bar\"><X/></VENDOREXT>");
        var catalog = LoadXml(xml);
        Assert.Single(Assert.Single(catalog.Parameters).Fields);
    }

    [Fact]
    public void UnknownTopLevelElements_AreTolerated()
    {
        var catalog = Catalog(b => b.RawXml("<FUTUREFEATURE id=\"_ff\"><A/><B v=\"1\"/></FUTUREFEATURE>")
            .DidRecord(0xF151, "Ok", U("A", 8)));
        Assert.Single(catalog.Parameters);
    }

    [Fact]
    public void TruncatedDocument_ThrowsXmlExceptionNotAnythingElse()
    {
        var xml = new CddBuilder().DidRecord(0xF152, "T", U("A", 8)).Build();
        var cut = xml[..(xml.Length / 2)];
        Assert.ThrowsAny<System.Xml.XmlException>(() => LoadXml(cut));
    }

    [Fact]
    public void RecordWithNonNumericTemplatePosition_StaysRaw()
    {
        var xml = new CddBuilder().Ecu(Ecu).DidRecord(0xF153, "Pos", U("A", 8, at: 24), U("B", 8)).Build()
            .Replace("bitoffset=\"24\"", "bitoffset=\"abc\"");
        var did = Assert.Single(LoadXml(xml).Parameters);
        Assert.Contains(did.EngineeringIssues, i => i.Contains("not a valid bit offset"));
        Assert.Equal(-1, did.Fields[0].BitOffset);
    }

    [Fact]
    public void MissingNames_DoNotBreakTheReader()
    {
        var xml = new CddBuilder().Ecu(Ecu).DidRecord(0xF154, "N", U("A", 8), U("B", 8)).Build()
            .Replace("<QUAL>A</QUAL>", "");
        var field = Assert.Single(LoadXml(xml).Parameters).Fields[0];
        Assert.Equal("Unnamed", field.Name);
    }

    [Fact]
    public void Catalog_Fingerprint_IsDeterministic()
    {
        string Make() => new CddBuilder().Ecu(Ecu).DidRecord(0xF160, "D", U("A", 8), U("B", 12, "big"))
            .RoutineWithParams(0x0401, "R", [U("I", 8)], [U("O", 8)]).Build();
        Assert.Equal(Make(), Make());
    }

    [Fact]
    public void LargeCatalog_Of2000Dids_LoadsQuickly()
    {
        var builder = new CddBuilder().Ecu(Ecu);
        for (var i = 0; i < 2000; i++)
            builder.DidRecord(0x1000 + i, "D" + i, U("A", 8), U("B", 16, "big", 0.1), U("C", 8));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var catalog = builder.Load();
        watch.Stop();
        Assert.Equal(2000, catalog.Parameters.Count);
        Assert.All(catalog.Parameters, p => Assert.Equal(3, p.Fields.Count));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"took {watch.Elapsed}");
    }

    private static DidCatalog LoadXml(string xml)
    {
        var path = Path.Combine(Path.GetTempPath(), "rbg-cdd-model-" + Guid.NewGuid().ToString("N") + ".cdd");
        File.WriteAllText(path, xml);
        try { return DidCatalog.Load(path); }
        finally { File.Delete(path); }
    }
}

/// <summary>Cross-format equivalence: the same logical record described in CDD and ODX decodes identically.</summary>
public sealed class CddOdxEquivalenceTests
{
    private const string Ecu = "SYNTH_ECU";

    private static IReadOnlyList<(string Name, double? Value)> Decode(DidCatalog catalog, int did, byte[] data)
    {
        var request = new IsoTpMessage(0, 0x7E0, false, 0, 0, [0], [0x22, (byte)(did >> 8), (byte)did], true, "");
        byte[] payload = [0x62, (byte)(did >> 8), (byte)did, .. data];
        var response = new IsoTpMessage(0, 0x7E8, false, 1, 1, [1], payload, true, "");
        return UdsServiceDecoder.Decode(request, [response], [catalog], Ecu).Values
            .Select(v => (v.Name, v.NumericValue)).ToArray();
    }

    [Theory]
    [InlineData(8, 1.0, 0.0, 0x5A)]
    [InlineData(16, 0.25, 0.0, 0x1F40)]
    [InlineData(16, 0.1, -40.0, 0x0190)]
    public void ScaledScalarDid_DecodesTheSameFromCddAndOdx(int bits, double factor, double offset, int raw)
    {
        var cdd = new CddBuilder().Ecu(Ecu).Did(0xF200, "Val", bits, "u", factor, offset).Load();
        var odxPath = Path.Combine(Path.GetTempPath(), "rbg-equiv-" + Guid.NewGuid().ToString("N") + ".odx-d");
        try
        {
            new OdxBuilder().Ecu(Ecu).Did(0xF200, "Val", "u", factor, offset, bits).WriteTo(odxPath);
            var odx = DidCatalog.Load(odxPath);
            byte[] data = bits == 8 ? [(byte)raw] : [(byte)(raw >> 8), (byte)raw];
            var fromCdd = Decode(cdd, 0xF200, data);
            var fromOdx = Decode(odx, 0xF200, data);
            Assert.Equal(raw * factor + offset, fromOdx.Single().Value!.Value, 6);
            Assert.Equal(fromOdx.Select(v => v.Value), fromCdd.Select(v => v.Value));
        }
        finally { File.Delete(odxPath); }
    }
}
