using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.R3.B2;

public sealed class DtcRecordNumberTests
{
    private static CddField F(string name) => new() { Name = name, Bits = 8 };

    private static IReadOnlyList<(int? No, IReadOnlyList<CddField> Fields)> Recs(params (int? No, CddField[] Fields)[] records) =>
        records.Select(r => (r.No, (IReadOnlyList<CddField>)r.Fields)).ToArray();

    private static DidCatalog Catalog(params (int? No, CddField[] Fields)[] snapshots) =>
        new CddBuilder().Ecu("E1").DtcWithRecordSets(0x123456, "DTC", snapshots: Recs(snapshots)).Load();

    [Fact]
    public void DeclaredNumbersMatchTraceRecordNumbers()
    {
        var catalog = Catalog((0x10, [F("A")]), (0x20, [F("B")]));
        var dtc = Assert.Single(catalog.DtcDefinitions);
        Assert.All(dtc.Records, r => Assert.True(r.NumberDeclared));
        Assert.Equal(["B"], dtc.FindRecord(DtcLayoutKind.Snapshot, 0x20)!.Fields.Select(f => f.Name));
        Assert.Null(dtc.FindRecord(DtcLayoutKind.Snapshot, 1));
        Assert.Equal("record 0x10", dtc.Records[0].Label);
        Assert.Equal("S10", dtc.Records[0].Key);
        Assert.True(dtc.HasDeclaredNumbers(DtcLayoutKind.Snapshot));
    }

    [Fact]
    public void OrdinalsAreLabelledAsPositionsAndNeverMatched()
    {
        var catalog = Catalog((null, [F("A")]), (null, [F("B")]));
        var dtc = Assert.Single(catalog.DtcDefinitions);
        Assert.Equal("record #2 (position, not declared)", dtc.Records[1].Label);
        Assert.Equal("S#2 (position)", dtc.Records[1].Key);
        Assert.Null(dtc.FindRecord(DtcLayoutKind.Snapshot, 1));
        Assert.False(dtc.HasDeclaredNumbers(DtcLayoutKind.Snapshot));
    }

    [Fact]
    public void InterpreterDoesNotUseAPositionAsATraceRecordNumber()
    {
        var catalog = Catalog((null, [F("A")]), (null, [F("B")]));
        var interpreter = new CatalogUdsInterpreter([catalog]);
        // Two undeclared layouts: ambiguous, stays raw whatever the trace record number is.
        Assert.Empty(interpreter.DecodeDtcRecord(0x123456, DtcLayoutKind.Snapshot, 1, [7], "E1"));
        Assert.Empty(interpreter.DecodeDtcRecord(0x123456, DtcLayoutKind.Snapshot, 2, [7], "E1"));
    }

    [Fact]
    public void SingleUndeclaredLayoutAppliesToAnyRecordNumber()
    {
        var catalog = Catalog((null, [F("A")]));
        var interpreter = new CatalogUdsInterpreter([catalog]);
        Assert.Single(interpreter.DecodeDtcRecord(0x123456, DtcLayoutKind.Snapshot, 5, [7], "E1"));
    }

    [Fact]
    public void DeclaredNumberMismatchStaysRaw()
    {
        var catalog = Catalog((0x10, [F("A")]));
        var interpreter = new CatalogUdsInterpreter([catalog]);
        Assert.Single(interpreter.DecodeDtcRecord(0x123456, DtcLayoutKind.Snapshot, 0x10, [7], "E1"));
        Assert.Empty(interpreter.DecodeDtcRecord(0x123456, DtcLayoutKind.Snapshot, 0x11, [7], "E1"));
    }

    [Fact]
    public void OdxMultipleUndeclaredBlocksReportPositionOnlyIssue()
    {
        var dtc = new DiagnosticTroubleCode(1, "D", "", "", "E1", "x.odx-d")
        {
            Records = [new(DtcLayoutKind.Snapshot, 1, false, []), new(DtcLayoutKind.Snapshot, 2, false, [])]
        };
        Assert.Null(dtc.FindRecord(DtcLayoutKind.Snapshot, 2));
        Assert.Equal(["S#1 (position)", "S#2 (position)"], dtc.Records.Select(r => r.Key).ToArray());
    }
}
