using RbgCanInsight.Correlation;
using RbgCanInsight.Diagnostics;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>R2-23: the Trace "UDS" cell uses the loaded CDD/ODX names with source tags.</summary>
public sealed class UdsFrameInterpreterCatalogTests
{
    private static readonly CatalogUdsInterpreter Interpreter = new([DemoTraceTests.DemoCatalog()]);

    private static string? Describe(byte[] payload, bool catalog = true) =>
        UdsFrameInterpreter.Describe(payload, 0x7E0, isExtended: false, catalog: catalog ? Interpreter : null);

    [Fact]
    public void Did_IsNamedWithSourceTag()
    {
        var text = Describe([0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0]);
        Assert.Contains("DID 0xF190 (VehicleIdentificationNumber [source: CDD])", text);
    }

    [Fact]
    public void Session_Security_Routine_AndReset_UseCatalogNames()
    {
        Assert.Contains("ExtendedDiagnosticSession [source: CDD]", Describe([0x02, 0x10, 0x03, 0, 0, 0, 0, 0]));
        Assert.Contains("SecurityLevel1_RequestSeed [source: CDD]", Describe([0x02, 0x27, 0x01, 0, 0, 0, 0, 0]));
        Assert.Contains("routine 0xFF00 CheckProgrammingPreconditions [source: CDD]", Describe([0x04, 0x31, 0x01, 0xFF, 0x00, 0, 0, 0]));
        Assert.Contains("HardReset [source: CDD]", Describe([0x02, 0x11, 0x01, 0, 0, 0, 0, 0]));
    }

    [Fact]
    public void NegativeResponse_WithoutDeclarationKeepsTheIsoName()
    {
        var text = Describe([0x03, 0x7F, 0x31, 0x31, 0, 0, 0, 0]);
        Assert.Contains("requestOutOfRange", text);
        Assert.DoesNotContain("[source: ODX]", text);
    }

    [Fact]
    public void NegativeResponse_UsesTheNrcMeaningDeclaredForThatService()
    {
        var dir = Path.Combine(Path.GetTempPath(), "odx-trace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "nrc.odx");
            File.WriteAllText(path,
                "<?xml version=\"1.0\"?><ODX MODEL-VERSION=\"2.2.0\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><BASE-VARIANT ID=\"BV\"><SHORT-NAME>Synth</SHORT-NAME>" +
                "<DIAG-COMMS><DIAG-SERVICE ID=\"S1\"><SHORT-NAME>Unlock</SHORT-NAME><REQUEST-REF ID-REF=\"R1\"/><NEG-RESPONSE-REFS><NEG-RESPONSE-REF ID-REF=\"N1\"/></NEG-RESPONSE-REFS></DIAG-SERVICE></DIAG-COMMS>" +
                "<REQUESTS><REQUEST ID=\"R1\"><PARAM SEMANTIC=\"SERVICE-ID\"><CODED-VALUE>39</CODED-VALUE><DIAG-CODED-TYPE><BIT-LENGTH>8</BIT-LENGTH></DIAG-CODED-TYPE></PARAM></REQUEST></REQUESTS>" +
                "<NEG-RESPONSES><NEG-RESPONSE ID=\"N1\"><SHORT-NAME>N1</SHORT-NAME><PARAMS><PARAM xsi:type=\"NRC-CONST\"><SHORT-NAME>nrc</SHORT-NAME><LONG-NAME>Immobilizer locked out</LONG-NAME>" +
                "<CODED-VALUES><CODED-VALUE>0x37</CODED-VALUE></CODED-VALUES></PARAM></PARAMS></NEG-RESPONSE></NEG-RESPONSES></BASE-VARIANT></ODX>");
            var interpreter = new CatalogUdsInterpreter(RbgCanInsight.DiagData.DidCatalog.LoadAll(path));
            var text = UdsFrameInterpreter.Describe([0x03, 0x7F, 0x27, 0x37, 0, 0, 0, 0], 0x7E8, false, catalog: interpreter);
            Assert.Contains("Immobilizer locked out", text);
            Assert.Contains("requiredTimeDelayNotExpired", text);
            Assert.Contains("[source: ODX]", text);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void WithoutCatalog_TextIsUnchanged()
    {
        var plain = Describe([0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], catalog: false);
        Assert.DoesNotContain("source:", plain);
        Assert.Contains("0xF190", plain);
        Assert.DoesNotContain("source:", Describe([0x02, 0x10, 0x03, 0, 0, 0, 0, 0], catalog: false));
    }

    [Fact]
    public void UnknownCatalogItems_FallBackToTheBuiltInNames()
    {
        var text = Describe([0x03, 0x22, 0xF1, 0x87, 0, 0, 0, 0]);
        Assert.DoesNotContain("[source: CDD]", text);
        Assert.Contains("0xF187", text);
    }
}
