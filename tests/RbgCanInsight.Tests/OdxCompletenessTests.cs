using System.Xml.Linq;
using RbgCanInsight.DiagData;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>C3: ODX/PDX completeness audit. One synthetic case per construct; constructs that are present but
/// not decoded must produce a visible reason.</summary>
public sealed class OdxCompletenessTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odx-c3-" + Guid.NewGuid().ToString("N"));

    public OdxCompletenessTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string Save(string xml, string extension = ".odx")
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + extension);
        File.WriteAllText(path, xml);
        return path;
    }

    private DidCatalog Load(string content, string version = "2.2.0", string xmlns = "") =>
        DidCatalog.Load(Save(OdxBuilder.RawDocument(content, version, xmlns)));

    private static string Param(string name, int position, string dopId) =>
        $"""<PARAM SEMANTIC="DATA"><SHORT-NAME>{name}</SHORT-NAME><BYTE-POSITION>{position}</BYTE-POSITION><DOP-REF ID-REF="{dopId}"/></PARAM>""";

    private static string Dop(string id, int bits = 8, string compu = "<COMPU-METHOD><CATEGORY>IDENTICAL</CATEGORY></COMPU-METHOD>") =>
        $"""<DATA-OBJECT-PROP ID="{id}"><SHORT-NAME>{id}</SHORT-NAME>{compu}<DIAG-CODED-TYPE BASE-DATA-TYPE="A_UINT32"><BIT-LENGTH>{bits}</BIT-LENGTH></DIAG-CODED-TYPE></DATA-OBJECT-PROP>""";

    private static OdxConstructFinding? Find(OdxCapabilityReport report, string construct) =>
        report.Findings.FirstOrDefault(f => f.Support.Construct == construct);

    // ------------------------------------------------------------ matrix integrity

    [Fact]
    public void Matrix_RowsAreUniqueAndExplained()
    {
        Assert.Equal(OdxCapabilityAudit.Matrix.Count, OdxCapabilityAudit.Matrix.Select(r => r.Construct).Distinct().Count());
        Assert.All(OdxCapabilityAudit.Matrix, r => Assert.False(string.IsNullOrWhiteSpace(r.Note)));
    }

    [Fact]
    public void Matrix_ListsEveryConstructTheRoadmapNames()
    {
        string[] required = ["MUX", "END-OF-PDU-FIELD", "DYNAMIC-LENGTH-FIELD", "TABLE", "STATE-CHART", "COMPARAM-REF",
            "COMPARAM-SPEC", "NEG-RESPONSE", "STRUCTURE", "PARENT-REF", "COMPU:LINEAR", "COMPU:TEXTTABLE", "COMPU:COMPUCODE"];
        Assert.All(required, c => Assert.Contains(OdxCapabilityAudit.Matrix, r => r.Construct == c));
    }

    // ------------------------------------------------------------ namespaces / versions

    [Theory]
    [InlineData("2.0.1", "http://www.asam.net/xml/odx/2.0.1")]
    [InlineData("2.2.0", "http://www.asam.net/xml/odx/2.2.0")]
    [InlineData("2.2.0", "")]
    public void NamespaceAndVersion_DoNotChangeTheImportedContent(string version, string xmlns)
    {
        var content = OdxBuilder.ReadService("Speed", 0xF40D, Param("Value", 3, "DOP_Speed"), Dop("DOP_Speed"));
        var catalog = Load(content, version, xmlns);
        var did = Assert.Single(catalog.Parameters);
        Assert.Equal(0xF40D, did.Did);
        Assert.Equal(version, OdxCapabilityAudit.Analyze([XDocument.Parse(OdxBuilder.RawDocument(content, version, xmlns))]).OdxVersion);
    }

    [Fact]
    public void VersionFromNamespaceAlone_IsReported()
    {
        var doc = XDocument.Parse("<ODX xmlns=\"http://www.asam.net/xml/odx/2.0.1\"><A/></ODX>");
        Assert.Equal("2.0.1", OdxCapabilityAudit.Analyze([doc]).OdxVersion);
    }

    [Fact]
    public void UnversionedDocument_HasEmptyVersion() =>
        Assert.Equal("", OdxCapabilityAudit.Analyze([XDocument.Parse("<ODX><A/></ODX>")]).OdxVersion);

    // ------------------------------------------------------------ COMPARAM

    private const string UnitDefs = """
        <UNIT ID="U_US"><SHORT-NAME>us</SHORT-NAME><DISPLAY-NAME>us</DISPLAY-NAME></UNIT>
        <UNIT ID="U_MS"><SHORT-NAME>ms</SHORT-NAME><DISPLAY-NAME>ms</DISPLAY-NAME></UNIT>
        <DATA-OBJECT-PROP ID="DOP_US"><SHORT-NAME>dop_us</SHORT-NAME><UNIT-REF ID-REF="U_US"/></DATA-OBJECT-PROP>
        <DATA-OBJECT-PROP ID="DOP_MS"><SHORT-NAME>dop_ms</SHORT-NAME><UNIT-REF ID-REF="U_MS"/></DATA-OBJECT-PROP>
        <DATA-OBJECT-PROP ID="DOP_NONE"><SHORT-NAME>dop_none</SHORT-NAME></DATA-OBJECT-PROP>
        <COMPARAM ID="CP_P2" ><SHORT-NAME>CP_P2Max</SHORT-NAME><DATA-OBJECT-PROP-REF ID-REF="DOP_US"/></COMPARAM>
        <COMPARAM ID="CP_P2S"><SHORT-NAME>CP_P2Star</SHORT-NAME><DATA-OBJECT-PROP-REF ID-REF="DOP_MS"/></COMPARAM>
        <COMPARAM ID="CP_ST"><SHORT-NAME>CP_STmin</SHORT-NAME><DATA-OBJECT-PROP-REF ID-REF="DOP_NONE"/></COMPARAM>
        <COMPARAM ID="CP_REQ"><SHORT-NAME>CP_CanPhysReqId</SHORT-NAME></COMPARAM>
        <COMPARAM ID="CP_RSP"><SHORT-NAME>CP_CanRespUSDTId</SHORT-NAME></COMPARAM>
        """;

    private static string Refs(params (string Id, string Value)[] values) =>
        "<COMPARAM-REFS>" + string.Concat(values.Select(v =>
            $"<COMPARAM-REF ID-REF=\"{v.Id}\" DOCREF=\"CS\" DOCTYPE=\"COMPARAM-SPEC\"><SIMPLE-VALUE>{v.Value}</SIMPLE-VALUE></COMPARAM-REF>")) +
        "</COMPARAM-REFS>";

    private DidCatalog LoadWithLayers(string layers) => Load(UnitDefs + layers);

    [Fact]
    public void CommParams_ConvertP2FromMicrosecondsAndP2StarFromMilliseconds()
    {
        var catalog = LoadWithLayers($"""<ECU-VARIANT ID="L1"><SHORT-NAME>EcuA</SHORT-NAME>{Refs(("CP_P2", "50000"), ("CP_P2S", "5000"))}</ECU-VARIANT>""");
        Assert.Equal(50d, catalog.Timing!.P2ServerMaxMs);
        Assert.Equal(5000d, catalog.Timing.P2StarServerMaxMs);
        Assert.Equal(2, catalog.CommunicationParameters.Count);
    }

    [Fact]
    public void CommParams_ValueWithoutDeclaredUnit_IsNotConverted()
    {
        var catalog = LoadWithLayers($"""<ECU-VARIANT ID="L1"><SHORT-NAME>EcuA</SHORT-NAME>{Refs(("CP_ST", "20"))}</ECU-VARIANT>""");
        Assert.Null(catalog.Timing);
        var parameter = Assert.Single(catalog.CommunicationParameters);
        Assert.Equal("CP_STmin", parameter.Name);
        Assert.Equal(20d, parameter.Number);
        Assert.Equal("", parameter.Unit);
    }

    [Fact]
    public void CommParams_LeafLayerOverridesInheritedProtocolValue()
    {
        var catalog = Load(UnitDefs + $"""
            <PROTOCOL ID="PR"><SHORT-NAME>Proto</SHORT-NAME>{Refs(("CP_P2", "50000"))}</PROTOCOL>
            <ECU-VARIANT ID="L1"><SHORT-NAME>EcuA</SHORT-NAME>{Refs(("CP_P2", "100000"))}<PARENT-REFS><PARENT-REF ID-REF="PR"/></PARENT-REFS></ECU-VARIANT>
            """);
        Assert.Equal(100d, catalog.Timing!.P2ServerMaxMs);
    }

    [Fact]
    public void CommParams_InheritedFromProtocolWhenLeafHasNone()
    {
        var catalog = Load(UnitDefs + $"""
            <PROTOCOL ID="PR"><SHORT-NAME>Proto</SHORT-NAME>{Refs(("CP_P2", "50000"))}</PROTOCOL>
            <ECU-VARIANT ID="L1"><SHORT-NAME>EcuA</SHORT-NAME><PARENT-REFS><PARENT-REF ID-REF="PR"/></PARENT-REFS></ECU-VARIANT>
            """);
        Assert.Equal(50d, catalog.Timing!.P2ServerMaxMs);
    }

    [Fact]
    public void CommParams_SiblingVariantsKeepTheirOwnValues()
    {
        var catalogs = DidCatalog.LoadAll(Save(OdxBuilder.RawDocument(UnitDefs + $"""
            <ECU-VARIANT ID="L1"><SHORT-NAME>EcuA</SHORT-NAME>{Refs(("CP_P2", "30000"))}</ECU-VARIANT>
            <ECU-VARIANT ID="L2"><SHORT-NAME>EcuB</SHORT-NAME>{Refs(("CP_P2", "70000"))}</ECU-VARIANT>
            """)));
        Assert.Equal(30d, catalogs.Single(c => c.Ecu == "EcuA").Timing!.P2ServerMaxMs);
        Assert.Equal(70d, catalogs.Single(c => c.Ecu == "EcuB").Timing!.P2ServerMaxMs);
    }

    [Fact]
    public void CommParams_CanIdentifiersBecomeAConnection()
    {
        var catalog = LoadWithLayers($"""<ECU-VARIANT ID="L1"><SHORT-NAME>EcuA</SHORT-NAME>{Refs(("CP_REQ", "0x7E0"), ("CP_RSP", "2024"))}</ECU-VARIANT>""");
        var connection = Assert.Single(catalog.ConnectionDefinitions);
        Assert.Equal(0x7E0u, connection.RequestIdentifier);
        Assert.Equal(0x7E8u, connection.ResponseIdentifier);
        Assert.False(connection.IsExtendedIdentifier);
    }

    [Fact]
    public void CommParams_ExtendedCanIdentifiers()
    {
        var catalog = LoadWithLayers($"""<ECU-VARIANT ID="L1"><SHORT-NAME>EcuA</SHORT-NAME>{Refs(("CP_REQ", "0x18DA10F1"))}</ECU-VARIANT>""");
        Assert.True(Assert.Single(catalog.ConnectionDefinitions).IsExtendedIdentifier);
    }

    [Fact]
    public void CommParams_UnknownReferenceIsIgnored()
    {
        var catalog = LoadWithLayers($"""<ECU-VARIANT ID="L1"><SHORT-NAME>EcuA</SHORT-NAME>{Refs(("DOES_NOT_EXIST", "1"))}</ECU-VARIANT>""");
        Assert.Empty(catalog.CommunicationParameters);
        Assert.Null(catalog.Timing);
    }

    [Fact]
    public void CommParams_ComplexValuesAreNotFlattenedIntoScalars()
    {
        var catalog = LoadWithLayers("""
            <ECU-VARIANT ID="L1"><SHORT-NAME>EcuA</SHORT-NAME><COMPARAM-REFS>
              <COMPARAM-REF ID-REF="CP_P2"><COMPLEX-VALUE><SIMPLE-VALUE>1</SIMPLE-VALUE><SIMPLE-VALUE>2</SIMPLE-VALUE></COMPLEX-VALUE></COMPARAM-REF>
            </COMPARAM-REFS></ECU-VARIANT>
            """);
        Assert.Empty(catalog.CommunicationParameters);
    }

    [Fact]
    public void CommParams_FromComparamSpecMemberOfAPdxPackage()
    {
        var spec = OdxBuilder.RawDocument(UnitDefs.Replace("<DATA-OBJECT-PROP ID=\"DOP_NONE\">", "<DATA-OBJECT-PROP ID=\"DOP_NONE\">"));
        var diag = OdxBuilder.RawDocument($"""<ECU-VARIANT ID="L1"><SHORT-NAME>EcuA</SHORT-NAME>{Refs(("CP_P2", "50000"), ("CP_ST", "10"))}</ECU-VARIANT>""");
        var path = Path.Combine(_dir, "pkg.pdx");
        File.WriteAllBytes(path, OdxBuilder.Pdx(new Dictionary<string, string> { ["ecu.odx-d"] = diag, ["spec.odx-cs"] = spec }));
        var catalog = DidCatalog.Load(path);
        Assert.Equal(50d, catalog.Timing!.P2ServerMaxMs);
        Assert.Equal(2, catalog.CommunicationParameters.Count);
    }

    [Fact]
    public void CommParams_WithoutAnyRefs_LeavesTimingNull()
    {
        var catalog = Load(OdxBuilder.ReadService("A", 0xF001, Param("V", 3, "DOP_A"), Dop("DOP_A")));
        Assert.Null(catalog.Timing);
        Assert.Empty(catalog.CommunicationParameters);
    }

    // ------------------------------------------------------------ STATE-CHART

    [Fact]
    public void StateChart_SessionAndSecurityPreConditionsAreRead()
    {
        var content = OdxBuilder.ReadService("Protected", 0xF500, Param("V", 3, "DOP_P"), Dop("DOP_P"))
            .Replace("<DIAG-SERVICE>", "<DIAG-SERVICE>") + """
            <STATE-CHART ID="SC_S"><SHORT-NAME>Session</SHORT-NAME><SEMANTIC>SESSION</SEMANTIC>
              <STATES><STATE ID="ST_EXT"><SHORT-NAME>Extended</SHORT-NAME></STATE></STATES></STATE-CHART>
            <STATE-CHART ID="SC_A"><SHORT-NAME>Auth</SHORT-NAME><SEMANTIC>SECURITY</SEMANTIC>
              <STATES><STATE ID="ST_L1"><SHORT-NAME>Level1</SHORT-NAME></STATE></STATES></STATE-CHART>
            """;
        var withConditions = content.Replace("<POS-RESPONSE-REF ID-REF=\"RESP_Protected\"/>",
            "<POS-RESPONSE-REF ID-REF=\"RESP_Protected\"/><PRE-CONDITION-STATE-REFS><PRE-CONDITION-STATE-REF ID-REF=\"ST_EXT\"/><PRE-CONDITION-STATE-REF ID-REF=\"ST_L1\"/></PRE-CONDITION-STATE-REFS>");
        var catalog = Load(withConditions);
        Assert.Contains(catalog.ConditionDefinitions, c => c.Kind == DiagnosticConditionKind.Session && c.State == "Extended");
        Assert.Contains(catalog.ConditionDefinitions, c => c.Kind == DiagnosticConditionKind.Security && c.State == "Level1");
    }

    // ------------------------------------------------------------ not decoded constructs

    private static string DidWithStructure(string element, string extraDefinitions = "") =>
        OdxBuilder.ReadService("Complex", 0xF600, Param("Block", 3, "BLOCK_1"), extraDefinitions + element);

    [Theory]
    [InlineData("MUX", """<MUX ID="BLOCK_1"><SHORT-NAME>Mx</SHORT-NAME><BYTE-POSITION>0</BYTE-POSITION><SWITCH-KEY><BYTE-POSITION>0</BYTE-POSITION></SWITCH-KEY></MUX>""")]
    [InlineData("END-OF-PDU-FIELD", """<END-OF-PDU-FIELD ID="BLOCK_1"><SHORT-NAME>Eop</SHORT-NAME><BASIC-STRUCTURE-REF ID-REF="S1"/></END-OF-PDU-FIELD>""")]
    [InlineData("DYNAMIC-LENGTH-FIELD", """<DYNAMIC-LENGTH-FIELD ID="BLOCK_1"><SHORT-NAME>Dyn</SHORT-NAME><BASIC-STRUCTURE-REF ID-REF="S1"/></DYNAMIC-LENGTH-FIELD>""")]
    [InlineData("STATIC-FIELD", """<STATIC-FIELD ID="BLOCK_1"><SHORT-NAME>Stat</SHORT-NAME><BASIC-STRUCTURE-REF ID-REF="S1"/><FIXED-NUMBER-OF-ITEMS>3</FIXED-NUMBER-OF-ITEMS></STATIC-FIELD>""")]
    [InlineData("TABLE", """<TABLE ID="BLOCK_1"><SHORT-NAME>Tbl</SHORT-NAME><TABLE-ROW ID="R1"><SHORT-NAME>Row</SHORT-NAME><KEY>1</KEY></TABLE-ROW></TABLE>""")]
    public void StructuredConstruct_LoadsAndProducesAVisibleNotDecodedReason(string construct, string element)
    {
        var catalog = Load(DidWithStructure(element, """<STRUCTURE ID="S1"><SHORT-NAME>S</SHORT-NAME><PARAMS/></STRUCTURE>"""));
        Assert.Single(catalog.Parameters);
        Assert.Contains(catalog.CapabilityNotes, n => n.StartsWith("Not decoded: " + construct, StringComparison.Ordinal));
    }

    [Fact]
    public void CompuCode_IsReportedAsNotDecoded()
    {
        var report = OdxCapabilityAudit.Analyze([XDocument.Parse(OdxBuilder.RawDocument(
            "<DATA-OBJECT-PROP ID=\"D\"><COMPU-METHOD><CATEGORY>COMPUCODE</CATEGORY></COMPU-METHOD></DATA-OBJECT-PROP>"))]);
        Assert.Equal(OdxSupportLevel.NotDecoded, Find(report, "COMPU:COMPUCODE")!.Support.Level);
        Assert.True(report.HasUndecodedConstructs);
    }

    [Fact]
    public void UnknownCompuCategory_IsReportedExplicitly()
    {
        var report = OdxCapabilityAudit.Analyze([XDocument.Parse(OdxBuilder.RawDocument(
            "<DATA-OBJECT-PROP ID=\"D\"><COMPU-METHOD><CATEGORY>FUTURE-CAT</CATEGORY></COMPU-METHOD></DATA-OBJECT-PROP>"))]);
        var finding = Find(report, "COMPU:FUTURE-CAT");
        Assert.NotNull(finding);
        Assert.Equal(OdxSupportLevel.NotDecoded, finding.Support.Level);
    }

    [Theory]
    [InlineData("LEADING-LENGTH-INFO-TYPE")]
    [InlineData("PARAM-LENGTH-INFO-TYPE")]
    public void LengthInfoCodedTypes_AreNotDecoded(string kind)
    {
        var xml = OdxBuilder.RawDocument(
            $"<DATA-OBJECT-PROP ID=\"D\"><DIAG-CODED-TYPE xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"{kind}\"/></DATA-OBJECT-PROP>");
        var report = OdxCapabilityAudit.Analyze([XDocument.Parse(xml)]);
        Assert.Equal(OdxSupportLevel.NotDecoded, Find(report, kind)!.Support.Level);
    }

    [Fact]
    public void MinMaxLengthType_IsPartial()
    {
        var xml = OdxBuilder.RawDocument(
            "<DATA-OBJECT-PROP ID=\"D\"><DIAG-CODED-TYPE xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"MIN-MAX-LENGTH-TYPE\"/></DATA-OBJECT-PROP>");
        var finding = Find(OdxCapabilityAudit.Analyze([XDocument.Parse(xml)]), "MIN-MAX-LENGTH-TYPE");
        Assert.Equal(OdxSupportLevel.Partial, finding!.Support.Level);
    }

    [Fact]
    public void StandardLengthType_IsNeitherReportedNorFlagged()
    {
        var xml = OdxBuilder.RawDocument(Dop("D"));
        var report = OdxCapabilityAudit.Analyze([XDocument.Parse(xml)]);
        Assert.False(report.HasUndecodedConstructs);
        Assert.Empty(report.VisibleNotes);
    }

    [Theory]
    [InlineData("IDENTICAL")]
    [InlineData("LINEAR")]
    [InlineData("SCALE-LINEAR")]
    [InlineData("RAT-FUNC")]
    [InlineData("SCALE-RAT-FUNC")]
    [InlineData("TEXTTABLE")]
    [InlineData("TAB-INTP")]
    public void SupportedCompuCategories_AreClean(string category)
    {
        var xml = OdxBuilder.RawDocument(
            $"<DATA-OBJECT-PROP ID=\"D\"><COMPU-METHOD><CATEGORY>{category}</CATEGORY></COMPU-METHOD></DATA-OBJECT-PROP>");
        var report = OdxCapabilityAudit.Analyze([XDocument.Parse(xml)]);
        Assert.Equal(OdxSupportLevel.Supported, Find(report, "COMPU:" + category)!.Support.Level);
        Assert.False(report.HasUndecodedConstructs);
    }

    [Fact]
    public void NegResponse_IsPartialWithVisibleNote()
    {
        var xml = OdxBuilder.RawDocument("<NEG-RESPONSE ID=\"N\"><SHORT-NAME>Neg</SHORT-NAME></NEG-RESPONSE>");
        var report = OdxCapabilityAudit.Analyze([XDocument.Parse(xml)]);
        Assert.Equal(OdxSupportLevel.Partial, Find(report, "NEG-RESPONSE")!.Support.Level);
        Assert.Contains(report.VisibleNotes, n => n.StartsWith("Partly decoded: NEG-RESPONSE", StringComparison.Ordinal));
    }

    [Fact]
    public void Occurrences_AreCounted()
    {
        var xml = OdxBuilder.RawDocument("<MUX ID=\"A\"/><MUX ID=\"B\"/><MUX ID=\"C\"/>");
        Assert.Equal(3, Find(OdxCapabilityAudit.Analyze([XDocument.Parse(xml)]), "MUX")!.Occurrences);
    }

    [Fact]
    public void Audit_AcrossSeveralDocuments_Aggregates()
    {
        var a = XDocument.Parse(OdxBuilder.RawDocument("<MUX ID=\"A\"/>"));
        var b = XDocument.Parse(OdxBuilder.RawDocument("<MUX ID=\"B\"/><TABLE ID=\"T\"/>"));
        var report = OdxCapabilityAudit.Analyze([a, b]);
        Assert.Equal(2, Find(report, "MUX")!.Occurrences);
        Assert.Equal(1, Find(report, "TABLE")!.Occurrences);
    }

    [Fact]
    public void Audit_OfEmptyInput_IsEmpty()
    {
        var report = OdxCapabilityAudit.Analyze([]);
        Assert.Empty(report.Findings);
        Assert.False(report.HasUndecodedConstructs);
    }

    [Fact]
    public void AnalyzeFile_ReadsPlainOdxAndPdx()
    {
        var content = "<MUX ID=\"M\"/>" + UnitDefs;
        var odx = Save(OdxBuilder.RawDocument(content));
        Assert.Equal(1, Find(OdxCapabilityAudit.AnalyzeFile(odx), "MUX")!.Occurrences);
        var pdx = Path.Combine(_dir, "a.pdx");
        File.WriteAllBytes(pdx, OdxBuilder.Pdx(new Dictionary<string, string>
        {
            ["a.odx-d"] = OdxBuilder.RawDocument("<MUX ID=\"M\"/>"),
            ["b.odx-cs"] = OdxBuilder.RawDocument("<COMPARAM-SPEC ID=\"C\"/>")
        }));
        var report = OdxCapabilityAudit.AnalyzeFile(pdx);
        Assert.Equal(1, Find(report, "MUX")!.Occurrences);
        Assert.Equal(1, Find(report, "COMPARAM-SPEC")!.Occurrences);
    }

    // ------------------------------------------------------------ PDX scale and tolerance

    [Fact]
    public void Pdx_WithManyEcuVariantLayers_LoadsEveryVariant()
    {
        var members = new Dictionary<string, string>();
        for (var i = 0; i < 120; i++)
            members[$"ecu{i:D3}.odx-d"] = OdxBuilder.RawDocument(
                $"<ECU-VARIANT ID=\"V{i}\"><SHORT-NAME>Var{i:D3}</SHORT-NAME></ECU-VARIANT>");
        var path = Path.Combine(_dir, "many.pdx");
        File.WriteAllBytes(path, OdxBuilder.Pdx(members));
        var catalogs = DidCatalog.LoadAll(path);
        Assert.Equal(120, catalogs.Count);
        Assert.Equal(120, catalogs.Select(c => c.Ecu).Distinct().Count());
    }

    [Fact]
    public void Pdx_WithLayerHierarchyAcrossMembers_ResolvesInheritance()
    {
        var members = new Dictionary<string, string>
        {
            ["base.odx-d"] = OdxBuilder.RawDocument("<BASE-VARIANT ID=\"BV\"><SHORT-NAME>Base</SHORT-NAME><DIAG-COMMS>" +
                "<DIAG-SERVICE><SHORT-NAME>BaseService</SHORT-NAME></DIAG-SERVICE></DIAG-COMMS></BASE-VARIANT>"),
            ["var.odx-d"] = OdxBuilder.RawDocument("<ECU-VARIANT ID=\"EV\"><SHORT-NAME>Var</SHORT-NAME>" +
                "<PARENT-REFS><PARENT-REF ID-REF=\"BV\"/></PARENT-REFS></ECU-VARIANT>")
        };
        var path = Path.Combine(_dir, "hier.pdx");
        File.WriteAllBytes(path, OdxBuilder.Pdx(members));
        var catalog = Assert.Single(DidCatalog.LoadAll(path));
        Assert.Equal("Var", catalog.Ecu);
        Assert.Contains(catalog.VariantDefinitions, v => v.Name == "Base");
    }

    [Fact]
    public void MalformedXml_IsRejectedWithAnXmlException() =>
        Assert.ThrowsAny<System.Xml.XmlException>(() => DidCatalog.Load(Save("<ODX><ECU-VARIANT>")));

    [Fact]
    public void EmptyPdx_IsRejectedClearly()
    {
        var path = Path.Combine(_dir, "empty.pdx");
        File.WriteAllBytes(path, OdxBuilder.Pdx(new Dictionary<string, string> { ["readme.txt"] = "x" }));
        Assert.Throws<InvalidDataException>(() => DidCatalog.Load(path));
    }

    [Fact]
    public void DoctypeIsProhibited_NoEntityExpansion()
    {
        var xml = "<?xml version=\"1.0\"?><!DOCTYPE ODX [<!ENTITY x \"boom\">]><ODX>&x;</ODX>";
        Assert.ThrowsAny<System.Xml.XmlException>(() => DidCatalog.Load(Save(xml)));
    }
}
