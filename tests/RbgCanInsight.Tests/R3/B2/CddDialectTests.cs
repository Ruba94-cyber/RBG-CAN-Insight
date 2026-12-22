using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.R3.B2;

/// <summary>R3-11. The attribute names are a guess at CANdela dialects (not verifiable offline); these tests only prove
/// internal consistency: every accepted dialect gives identical physical values, unknown or ambiguous ones stay raw.</summary>
public sealed class CddDialectTests
{
    private const string Ecu = "SYNTH_ECU";
    private static readonly (double Lo, double Hi, double F, double O)[] Chain = [(0, 99, 1, 0), (100, 255, 2, -100)];
    private static readonly (double X, double Y)[] Points = [(0, 0), (100, 50), (200, 300)];

    private static DecodedUdsOperation Read(DidCatalog catalog, params byte[] data)
    {
        var request = new IsoTpMessage(0, 0x7E0, false, 0, 0, [0], [0x22, 0xF4, 0x00], true, "");
        var response = new IsoTpMessage(0, 0x7E8, false, 1, 1, [1], [0x62, 0xF4, 0x00, .. data], true, "");
        return UdsServiceDecoder.Decode(request, [response], [catalog], Ecu);
    }

    private static DidCatalog Load(CddField field) => new CddBuilder().Ecu(Ecu).DidRecord(0xF400, "D", field).Load();

    public static TheoryData<string, string> RangeNames => new()
    {
        { "lo", "hi" }, { "min", "max" }, { "low", "high" }, { "from", "to" }
    };

    [Theory]
    [MemberData(nameof(RangeNames))]
    public void EveryRangeDialectGivesTheSamePhysicalValues(string lo, string hi)
    {
        var catalog = Load(new CddField { Name = "P", Bits = 8, Segments = Chain, RangeAttrs = (lo, hi) });
        Assert.True(catalog.Parameters[0].Fields[0].SupportsPhysicalConversion);
        Assert.Equal(50, Read(catalog, 50).Values[0].NumericValue);
        Assert.Equal(100, Read(catalog, 100).Values[0].NumericValue);
        Assert.Equal(410, Read(catalog, 255).Values[0].NumericValue);
    }

    [Fact]
    public void AllRangeDialectsAreEquivalentToTheOriginalOne()
    {
        var reference = Load(new CddField { Name = "P", Bits = 8, Segments = Chain });
        foreach (var (lo, hi) in CddConversionDialects.Ranges)
        {
            var other = Load(new CddField { Name = "P", Bits = 8, Segments = Chain, RangeAttrs = (lo, hi) });
            for (var raw = 0; raw < 256; raw++)
                Assert.Equal(Read(reference, (byte)raw).Values[0].NumericValue, Read(other, (byte)raw).Values[0].NumericValue);
        }
    }

    [Fact]
    public void PointDialectsAreEquivalent()
    {
        var reference = Load(new CddField { Name = "T", Bits = 8, Points = Points });
        var other = Load(new CddField { Name = "T", Bits = 8, Points = Points, PointAttrs = ("in", "out") });
        Assert.Equal(25, Read(other, 50).Values[0].NumericValue);
        for (var raw = 0; raw < 256; raw++)
            Assert.Equal(Read(reference, (byte)raw).Values[0].NumericValue, Read(other, (byte)raw).Values[0].NumericValue);
    }

    [Fact]
    public void UnknownRangeDialectStaysRawAndNamesTheAttributesSeen()
    {
        var catalog = Load(new CddField { Name = "P", Bits = 8, Segments = Chain, RangeAttrs = ("begin", "end") });
        var did = catalog.Parameters[0];
        Assert.False(did.Fields[0].SupportsPhysicalConversion);
        var issue = Assert.Single(did.EngineeringIssues, i => i.Contains("validity range"));
        Assert.Contains("begin", issue);
        Assert.Contains("end", issue);
        Assert.Null(Read(catalog, 50).Values[0].NumericValue);
    }

    [Fact]
    public void ConflictingDialectsOnOneSegmentAreAmbiguousAndStayRaw()
    {
        var catalog = Load(new CddField { Name = "P", Bits = 8, Segments = Chain, AmbiguousRange = true });
        var did = catalog.Parameters[0];
        Assert.False(did.Fields[0].SupportsPhysicalConversion);
        Assert.Contains(did.EngineeringIssues, i => i.Contains("several dialects"));
        Assert.Null(Read(catalog, 50).Values[0].NumericValue);
    }

    [Fact]
    public void MixedDialectsInOneChainStayRaw()
    {
        var catalog = Load(new CddField { Name = "P", Bits = 8, Segments = Chain, SecondRangeAttrs = ("min", "max") });
        var did = catalog.Parameters[0];
        Assert.False(did.Fields[0].SupportsPhysicalConversion);
        Assert.Contains(did.EngineeringIssues, i => i.Contains("mixes range dialects") && i.Contains("lo") && i.Contains("min"));
    }

    [Fact]
    public void UnknownPointDialectIsNotAnInterpolationTable()
    {
        var catalog = Load(new CddField { Name = "T", Bits = 8, Points = Points, PointAttrs = ("u", "v") });
        Assert.Null(Read(catalog, 50).Values[0].NumericValue);
    }

    [Fact]
    public void OverlapStaysRawInEveryDialect()
    {
        foreach (var (lo, hi) in CddConversionDialects.Ranges)
        {
            var catalog = Load(new CddField { Name = "P", Bits = 8, Segments = [(0, 50, 1, 0), (40, 255, 1, 0)], RangeAttrs = (lo, hi) });
            Assert.False(catalog.Parameters[0].Fields[0].SupportsPhysicalConversion);
        }
    }

    [Fact]
    public void LinearSingleCompIsUnaffected()
    {
        var catalog = Load(new CddField { Name = "L", Bits = 8, Factor = 0.5, Offset = 1 });
        Assert.Equal(11, Read(catalog, 20).Values[0].NumericValue);
    }
}

/// <summary>Test-side copy of the accepted dialect list (the production list is internal); a mismatch makes the
/// equivalence test above fail rather than silently pass.</summary>
internal static class CddConversionDialects
{
    public static readonly (string Lo, string Hi)[] Ranges = [("lo", "hi"), ("min", "max"), ("low", "high"), ("from", "to")];
}
