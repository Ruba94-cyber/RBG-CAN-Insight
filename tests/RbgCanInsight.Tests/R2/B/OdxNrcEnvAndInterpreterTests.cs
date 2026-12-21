using System.Xml.Linq;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.R2.B;

/// <summary>R2-11 (NEG-RESPONSE NRC text, several ENV-DATA records per DTC, severity, status mask) and the
/// catalog-driven interpreter facade (single entry point with a source tag).</summary>
public sealed class OdxNrcEnvAndInterpreterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odx-r2b11-" + Guid.NewGuid().ToString("N"));
    public OdxNrcEnvAndInterpreterTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private const string Xsi = "xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"";

    private static string Request(string id, int sid) =>
        $"<REQUEST ID=\"{id}\"><PARAM SEMANTIC=\"SERVICE-ID\"><CODED-VALUE>{sid}</CODED-VALUE><DIAG-CODED-TYPE><BIT-LENGTH>8</BIT-LENGTH></DIAG-CODED-TYPE></PARAM></REQUEST>";

    private static string Nrc(string id, string longName, params int[] codes) =>
        $"<NEG-RESPONSE ID=\"{id}\"><SHORT-NAME>{id}</SHORT-NAME><PARAMS><PARAM xsi:type=\"NRC-CONST\"><SHORT-NAME>nrc</SHORT-NAME>" +
        (longName.Length > 0 ? $"<LONG-NAME>{longName}</LONG-NAME>" : "") +
        $"<CODED-VALUES>{string.Concat(codes.Select(c => $"<CODED-VALUE>0x{c:X2}</CODED-VALUE>"))}</CODED-VALUES></PARAM></PARAMS></NEG-RESPONSE>";

    private DidCatalog LoadLayer(string layerContent)
    {
        var xml = $"<?xml version=\"1.0\"?><ODX MODEL-VERSION=\"2.2.0\" {Xsi}><BASE-VARIANT ID=\"BV\"><SHORT-NAME>Synth</SHORT-NAME>{layerContent}</BASE-VARIANT></ODX>";
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".odx");
        File.WriteAllText(path, xml);
        return Assert.Single(DidCatalog.LoadAll(path));
    }

    private DidCatalog NrcCatalog() => LoadLayer(
        "<DIAG-COMMS>" +
        "<DIAG-SERVICE ID=\"S1\"><SHORT-NAME>Unlock</SHORT-NAME><REQUEST-REF ID-REF=\"R1\"/><NEG-RESPONSE-REFS><NEG-RESPONSE-REF ID-REF=\"N1\"/></NEG-RESPONSE-REFS></DIAG-SERVICE>" +
        "<DIAG-SERVICE ID=\"S2\"><SHORT-NAME>Reset</SHORT-NAME><REQUEST-REF ID-REF=\"R2\"/></DIAG-SERVICE></DIAG-COMMS>" +
        "<REQUESTS>" + Request("R1", 0x27) + Request("R2", 0x11) + "</REQUESTS>" +
        "<NEG-RESPONSES>" + Nrc("N1", "Immobilizer locked out", 0x37, 0x36) + "</NEG-RESPONSES>" +
        "<GLOBAL-NEG-RESPONSES><GLOBAL-NEG-RESPONSE ID=\"G1\"><SHORT-NAME>G1</SHORT-NAME><PARAMS><PARAM xsi:type=\"NRC-CONST\"><SHORT-NAME>x</SHORT-NAME>" +
        "<LONG-NAME>Busy in this ECU</LONG-NAME><CODED-VALUES><CODED-VALUE>0x21</CODED-VALUE></CODED-VALUES></PARAM></PARAMS></GLOBAL-NEG-RESPONSE></GLOBAL-NEG-RESPONSES>");

    // ------------------------------------------------------------------- NRC

    [Fact]
    public void NegResponse_ServiceSpecificAndGlobalNrcsAreImported()
    {
        var catalog = NrcCatalog();
        Assert.Contains(catalog.DeclaredNegativeResponses, d => d is { ServiceId: 0x27, Nrc: 0x37, Name: "Immobilizer locked out" });
        Assert.Contains(catalog.DeclaredNegativeResponses, d => d is { ServiceId: 0x27, Nrc: 0x36 });
        Assert.Contains(catalog.DeclaredNegativeResponses, d => d is { ServiceId: null, Nrc: 0x21, Name: "Busy in this ECU" });
        Assert.DoesNotContain(catalog.DeclaredNegativeResponses, d => d.ServiceId == 0x11 && d.Nrc == 0x37);
    }

    [Fact]
    public void Interpreter_NrcText_IsPerServiceWithIsoNameNextToIt()
    {
        var interpreter = new CatalogUdsInterpreter([NrcCatalog()]);
        var specific = interpreter.NrcMeaning(0x27, 0x37);
        Assert.Equal(CatalogSources.Odx, specific.Source);
        Assert.StartsWith("Immobilizer locked out (", specific.Text);
        Assert.Contains(UdsServiceDecoder.NrcName(0x37), specific.Text);
        Assert.Contains("[source: ODX]", specific.Tagged);
        Assert.Equal(CatalogSources.Odx, interpreter.NrcMeaning(0x11, 0x21).Source);
        // Same code on a service without a declaration stays ISO.
        var iso = interpreter.NrcMeaning(0x11, 0x37);
        Assert.Equal(CatalogSources.Iso, iso.Source);
        Assert.Equal(UdsServiceDecoder.NrcName(0x37), iso.Text);
    }

    // ------------------------------------------------------------------- ENV

    private const string EnvDoc = """
        <ODX MODEL-VERSION="2.2.0">
          <DATA-OBJECT-PROP ID="U8"><SHORT-NAME>U8</SHORT-NAME>
            <DIAG-CODED-TYPE BASE-DATA-TYPE="A_UINT32"><BIT-LENGTH>8</BIT-LENGTH></DIAG-CODED-TYPE></DATA-OBJECT-PROP>
          <DTC ID="D1"><SHORT-NAME>P1</SHORT-NAME><TROUBLE-CODE>1193046</TROUBLE-CODE><TEXT>First</TEXT><LEVEL>2</LEVEL></DTC>
          <DTC ID="D2"><SHORT-NAME>P2</SHORT-NAME><TROUBLE-CODE>1193047</TROUBLE-CODE><TEXT>Second</TEXT></DTC>
          <ENV-DATA ID="E1"><SHORT-NAME>FrameA</SHORT-NAME><DTC-VALUES><DTC-VALUE>1193046</DTC-VALUE></DTC-VALUES>
            <PARAMS><PARAM><SHORT-NAME>Speed</SHORT-NAME><BYTE-POSITION>0</BYTE-POSITION><DOP-REF ID-REF="U8"/></PARAM></PARAMS></ENV-DATA>
          <ENV-DATA ID="E2"><SHORT-NAME>FrameB</SHORT-NAME><DTC-VALUES><DTC-VALUE>1193046</DTC-VALUE></DTC-VALUES>
            <PARAMS><PARAM><SHORT-NAME>Temp</SHORT-NAME><BYTE-POSITION>0</BYTE-POSITION><DOP-REF ID-REF="U8"/></PARAM></PARAMS></ENV-DATA>
          <ENV-DATA ID="E3"><SHORT-NAME>ExtendedAll</SHORT-NAME><ALL-VALUE/>
            <PARAMS><PARAM><SHORT-NAME>Count</SHORT-NAME><BYTE-POSITION>0</BYTE-POSITION><DOP-REF ID-REF="U8"/></PARAM></PARAMS></ENV-DATA>
        </ODX>
        """;

    private static DidCatalog Env() => Assert.Single(OdxCatalogReader.LoadFromDocuments([XDocument.Parse(EnvDoc)], "env.odx"));

    [Fact]
    public void TwoEnvironmentsPerDtc_AreSeparateRecords_NotOverlappingFields()
    {
        var dtc = Env().DtcDefinitions.Single(d => d.Code == 0x123456);
        var snapshots = dtc.Records.Where(r => r.Kind == DtcLayoutKind.Snapshot).ToArray();
        Assert.Equal(2, snapshots.Length);
        Assert.Equal(["Speed"], snapshots[0].Fields.Select(f => f.Name));
        Assert.Equal(["Temp"], snapshots[1].Fields.Select(f => f.Name));
        Assert.Equal([1, 2], snapshots.Select(r => r.RecordNumber));
        Assert.Equal(["Speed"], dtc.SnapshotFields.Select(f => f.Name));
    }

    [Fact]
    public void AllValueEnvironment_IsTheFallbackForDtcsWithoutOwnBlock()
    {
        var other = Env().DtcDefinitions.Single(d => d.Code == 0x123457);
        Assert.Equal(["Count"], Assert.Single(other.Records, r => r.Kind == DtcLayoutKind.Extended).Fields.Select(f => f.Name));
        Assert.DoesNotContain(other.Records, r => r.Kind == DtcLayoutKind.Snapshot);
    }

    [Fact]
    public void DtcSeverityLevel_IsCarried()
    {
        var catalog = Env();
        Assert.Equal("Level 2", catalog.DtcDefinitions.Single(d => d.Code == 0x123456).Severity);
        Assert.Equal(string.Empty, catalog.DtcDefinitions.Single(d => d.Code == 0x123457).Severity);
    }

    // ------------------------------------------------------- status mask / fault table

    private static FaultMemoryEntry Fault(int code, string ecu, byte status) => new(
        code, $"0x{code:X6}", "n", "d", ecu, 0, 1, 1, status, "s", false, null, []);

    [Fact]
    public void FaultTable_FlagsStatusBitsTheEcuNeverSupports()
    {
        var catalog = new CddBuilder().Ecu("ECU1").DtcWithRecords(0x010203, "P1", "Text", severity: "High", statusMask: 0x2F).Load();
        var rows = FaultMemoryTable.Build([Fault(0x010203, "ECU1", 0x09 | 0x40)], [catalog]);
        var row = Assert.Single(rows);
        Assert.Equal("High", row.DefinitionSeverity);
        Assert.Equal(0x2F, row.DefinitionStatusMask);
        Assert.Equal(["testNotCompletedThisOperationCycle"], row.UnsupportedStatusBits);
        Assert.Contains("testNotCompletedThisOperationCycle", FaultMemoryTable.ToCsv(rows));
    }

    [Fact]
    public void FaultTable_WithoutMask_OrWithoutCatalogs_FlagsNothing()
    {
        var catalog = new CddBuilder().Ecu("ECU1").DtcWithRecords(0x010203, "P1", "Text").Load();
        Assert.Empty(Assert.Single(FaultMemoryTable.Build([Fault(0x010203, "ECU1", 0xFF)], [catalog])).UnsupportedStatusBits);
        Assert.Empty(Assert.Single(FaultMemoryTable.Build([Fault(0x010203, "ECU1", 0xFF)])).UnsupportedStatusBits);
    }

    [Fact]
    public void FaultTable_DoesNotBorrowAnotherEcusDefinition()
    {
        var catalog = new CddBuilder().Ecu("OTHER").DtcWithRecords(0x010203, "P1", "Text", statusMask: 0x01).Load();
        var row = Assert.Single(FaultMemoryTable.Build([Fault(0x010203, "ECU1", 0xFF)], [catalog]));
        Assert.Null(row.DefinitionStatusMask);
        Assert.Empty(row.UnsupportedStatusBits);
    }

    [Fact]
    public void FaultTable_ListsDeclaredRecordLayouts()
    {
        var catalog = new CddBuilder().Ecu("ECU1").DtcWithRecordSets(0x010203, "P1",
            snapshots: [(1, [new CddField { Name = "A", Bits = 8 }]), (2, [new CddField { Name = "B", Bits = 8 }])],
            extended: [(0x10, [new CddField { Name = "C", Bits = 8 }])]).Load();
        Assert.Equal("S01 S02 E10", Assert.Single(FaultMemoryTable.Build([Fault(0x010203, "ECU1", 0)], [catalog])).DefinitionRecordLayouts);
    }

    // --------------------------------------------------------- interpreter facade

    private static DidCatalog Cdd() => new CddBuilder().Ecu("ECU1")
        .Did(0xF190, "Volt", bits: 16, unit: "V", factor: 0.5, offset: -10, longName: "Battery voltage")
        .Routine(0x0203, "SelfTest", "Self test")
        .Service("Unlock", 0x27, 1)
        .DtcWithRecordSets(0x010203, "P0203",
            snapshots: [(1, [new CddField { Name = "Speed", Bits = 8, Unit = "km/h" }]), (2, [new CddField { Name = "Temp", Bits = 8, Offset = -40, Factor = 1 }])])
        .Load();

    [Fact]
    public void Interpreter_NamesAndValues_AreTaggedWithTheirSource()
    {
        var interpreter = new CatalogUdsInterpreter([Cdd()]);
        var did = interpreter.DidName(0xF190, "ECU1");
        Assert.Equal("Volt", did.Text);
        Assert.Equal(CatalogSources.Cdd, did.Source);
        Assert.Equal("Volt [source: CDD]", did.Tagged);
        var value = Assert.Single(interpreter.DecodeDid(0xF190, [0x01, 0x90], "ECU1"));
        Assert.Equal(190, value.Numeric);
        Assert.Equal("V", value.Unit);
        Assert.Equal(CatalogSources.Cdd, value.Source);
        Assert.Equal("SelfTest", interpreter.RoutineName(0x0203, "ECU1").Text);
        Assert.Equal(CatalogSources.None, interpreter.RoutineName(0x0999, "ECU1").Source);
        Assert.Equal(CatalogSources.None, interpreter.DidName(0xF1FF, "ECU1").Source);
    }

    [Fact]
    public void Interpreter_DtcRecords_UseTheLayoutOfTheirRecordNumber()
    {
        var interpreter = new CatalogUdsInterpreter([Cdd()]);
        Assert.Equal("P0203", interpreter.DtcText(0x010203, "ECU1").Text);
        var speed = Assert.Single(interpreter.DecodeDtcRecord(0x010203, DtcLayoutKind.Snapshot, 1, [90], "ECU1"));
        Assert.Equal(90, speed.Numeric);
        Assert.Equal("km/h", speed.Unit);
        var temp = Assert.Single(interpreter.DecodeDtcRecord(0x010203, DtcLayoutKind.Snapshot, 2, [90], "ECU1"));
        Assert.Equal(50, temp.Numeric);
        Assert.Empty(interpreter.DecodeDtcRecord(0x010203, DtcLayoutKind.Snapshot, 9, [90], "ECU1"));
    }

    [Fact]
    public void Interpreter_ServiceSessionAndSecurityNames_PreferTheCatalogOverIso()
    {
        var catalog = new CddBuilder().Ecu("ECU1").Service("Session_Eol", 0x10, 0x40).Service("Unlock", 0x27, 1).Service("Key", 0x27, 2).Load();
        var interpreter = new CatalogUdsInterpreter([catalog]);
        Assert.Equal(CatalogSources.Iso, interpreter.ServiceName(0x22).Source);
        Assert.Equal("ReadDataByIdentifier", interpreter.ServiceName(0x22).Text);
        var unlock = interpreter.ServiceName(0x27, 1, "ECU1");
        Assert.Equal(CatalogSources.Cdd, unlock.Source);
        Assert.Equal("Unlock", unlock.Text);
        Assert.Equal(CatalogSources.Iso, interpreter.SessionName(0x03).Source);
        Assert.Equal("extendedDiagnosticSession", interpreter.SessionName(0x03).Text);
        Assert.Equal("Session_Eol", interpreter.SessionName(0x40, "ECU1").Text);
        Assert.Equal("Unlock", interpreter.SecurityLevelName(1, "ECU1").Text);
        Assert.Equal("Unlock", interpreter.SecurityLevelName(2, "ECU1").Text);
        Assert.Equal(CatalogSources.Iso, interpreter.SecurityLevelName(5).Source);
    }

    [Fact]
    public void Interpreter_NeverBorrowsAnotherEcusDefinition()
    {
        var interpreter = new CatalogUdsInterpreter([Cdd()]);
        Assert.Equal(CatalogSources.None, interpreter.DidName(0xF190, "OTHER_ECU").Source);
        Assert.Empty(interpreter.DecodeDid(0xF190, [0x01, 0x90], "OTHER_ECU"));
    }

    [Fact]
    public void Interpreter_ConflictingCatalogTexts_AreNotResolvedByLoadOrder()
    {
        var a = new CddBuilder().Ecu("ECU1").Routine(0x0300, "A", "Name one").Load();
        var b = new CddBuilder().Ecu("ECU1").Routine(0x0300, "B", "Name two").Load();
        Assert.Equal(CatalogSources.None, new CatalogUdsInterpreter([a, b]).RoutineName(0x0300, "ECU1").Source);
    }
}
