using RbgCanInsight.DiagData;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.Tests.R3.B5;

public sealed class CatalogDefinitionSheetsTests
{
    private static DiagnosticFieldDefinition Field(string name) =>
        new(name, name, "", 0, 8, "A_UINT8", "", null, null, 1, 0, false, "BIG_ENDIAN");

    [Fact]
    public void IoControlsAndRecordLayoutsGetTheirOwnSheets_AndAreOmittedWhenEmpty()
    {
        var io = new DiagnosticIoControl(0xF123, "Test output", "ECM", "fixture.cdd", [Field("State")], [Field("Mask")], [0x03]);
        var dtc = new DiagnosticTroubleCode(0x123456, "Test fault", "", "", "ECM", "fixture.cdd")
        {
            Records = [new DiagnosticDtcRecord(DtcLayoutKind.Snapshot, 1, true, [Field("Speed")])]
        };
        var catalog = new DidCatalog("fixture", "ECM", "fixture.cdd", [], [dtc]) { IoControls = [io] };

        var sheets = CatalogDefinitionExport.CreateDiagnosticSheets([catalog]);
        var ioSheet = Assert.Single(sheets, s => s.Name == "IO Controls");
        Assert.Contains("0xF123", ioSheet.Rows[0]);
        Assert.Contains("0x03", ioSheet.Rows[0]);
        var layouts = Assert.Single(sheets, s => s.Name == "DTC Record Layouts");
        Assert.Contains("record 0x01", layouts.Rows[0]);

        var plain = CatalogDefinitionExport.CreateDiagnosticSheets([new DidCatalog("fixture", "ECM", "fixture.cdd", [])]);
        Assert.DoesNotContain(plain, s => s.Name == "IO Controls" || s.Name == "DTC Record Layouts");
    }
}
