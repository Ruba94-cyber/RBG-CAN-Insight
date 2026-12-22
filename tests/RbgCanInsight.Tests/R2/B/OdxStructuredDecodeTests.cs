using RbgCanInsight.DiagData;
using Xunit;

namespace RbgCanInsight.Tests.R2.B;

/// <summary>R2-09: ODX structured fields (STRUCTURE, STATIC-FIELD, DYNAMIC-LENGTH-FIELD, END-OF-PDU-FIELD, MUX, TABLE,
/// LEADING / PARAM / MIN-MAX length types). Synthetic ODX only.</summary>
public sealed class OdxStructuredDecodeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odx-r2b-" + Guid.NewGuid().ToString("N"));

    public OdxStructuredDecodeTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private const string Xsi = "xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"";

    private static string Dop(string id, int bits, string baseType = "A_UINT32", string compu = "IDENTICAL", string order = "") =>
        $"<DATA-OBJECT-PROP ID=\"{id}\"><SHORT-NAME>{id}</SHORT-NAME><COMPU-METHOD><CATEGORY>{compu}</CATEGORY></COMPU-METHOD>" +
        $"<DIAG-CODED-TYPE BASE-DATA-TYPE=\"{baseType}\" xsi:type=\"STANDARD-LENGTH-TYPE\"><BIT-LENGTH>{bits}</BIT-LENGTH>{order}</DIAG-CODED-TYPE></DATA-OBJECT-PROP>";

    private static string P(string name, string dop, int? pos = null, int? bit = null, string type = "VALUE", string extra = "") =>
        $"<PARAM xsi:type=\"{type}\" SEMANTIC=\"DATA\"{(extra.Length > 0 ? " " + extra : "")}><SHORT-NAME>{name}</SHORT-NAME>" +
        (pos is { } p ? $"<BYTE-POSITION>{p}</BYTE-POSITION>" : "") + (bit is { } b ? $"<BIT-POSITION>{b}</BIT-POSITION>" : "") +
        $"<DOP-REF ID-REF=\"{dop}\"/></PARAM>";

    private static string Struct(string id, string size, params string[] ps) =>
        $"<STRUCTURE ID=\"{id}\"><SHORT-NAME>{id}</SHORT-NAME>{(size.Length > 0 ? $"<BYTE-SIZE>{size}</BYTE-SIZE>" : "")}<PARAMS>{string.Concat(ps)}</PARAMS></STRUCTURE>";

    private const string HeaderParams =
        "<PARAM xsi:type=\"CODED-CONST\" SEMANTIC=\"SERVICE-ID\"><SHORT-NAME>SID</SHORT-NAME><BYTE-POSITION>0</BYTE-POSITION><CODED-VALUE>98</CODED-VALUE>" +
        "<DIAG-CODED-TYPE BASE-DATA-TYPE=\"A_UINT32\" xsi:type=\"STANDARD-LENGTH-TYPE\"><BIT-LENGTH>8</BIT-LENGTH></DIAG-CODED-TYPE></PARAM>" +
        "<PARAM xsi:type=\"CODED-CONST\" SEMANTIC=\"ID\"><SHORT-NAME>DID</SHORT-NAME><BYTE-POSITION>1</BYTE-POSITION><CODED-VALUE>61697</CODED-VALUE>" +
        "<DIAG-CODED-TYPE BASE-DATA-TYPE=\"A_UINT32\" xsi:type=\"STANDARD-LENGTH-TYPE\"><BIT-LENGTH>16</BIT-LENGTH></DIAG-CODED-TYPE></PARAM>";

    private OdxDynamicLayout? Layout(string dataParams, string definitions, int did = 0xF101)
    {
        var xml = $"<?xml version=\"1.0\" encoding=\"utf-8\"?><ODX MODEL-VERSION=\"2.2.0\" {Xsi}>" +
            "<REQUEST ID=\"REQ\"><PARAM SEMANTIC=\"SERVICE-ID\"><CODED-VALUE>34</CODED-VALUE><DIAG-CODED-TYPE><BIT-LENGTH>8</BIT-LENGTH></DIAG-CODED-TYPE></PARAM>" +
            $"<PARAM SEMANTIC=\"ID\"><CODED-VALUE>{did}</CODED-VALUE><DIAG-CODED-TYPE><BIT-LENGTH>16</BIT-LENGTH></DIAG-CODED-TYPE></PARAM></REQUEST>" +
            $"<POS-RESPONSE ID=\"RESP\"><PARAMS>{HeaderParams}{dataParams}</PARAMS></POS-RESPONSE>{definitions}" +
            "<DIAG-SERVICE><SHORT-NAME>Read_Block</SHORT-NAME><REQUEST-REF ID-REF=\"REQ\"/><POS-RESPONSE-REF ID-REF=\"RESP\"/></DIAG-SERVICE></ODX>";
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".odx");
        File.WriteAllText(path, xml);
        var catalog = DidCatalog.Load(path);
        return catalog.Parameters.SingleOrDefault(d => d.Did == did)?.DynamicLayout;
    }

    private static string Numbers(OdxStructuredResult r) =>
        string.Join(",", r.Values.Select(v => v.Numeric?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? v.Physical));

    private static string Names(OdxStructuredResult r) => string.Join(",", r.Values.Select(v => v.Path));

    // ------------------------------------------------------------------ STRUCTURE

    [Fact]
    public void Structure_DecodesNestedMembersWithRelativePositions()
    {
        var layout = Layout(P("Blk", "S1", 3),
            Struct("S1", "", P("A", "U8", 0), P("B", "U16", 1)) + Dop("U8", 8) + Dop("U16", 16))!;
        Assert.Contains("STRUCTURE", layout.Constructs);
        var r = OdxStructuredDecoder.Decode(layout, [0x07, 0x01, 0x02]);
        Assert.Equal("7,258", Numbers(r));
        Assert.Equal("Blk.A,Blk.B", Names(r));
        Assert.Equal([0, 8], r.Values.Select(v => v.BitOffset));
        Assert.True(r.IsComplete);
    }

    [Fact]
    public void Structure_BitPositionsInsideOneByte()
    {
        var layout = Layout(P("Blk", "S1", 3),
            Struct("S1", "", P("Lo", "N4", 0, 0), P("Hi", "N4", 0, 4)) + Dop("N4", 4))!;
        var r = OdxStructuredDecoder.Decode(layout, [0xA5]);
        Assert.Equal("5,10", Numbers(r));
    }

    [Fact]
    public void PlainScalarResponse_HasNoDynamicLayout()
    {
        Assert.Null(Layout(P("V", "U8", 3), Dop("U8", 8)));
    }

    // ----------------------------------------------------------------- STATIC-FIELD

    private const string StaticDefs =
        "<STATIC-FIELD ID=\"SF\"><SHORT-NAME>SF</SHORT-NAME><BASIC-STRUCTURE-REF ID-REF=\"Item\"/><FIXED-NUMBER-OF-ITEMS>3</FIXED-NUMBER-OF-ITEMS><ITEM-BYTE-SIZE>3</ITEM-BYTE-SIZE></STATIC-FIELD>";

    [Fact]
    public void StaticField_RepeatsTheItemStructure()
    {
        var layout = Layout(P("Rows", "SF", 3),
            StaticDefs + Struct("Item", "3", P("Id", "U8", 0), P("Val", "U16", 1)) + Dop("U8", 8) + Dop("U16", 16))!;
        Assert.Contains("STATIC-FIELD", layout.Constructs);
        var r = OdxStructuredDecoder.Decode(layout, [1, 0, 10, 2, 0, 20, 3, 0, 30]);
        Assert.Equal("1,10,2,20,3,30", Numbers(r));
        Assert.Equal("Rows[0].Id,Rows[0].Val,Rows[1].Id,Rows[1].Val,Rows[2].Id,Rows[2].Val", Names(r));
        Assert.True(r.IsComplete);
    }

    [Fact]
    public void StaticField_PduTooShort_KeepsCompleteItemsAndReports()
    {
        var layout = Layout(P("Rows", "SF", 3),
            StaticDefs + Struct("Item", "3", P("Id", "U8", 0), P("Val", "U16", 1)) + Dop("U8", 8) + Dop("U16", 16))!;
        var r = OdxStructuredDecoder.Decode(layout, [1, 0, 10, 2, 0]);
        Assert.Equal("1,10", Numbers(r));
        Assert.False(r.IsComplete);
        Assert.Contains(r.Issues, i => i.Contains("too short"));
    }

    [Fact]
    public void StaticField_HugeCount_IsCapped()
    {
        var defs = StaticDefs.Replace(">3</FIXED-NUMBER-OF-ITEMS>", ">100000</FIXED-NUMBER-OF-ITEMS>").Replace("<ITEM-BYTE-SIZE>3", "<ITEM-BYTE-SIZE>0");
        var layout = Layout(P("Rows", "SF", 3), defs + Struct("Item", "", P("Id", "U8", 0)) + Dop("U8", 8))!;
        var r = OdxStructuredDecoder.Decode(layout, new byte[8]);
        Assert.True(r.Values.Count <= OdxStructuredDecoder.MaximumRepetitions);
        Assert.Contains(r.Issues, i => i.Contains("4096"));
    }

    // -------------------------------------------------------------- DYNAMIC-LENGTH-FIELD

    private const string DynDefs =
        "<DYNAMIC-LENGTH-FIELD ID=\"DF\"><SHORT-NAME>DF</SHORT-NAME><OFFSET>1</OFFSET><BASIC-STRUCTURE-REF ID-REF=\"Item\"/>" +
        "<DETERMINE-NUMBER-OF-ITEMS><BYTE-POSITION>0</BYTE-POSITION><BIT-POSITION>0</BIT-POSITION><DATA-OBJECT-PROP-REF ID-REF=\"U8\"/></DETERMINE-NUMBER-OF-ITEMS></DYNAMIC-LENGTH-FIELD>";

    [Fact]
    public void DynamicLengthField_UsesTheCounter_AndFollowingParamsKeepWorking()
    {
        var layout = Layout(P("List", "DF", 3) + P("After", "U8", null),
            DynDefs + Struct("Item", "", P("V", "U16", 0)) + Dop("U8", 8) + Dop("U16", 16))!;
        var r = OdxStructuredDecoder.Decode(layout, [2, 0, 5, 0, 6, 0xEE]);
        Assert.Equal("5,6,238", Numbers(r));
        Assert.Equal("List[0].V,List[1].V,After", Names(r));
        Assert.True(r.IsComplete);
    }

    [Fact]
    public void DynamicLengthField_CounterZero_YieldsNoItems()
    {
        var layout = Layout(P("List", "DF", 3), DynDefs + Struct("Item", "", P("V", "U16", 0)) + Dop("U8", 8) + Dop("U16", 16))!;
        var r = OdxStructuredDecoder.Decode(layout, [0]);
        Assert.Empty(r.Values);
        Assert.True(r.IsComplete);
    }

    [Fact]
    public void DynamicLengthField_CounterLargerThanData_ReportsAndStops()
    {
        var layout = Layout(P("List", "DF", 3), DynDefs + Struct("Item", "", P("V", "U16", 0)) + Dop("U8", 8) + Dop("U16", 16))!;
        var r = OdxStructuredDecoder.Decode(layout, [200, 0, 1, 0, 2]);
        Assert.Equal("1,2", Numbers(r));
        Assert.Contains(r.Issues, i => i.Contains("too short"));
    }

    [Fact]
    public void DynamicLengthField_CounterAbovePerFieldLimit_IsCapped()
    {
        var defs = DynDefs.Replace("<DATA-OBJECT-PROP-REF ID-REF=\"U8\"/>", "<DATA-OBJECT-PROP-REF ID-REF=\"U16\"/>");
        var layout = Layout(P("List", "DF", 3), defs.Replace("<OFFSET>1", "<OFFSET>2") + Struct("Item", "", P("V", "U8", 0)) + Dop("U16", 16) + Dop("U8", 8))!;
        var r = OdxStructuredDecoder.Decode(layout, [0xFF, 0xFF, 1, 2, 3]);
        Assert.Equal("1,2,3", Numbers(r));
        Assert.Contains(r.Issues, i => i.Contains("4096"));
    }

    // ------------------------------------------------------------------ END-OF-PDU

    private static string EopDefs(string limits) =>
        "<END-OF-PDU-FIELD ID=\"EF\"><SHORT-NAME>EF</SHORT-NAME><BASIC-STRUCTURE-REF ID-REF=\"Item\"/>" + limits + "</END-OF-PDU-FIELD>";

    [Fact]
    public void EndOfPduField_RepeatsUntilTheEnd()
    {
        var layout = Layout(P("Dtc", "EF", 3), EopDefs("<MIN-NUMBER-OF-ITEMS>0</MIN-NUMBER-OF-ITEMS>") +
            Struct("Item", "", P("Code", "U16", 0), P("St", "U8", 2)) + Dop("U16", 16) + Dop("U8", 8))!;
        Assert.Contains("END-OF-PDU-FIELD", layout.Constructs);
        var r = OdxStructuredDecoder.Decode(layout, [0, 1, 9, 0, 2, 8, 0, 3, 7]);
        Assert.Equal("1,9,2,8,3,7", Numbers(r));
        Assert.Equal("Dtc[0].Code,Dtc[0].St,Dtc[1].Code,Dtc[1].St,Dtc[2].Code,Dtc[2].St", Names(r));
        Assert.True(r.IsComplete);
    }

    [Fact]
    public void EndOfPduField_TrailingPartialItem_StaysRaw()
    {
        var layout = Layout(P("Dtc", "EF", 3), EopDefs("") + Struct("Item", "", P("Code", "U16", 0), P("St", "U8", 2)) + Dop("U16", 16) + Dop("U8", 8))!;
        var r = OdxStructuredDecoder.Decode(layout, [0, 1, 9, 0, 2]);
        Assert.Equal("1,9", Numbers(r));
        Assert.Contains(r.Issues, i => i.Contains("whole item"));
    }

    [Fact]
    public void EndOfPduField_MaxItems_AndMinItems()
    {
        var layout = Layout(P("L", "EF", 3),
            EopDefs("<MIN-NUMBER-OF-ITEMS>3</MIN-NUMBER-OF-ITEMS><MAX-NUMBER-OF-ITEMS>2</MAX-NUMBER-OF-ITEMS>") +
            Struct("Item", "", P("V", "U8", 0)) + Dop("U8", 8))!;
        var r = OdxStructuredDecoder.Decode(layout, [1, 2, 3, 4]);
        Assert.Equal("1,2", Numbers(r));
        Assert.Contains(r.Issues, i => i.Contains("at most 2"));
        Assert.Contains(r.Issues, i => i.Contains("at least 3"));
    }

    [Fact]
    public void EndOfPduField_EmptyData_NoItems()
    {
        var layout = Layout(P("L", "EF", 3), EopDefs("") + Struct("Item", "", P("V", "U8", 0)) + Dop("U8", 8))!;
        Assert.Empty(OdxStructuredDecoder.Decode(layout, []).Values);
    }

    [Fact]
    public void EndOfPduField_ManyItems_RespectsTheLoopGuard()
    {
        var layout = Layout(P("L", "EF", 3), EopDefs("") + Struct("Item", "", P("V", "U8", 0)) + Dop("U8", 8))!;
        var r = OdxStructuredDecoder.Decode(layout, new byte[10000]);
        Assert.Equal(OdxStructuredDecoder.MaximumRepetitions, r.Values.Count);
        Assert.Contains(r.Issues, i => i.Contains("4096"));
    }

    // ------------------------------------------------------------------------ MUX

    private const string MuxDefs =
        "<MUX ID=\"MX\"><SHORT-NAME>MX</SHORT-NAME><BYTE-POSITION>1</BYTE-POSITION>" +
        "<SWITCH-KEY><BYTE-POSITION>0</BYTE-POSITION><DATA-OBJECT-PROP-REF ID-REF=\"U8\"/></SWITCH-KEY>" +
        "<DEFAULT-CASE><SHORT-NAME>Def</SHORT-NAME><STRUCTURE-REF ID-REF=\"SD\"/></DEFAULT-CASE><CASES>" +
        "<CASE><SHORT-NAME>Temp</SHORT-NAME><STRUCTURE-REF ID-REF=\"SA\"/><LOWER-LIMIT>1</LOWER-LIMIT><UPPER-LIMIT>1</UPPER-LIMIT></CASE>" +
        "<CASE><SHORT-NAME>Press</SHORT-NAME><STRUCTURE-REF ID-REF=\"SB\"/><LOWER-LIMIT>2</LOWER-LIMIT><UPPER-LIMIT>3</UPPER-LIMIT></CASE></CASES></MUX>";

    private static string MuxStructs =>
        Struct("SA", "", P("T", "U8", 0)) + Struct("SB", "", P("P", "U16", 0)) + Struct("SD", "", P("Raw", "U8", 0)) + Dop("U8", 8) + Dop("U16", 16);

    [Theory]
    [InlineData(new byte[] { 1, 0x2A }, "1,42")]
    [InlineData(new byte[] { 2, 0x01, 0x00 }, "2,256")]
    [InlineData(new byte[] { 3, 0x00, 0x05 }, "3,5")]
    public void Mux_SelectsTheCaseByTheSwitchKey(byte[] data, string expected)
    {
        var layout = Layout(P("Mux", "MX", 3), MuxDefs + MuxStructs)!;
        Assert.Contains("MUX", layout.Constructs);
        var r = OdxStructuredDecoder.Decode(layout, data);
        Assert.Equal(expected, Numbers(r));
        Assert.True(r.IsComplete);
    }

    private static string LinearKeyDop(string id) =>
        $"<DATA-OBJECT-PROP ID=\"{id}\"><SHORT-NAME>{id}</SHORT-NAME><COMPU-METHOD><CATEGORY>LINEAR</CATEGORY><COMPU-INTERNAL-TO-PHYS><COMPU-SCALES><COMPU-SCALE><COMPU-RATIONAL-COEFFS>" +
        "<COMPU-NUMERATOR><V>0</V><V>2</V></COMPU-NUMERATOR></COMPU-RATIONAL-COEFFS></COMPU-SCALE></COMPU-SCALES></COMPU-INTERNAL-TO-PHYS></COMPU-METHOD>" +
        "<DIAG-CODED-TYPE BASE-DATA-TYPE=\"A_UINT32\" xsi:type=\"STANDARD-LENGTH-TYPE\"><BIT-LENGTH>8</BIT-LENGTH></DIAG-CODED-TYPE></DATA-OBJECT-PROP>";

    [Theory]
    [InlineData(new byte[] { 1, 0x2A }, "Temp")]            // internal 1 (physical 2 would wrongly hit Press 2..3)
    [InlineData(new byte[] { 2, 0x01, 0x00 }, "Press")]     // internal 2 (physical 4 matches no case)
    [InlineData(new byte[] { 4, 0x33 }, "default")]         // internal 4 matches nothing (physical 8 neither)
    public void Mux_ComparesTheInternalKeyValueWithTheCaseLimits_NotThePhysicalOne(byte[] data, string expectedCase)
    {
        var defs = (MuxDefs + MuxStructs).Replace("DATA-OBJECT-PROP-REF ID-REF=\"U8\"", "DATA-OBJECT-PROP-REF ID-REF=\"KEYL\"") +
                   LinearKeyDop("KEYL");
        var layout = Layout(P("Mux", "MX", 3), defs)!;
        var r = OdxStructuredDecoder.Decode(layout, data);
        Assert.Contains(r.Values, v => v.Path.Contains("." + expectedCase + ".", StringComparison.Ordinal));
        Assert.DoesNotContain(r.Values, v => v.Path.Contains(expectedCase == "Temp" ? ".Press." : ".Temp.", StringComparison.Ordinal));
    }

    [Fact]
    public void Mux_UnknownKey_UsesTheDefaultCase()
    {
        var layout = Layout(P("Mux", "MX", 3), MuxDefs + MuxStructs)!;
        var r = OdxStructuredDecoder.Decode(layout, [9, 0x33]);
        Assert.Equal("9,51", Numbers(r));
        Assert.Contains(r.Values, v => v.Path.EndsWith("default.Raw", StringComparison.Ordinal));
    }

    [Fact]
    public void Mux_UnknownKeyWithoutDefault_StaysRawAndReports()
    {
        var defs = MuxDefs.Replace("<DEFAULT-CASE><SHORT-NAME>Def</SHORT-NAME><STRUCTURE-REF ID-REF=\"SD\"/></DEFAULT-CASE>", "");
        var layout = Layout(P("Mux", "MX", 3), defs + MuxStructs)!;
        var r = OdxStructuredDecoder.Decode(layout, [9, 0x33]);
        Assert.Equal("9", Numbers(r));
        Assert.Contains(r.Issues, i => i.Contains("no case for switch key 9"));
    }

    [Fact]
    public void Mux_TruncatedPayload_NeverThrows()
    {
        var layout = Layout(P("Mux", "MX", 3), MuxDefs + MuxStructs)!;
        for (var length = 0; length <= 4; length++)
            _ = OdxStructuredDecoder.Decode(layout, new byte[length]);
        Assert.Contains(OdxStructuredDecoder.Decode(layout, []).Issues, i => i.Contains("too short"));
    }

    // ---------------------------------------------------------------------- TABLE

    private static string TableDefs =>
        "<TABLE ID=\"TB\"><SHORT-NAME>TB</SHORT-NAME><KEY-DOP-REF ID-REF=\"U8\"/>" +
        "<TABLE-ROW ID=\"R1\"><SHORT-NAME>RowOne</SHORT-NAME><KEY>1</KEY><STRUCTURE-REF ID-REF=\"SA\"/></TABLE-ROW>" +
        "<TABLE-ROW ID=\"R2\"><SHORT-NAME>RowTwo</SHORT-NAME><KEY>2</KEY><STRUCTURE-REF ID-REF=\"SB\"/></TABLE-ROW></TABLE>" +
        Struct("SA", "", P("T", "U8", 0)) + Struct("SB", "", P("P", "U16", 0)) + Dop("U8", 8) + Dop("U16", 16);

    private static string TableParams =>
        "<PARAM xsi:type=\"TABLE-KEY\" SEMANTIC=\"DATA\" ID=\"KEYP\"><SHORT-NAME>Sel</SHORT-NAME><BYTE-POSITION>3</BYTE-POSITION><TABLE-REF ID-REF=\"TB\"/></PARAM>" +
        "<PARAM xsi:type=\"TABLE-STRUCT\" SEMANTIC=\"DATA\"><SHORT-NAME>Body</SHORT-NAME><BYTE-POSITION>4</BYTE-POSITION><TABLE-KEY-REF ID-REF=\"KEYP\"/></PARAM>";

    [Theory]
    [InlineData(new byte[] { 1, 0x2A }, "1,42", "Body.RowOne.T")]
    [InlineData(new byte[] { 2, 0x00, 0x07 }, "2,7", "Body.RowTwo.P")]
    public void Table_RowIsSelectedByTheKeyParameter(byte[] data, string expected, string path)
    {
        var layout = Layout(TableParams, TableDefs)!;
        Assert.Contains("TABLE", layout.Constructs);
        var r = OdxStructuredDecoder.Decode(layout, data);
        Assert.Equal(expected, Numbers(r));
        Assert.Contains(r.Values, v => v.Path == path);
    }

    [Fact]
    public void Table_UnknownKey_StaysRawAndReports()
    {
        var r = OdxStructuredDecoder.Decode(Layout(TableParams, TableDefs)!, [7, 1]);
        Assert.Equal("7", Numbers(r));
        Assert.Contains(r.Issues, i => i.Contains("no row for key 7"));
    }

    // --------------------------------------------------------------- length infos

    private static string LeadingDop(string id) =>
        $"<DATA-OBJECT-PROP ID=\"{id}\"><SHORT-NAME>{id}</SHORT-NAME><COMPU-METHOD><CATEGORY>IDENTICAL</CATEGORY></COMPU-METHOD>" +
        "<DIAG-CODED-TYPE BASE-DATA-TYPE=\"A_ASCIISTRING\" xsi:type=\"LEADING-LENGTH-INFO-TYPE\"><BIT-LENGTH>8</BIT-LENGTH></DIAG-CODED-TYPE></DATA-OBJECT-PROP>";

    [Fact]
    public void LeadingLength_ReadsTheStringAndFollowingParams()
    {
        var layout = Layout(P("Name", "LS", 3) + P("Tail", "U8"), LeadingDop("LS") + Dop("U8", 8))!;
        Assert.Contains("LEADING-LENGTH-INFO-TYPE", layout.Constructs);
        var r = OdxStructuredDecoder.Decode(layout, [3, (byte)'A', (byte)'B', (byte)'C', 0x55]);
        Assert.Equal("ABC,85", Numbers(r));
        Assert.True(r.IsComplete);
    }

    [Fact]
    public void LeadingLength_AnnouncingMoreThanAvailable_StaysRaw()
    {
        var layout = Layout(P("Name", "LS", 3), LeadingDop("LS"))!;
        var r = OdxStructuredDecoder.Decode(layout, [9, 1, 2]);
        Assert.Empty(r.Values);
        Assert.Contains(r.Issues, i => i.Contains("announces 9 byte"));
    }

    [Fact]
    public void ParamLength_UsesTheLengthKeyInBits()
    {
        var defs = Dop("U8", 8) +
            "<DATA-OBJECT-PROP ID=\"PL\"><SHORT-NAME>PL</SHORT-NAME><COMPU-METHOD><CATEGORY>IDENTICAL</CATEGORY></COMPU-METHOD>" +
            "<DIAG-CODED-TYPE BASE-DATA-TYPE=\"A_BYTEFIELD\" xsi:type=\"PARAM-LENGTH-INFO-TYPE\"><LENGTH-KEY-REF ID-REF=\"LK\"/></DIAG-CODED-TYPE></DATA-OBJECT-PROP>";
        var layout = Layout(P("Len", "U8", 3, type: "LENGTH-KEY", extra: "ID=\"LK\"") + P("Blob", "PL", 4), defs)!;
        Assert.Contains("PARAM-LENGTH-INFO-TYPE", layout.Constructs);
        var r = OdxStructuredDecoder.Decode(layout, [16, 0xDE, 0xAD, 0xBE]);
        Assert.Equal("16,0xDEAD", Numbers(r));
        var tooShort = OdxStructuredDecoder.Decode(layout, [32, 0xDE]);
        Assert.Contains(tooShort.Issues, i => i.Contains("too short"));
    }

    [Fact]
    public void MinMaxLength_ReadsATerminatedString()
    {
        var defs = Dop("U8", 8) +
            "<DATA-OBJECT-PROP ID=\"MM\"><SHORT-NAME>MM</SHORT-NAME><COMPU-METHOD><CATEGORY>IDENTICAL</CATEGORY></COMPU-METHOD>" +
            "<DIAG-CODED-TYPE BASE-DATA-TYPE=\"A_ASCIISTRING\" xsi:type=\"MIN-MAX-LENGTH-TYPE\"><MIN-LENGTH>1</MIN-LENGTH><MAX-LENGTH>8</MAX-LENGTH><TERMINATION>ZERO</TERMINATION></DIAG-CODED-TYPE></DATA-OBJECT-PROP>";
        var layout = Layout(P("Txt", "MM", 3) + P("After", "U8"), defs)!;
        var r = OdxStructuredDecoder.Decode(layout, [(byte)'H', (byte)'i', 0, 0x09]);
        Assert.Equal("Hi,9", Numbers(r));
        var unterminated = OdxStructuredDecoder.Decode(layout, [1, 2, 3]);
        Assert.Contains(unterminated.Issues, i => i.Contains("terminator"));
    }

    // ------------------------------------------------------------------ robustness

    [Fact]
    public void EveryTruncation_NeverThrows()
    {
        var layout = Layout(P("Rows", "SF", 3),
            StaticDefs + Struct("Item", "3", P("Id", "U8", 0), P("Val", "U16", 1)) + Dop("U8", 8) + Dop("U16", 16))!;
        var full = new byte[] { 1, 0, 10, 2, 0, 20, 3, 0, 30 };
        for (var length = 0; length <= full.Length; length++)
            _ = OdxStructuredDecoder.Decode(layout, full.AsSpan(0, length));
    }

    [Fact]
    public void Cancellation_IsHonoured()
    {
        var layout = Layout(P("L", "EF", 3), EopDefs("") + Struct("Item", "", P("V", "U8", 0)) + Dop("U8", 8))!;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => OdxStructuredDecoder.Decode(layout, new byte[100], cts.Token));
    }

    [Fact]
    public void RecursiveStructure_IsStoppedByTheDepthGuard()
    {
        var layout = Layout(P("Loop", "S1", 3),
            Struct("S1", "", P("Inner", "S1", 0)) + Dop("U8", 8));
        // Either the compiler refuses the cycle or the decoder stops at the depth limit; neither may hang or throw.
        if (layout is not null) _ = OdxStructuredDecoder.Decode(layout, new byte[16]);
    }

    [Fact]
    public void Compu_ConvertsStructuredMembers()
    {
        var defs = Struct("S1", "", P("T", "LIN", 0)) +
            "<DATA-OBJECT-PROP ID=\"LIN\"><SHORT-NAME>LIN</SHORT-NAME><COMPU-METHOD><CATEGORY>LINEAR</CATEGORY><COMPU-INTERNAL-TO-PHYS><COMPU-SCALES><COMPU-SCALE><COMPU-RATIONAL-COEFFS>" +
            "<COMPU-NUMERATOR><V>-40</V><V>0.5</V></COMPU-NUMERATOR></COMPU-RATIONAL-COEFFS></COMPU-SCALE></COMPU-SCALES></COMPU-INTERNAL-TO-PHYS></COMPU-METHOD>" +
            "<DIAG-CODED-TYPE BASE-DATA-TYPE=\"A_UINT32\" xsi:type=\"STANDARD-LENGTH-TYPE\"><BIT-LENGTH>8</BIT-LENGTH></DIAG-CODED-TYPE></DATA-OBJECT-PROP>";
        var r = OdxStructuredDecoder.Decode(Layout(P("Blk", "S1", 3), defs)!, [100]);
        Assert.Equal(10, r.Values.Single().Numeric);
    }

    // --------------------------------------------------------------- capability matrix

    [Theory]
    [InlineData("MUX")]
    [InlineData("END-OF-PDU-FIELD")]
    [InlineData("DYNAMIC-LENGTH-FIELD")]
    [InlineData("STATIC-FIELD")]
    [InlineData("TABLE")]
    [InlineData("LEADING-LENGTH-INFO-TYPE")]
    [InlineData("PARAM-LENGTH-INFO-TYPE")]
    [InlineData("MIN-MAX-LENGTH-TYPE")]
    [InlineData("STRUCTURE")]
    public void CapabilityMatrix_StructuredConstructsAreNoLongerListedAsNotDecoded(string construct)
    {
        var row = OdxCapabilityAudit.Matrix.Single(r => r.Construct == construct);
        Assert.Equal(OdxSupportLevel.Partial, row.Level);
        Assert.Contains("OdxStructuredDecoder", row.Note);
    }

    [Fact]
    public void NestedRepeatedFieldsWithoutValuesStayBounded()
    {
        var node = new OdxLayoutNode { Name = "Hidden", Kind = OdxLayoutKind.Scalar, BitLength = 8, Emit = false };
        for (var level = 0; level < 4; level++)
            node = new OdxLayoutNode { Name = "L" + level, Kind = OdxLayoutKind.StaticField, Count = 4000, Item = node };
        var layout = new OdxDynamicLayout { Parameters = [node] };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = OdxStructuredDecoder.Decode(layout, new byte[4]);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
        Assert.Contains(result.Issues, i => i.Contains("step limit"));
    }
}
