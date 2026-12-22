using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B6.B6TestSupport;

namespace RbgCanInsight.Tests.R3.B2;

/// <summary>R3-12. The CDD element names are a closed dialect proven by round trip; the cross-format test shows the CDD
/// and ODX readers feed the same model and therefore give the same findings.</summary>
public sealed class CddDeclaredNrcTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cdd-r3b2-" + Guid.NewGuid().ToString("N"));
    public CddDeclaredNrcTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private const string Xsi = "xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"";

    private static DidCatalog CddWithNrcs() => new CddBuilder().Ecu("SYN")
        .Did(0xF405, "Coolant")
        .Service("Unlock", 0x27, 1)
        .Nrc(0x22, 0x31, "Request out of range here")
        .Nrc(0x22, 0x33, "Other declared")
        .Nrc(null, 0x21, "Busy in this ECU")
        .Load();

    private DidCatalog OdxWithSameNrcs()
    {
        static string Param(string text, int code) =>
            $"<PARAM xsi:type=\"NRC-CONST\"><SHORT-NAME>n{code}</SHORT-NAME>" + (text.Length > 0 ? $"<LONG-NAME>{text}</LONG-NAME>" : "") +
            $"<CODED-VALUES><CODED-VALUE>{code}</CODED-VALUE></CODED-VALUES></PARAM>";
        var xml = $"<?xml version=\"1.0\"?><ODX MODEL-VERSION=\"2.2.0\" {Xsi}><BASE-VARIANT ID=\"BV\"><SHORT-NAME>SYN</SHORT-NAME>" +
            "<DIAG-COMMS><DIAG-SERVICE ID=\"S1\"><SHORT-NAME>Read</SHORT-NAME><REQUEST-REF ID-REF=\"R1\"/><NEG-RESPONSE-REFS><NEG-RESPONSE-REF ID-REF=\"N1\"/></NEG-RESPONSE-REFS></DIAG-SERVICE></DIAG-COMMS>" +
            "<REQUESTS><REQUEST ID=\"R1\"><PARAM SEMANTIC=\"SERVICE-ID\"><CODED-VALUE>34</CODED-VALUE><DIAG-CODED-TYPE><BIT-LENGTH>8</BIT-LENGTH></DIAG-CODED-TYPE></PARAM></REQUEST></REQUESTS>" +
            $"<NEG-RESPONSES><NEG-RESPONSE ID=\"N1\"><SHORT-NAME>N1</SHORT-NAME><PARAMS>{Param("Request out of range here", 0x31)}{Param("Other declared", 0x33)}</PARAMS></NEG-RESPONSE></NEG-RESPONSES>" +
            $"<GLOBAL-NEG-RESPONSES><GLOBAL-NEG-RESPONSE ID=\"G1\"><SHORT-NAME>G1</SHORT-NAME><PARAMS>{Param("Busy in this ECU", 0x21)}</PARAMS></GLOBAL-NEG-RESPONSE></GLOBAL-NEG-RESPONSES>" +
            "</BASE-VARIANT></ODX>";
        var path = Path.Combine(_dir, "syn.odx");
        File.WriteAllText(path, xml);
        return Assert.Single(DidCatalog.LoadAll(path));
    }

    [Fact]
    public void CddReaderFillsServiceSpecificAndGlobalDeclarations()
    {
        var catalog = CddWithNrcs();
        Assert.Equal(3, catalog.DeclaredNegativeResponses.Count);
        Assert.Contains(catalog.DeclaredNegativeResponses, d => d is { ServiceId: 0x22, Nrc: 0x31, Name: "Request out of range here" });
        Assert.Contains(catalog.DeclaredNegativeResponses, d => d is { ServiceId: 0x22, Nrc: 0x33, Name: "Other declared" });
        Assert.Contains(catalog.DeclaredNegativeResponses, d => d is { ServiceId: null, Nrc: 0x21, Name: "Busy in this ECU" });
    }

    [Fact]
    public void CddAndOdxDeclareTheSameModel()
    {
        var cdd = CddWithNrcs().DeclaredNegativeResponses;
        var odx = OdxWithSameNrcs().DeclaredNegativeResponses;
        Assert.Equal(odx.Select(d => (d.ServiceId, d.Nrc, d.Name)).ToArray(), cdd.Select(d => (d.ServiceId, d.Nrc, d.Name)).ToArray());
    }

    [Theory]
    [InlineData(0x31, false)]   // declared for 0x22
    [InlineData(0x21, false)]   // declared globally
    [InlineData(0x13, true)]    // not declared
    public void CddAndOdxGiveTheSameConformanceFindings(byte nrc, bool expectFinding)
    {
        var trace = new TraceBuilder().UdsNegative(Req, Resp, [0x22, 0xF4, 0x05], nrc);
        var fromCdd = Check(trace, CddWithNrcs());
        var fromOdx = Check(new TraceBuilder().UdsNegative(Req, Resp, [0x22, 0xF4, 0x05], nrc), OdxWithSameNrcs());
        var a = fromCdd.Findings.Where(f => f.RuleId == SpecConformanceChecker.NrcNotDeclared.Id).Select(f => (f.Identifier, f.Message)).ToArray();
        var b = fromOdx.Findings.Where(f => f.RuleId == SpecConformanceChecker.NrcNotDeclared.Id).Select(f => (f.Identifier, f.Message)).ToArray();
        Assert.Equal(b, a);
        Assert.Equal(expectFinding, a.Length == 1);
    }

    [Fact]
    public void NoNrcListMeansNoFindingNotAllUndeclared()
    {
        var catalog = new CddBuilder().Ecu("SYN").Did(0xF405, "Coolant").Load();
        Assert.Empty(catalog.DeclaredNegativeResponses);
        var report = Check(new TraceBuilder().UdsNegative(Req, Resp, [0x22, 0xF4, 0x05], 0x13), catalog);
        Assert.DoesNotContain(report.Findings, f => f.RuleId == SpecConformanceChecker.NrcNotDeclared.Id);
    }

    [Fact]
    public void InterpreterShowsTheDeclaredNameNextToTheIsoName()
    {
        var text = new CatalogUdsInterpreter([CddWithNrcs()]).NrcMeaning(0x22, 0x31, "SYN");
        Assert.Equal("CDD", text.Source);
        Assert.StartsWith("Request out of range here (", text.Text);
        Assert.Equal("ISO", new CatalogUdsInterpreter([CddWithNrcs()]).NrcMeaning(0x22, 0x13, "SYN").Source);
    }

    [Fact]
    public void NrcInsideAServiceWithUnknownSidIsNotPromotedToGlobal()
    {
        var catalog = new CddBuilder().Ecu("SYN").Did(0xF405, "Coolant")
            .RawXml("<PROTOCOLSERVICE id=\"_PBAD\"><QUAL>Bad</QUAL><REQ><CONSTCOMP id=\"_cb\" spec=\"sub\" bl=\"8\" v=\"1\"/></REQ><NRC v=\"19\"/></PROTOCOLSERVICE>")
            .Load();
        Assert.Empty(catalog.DeclaredNegativeResponses);
    }

    [Fact]
    public void MalformedCodesAreIgnored()
    {
        var catalog = new CddBuilder().Ecu("SYN").RawXml("<NRC v=\"300\"/><NRC v=\"abc\"/><NRC/>").Load();
        Assert.Empty(catalog.DeclaredNegativeResponses);
    }
}
