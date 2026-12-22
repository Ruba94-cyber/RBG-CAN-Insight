using System.Text;
using RbgCanInsight.DiagData;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>C2: ECU variant auto-selection from identification evidence and catalog layering.</summary>
public sealed class VariantResolverTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "variant-" + Guid.NewGuid().ToString("N"));

    public VariantResolverTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static string Variant(string name, int idDid, string expected, int dataBits, string idServiceName = "ReadId") => $"""
        <ECU-VARIANT ID="L_{name}"><SHORT-NAME>{name}</SHORT-NAME>
          <DIAG-COMMS>
            {OdxBuilder.ReadService(idServiceName + name, idDid, "", "")}
            {OdxBuilder.ReadService("Data" + name, 0xF200,
                $"<PARAM SEMANTIC=\"DATA\"><SHORT-NAME>Value</SHORT-NAME><BYTE-POSITION>3</BYTE-POSITION><DOP-REF ID-REF=\"DOP_{name}\"/></PARAM>",
                $"<DATA-OBJECT-PROP ID=\"DOP_{name}\"><SHORT-NAME>Value</SHORT-NAME><COMPU-METHOD><CATEGORY>IDENTICAL</CATEGORY></COMPU-METHOD><DIAG-CODED-TYPE BASE-DATA-TYPE=\"A_UINT32\"><BIT-LENGTH>{dataBits}</BIT-LENGTH></DIAG-CODED-TYPE></DATA-OBJECT-PROP>")}
          </DIAG-COMMS>
          <ECU-VARIANT-PATTERNS><ECU-VARIANT-PATTERN><MATCHING-PARAMETERS><MATCHING-PARAMETER>
            <EXPECTED-VALUE>{expected}</EXPECTED-VALUE>
            <DIAG-COMM-SNREF SHORT-NAME="Read_{idServiceName}{name}"/>
            <OUT-PARAM-IF-SNREF SHORT-NAME="Value"/>
          </MATCHING-PARAMETER></MATCHING-PARAMETERS></ECU-VARIANT-PATTERN></ECU-VARIANT-PATTERNS>
        </ECU-VARIANT>
        """;

    private IReadOnlyList<DidCatalog> TwoVariants()
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".odx");
        File.WriteAllText(path, OdxBuilder.RawDocument(Variant("VarA", 0xF189, "SW_1.0", 8) + Variant("VarB", 0xF189, "SW_2.0", 16)));
        return DidCatalog.LoadAll(path);
    }

    private static ObservedDidData Ascii(int did, string text) => new(did, Encoding.ASCII.GetBytes(text));

    [Fact]
    public void PatternsAreReadFromTheEcuVariantPattern()
    {
        var catalogs = TwoVariants();
        var a = catalogs.Single(c => c.Ecu == "VarA");
        var match = Assert.Single(a.VariantMatches);
        Assert.Equal(0xF189, match.Did);
        Assert.Equal("SW_1.0", match.ExpectedValue);
        Assert.Equal("Value", match.ParameterName);
    }

    [Fact]
    public void ObservedIdentification_SelectsTheMatchingVariant()
    {
        var result = VariantResolver.Resolve(TwoVariants(), [Ascii(0xF189, "SW_2.0")]);
        Assert.Equal(VariantResolutionStatus.Resolved, result.Status);
        Assert.Equal("VarB", result.Selected!.Ecu);
    }

    [Fact]
    public void SelectedVariant_HasItsOwnDidLayout()
    {
        var catalogs = TwoVariants();
        var a = VariantResolver.Resolve(catalogs, [Ascii(0xF189, "SW_1.0")]).Selected!;
        var b = VariantResolver.Resolve(catalogs, [Ascii(0xF189, "SW_2.0")]).Selected!;
        Assert.Equal(8, a.Parameters.Single(p => p.Did == 0xF200).Fields[0].BitLength);
        Assert.Equal(16, b.Parameters.Single(p => p.Did == 0xF200).Fields[0].BitLength);
    }

    [Fact]
    public void NoIdentificationInTheTrace_SelectsNothing()
    {
        var result = VariantResolver.Resolve(TwoVariants(), []);
        Assert.Equal(VariantResolutionStatus.NoEvidence, result.Status);
        Assert.Null(result.Selected);
    }

    [Fact]
    public void UnrelatedDidObservation_SelectsNothing()
    {
        var result = VariantResolver.Resolve(TwoVariants(), [Ascii(0xF190, "VIN")]);
        Assert.Equal(VariantResolutionStatus.NoEvidence, result.Status);
    }

    [Fact]
    public void IdentificationMatchingNoVariant_IsNoMatch()
    {
        var result = VariantResolver.Resolve(TwoVariants(), [Ascii(0xF189, "SW_9.9")]);
        Assert.Equal(VariantResolutionStatus.NoMatch, result.Status);
        Assert.All(result.Candidates, c => Assert.Equal(1, c.Contradicted));
        Assert.Contains(result.Candidates[0].Reasons, r => r.Contains("expected"));
    }

    [Fact]
    public void LatestObservationWins()
    {
        var result = VariantResolver.Resolve(TwoVariants(), [Ascii(0xF189, "SW_1.0"), Ascii(0xF189, "SW_2.0")]);
        Assert.Equal("VarB", result.Selected!.Ecu);
    }

    [Fact]
    public void TwoVariantsWithTheSamePattern_AreReportedAmbiguous()
    {
        var path = Path.Combine(_dir, "amb.odx");
        File.WriteAllText(path, OdxBuilder.RawDocument(Variant("VarA", 0xF189, "SAME", 8) + Variant("VarB", 0xF189, "SAME", 16)));
        var result = VariantResolver.Resolve(DidCatalog.LoadAll(path), [Ascii(0xF189, "SAME")]);
        Assert.Equal(VariantResolutionStatus.Ambiguous, result.Status);
        Assert.Null(result.Selected);
        Assert.Contains("VarA", result.Explanation);
        Assert.Contains("VarB", result.Explanation);
    }

    [Fact]
    public void CatalogsWithoutPatterns_CannotBeSelected()
    {
        var catalogs = new[] { new CddBuilder().Ecu("A").Did(0xF001, "X").Load(), new CddBuilder().Ecu("B").Did(0xF001, "X").Load() };
        var result = VariantResolver.Resolve(catalogs, [Ascii(0xF189, "x")]);
        Assert.Equal(VariantResolutionStatus.NoPatterns, result.Status);
        Assert.Null(result.Selected);
    }

    [Fact]
    public void SingleCatalogWithoutPatterns_IsUsedAsIs()
    {
        var catalog = new CddBuilder().Ecu("Only").Did(0xF001, "X").Load();
        var result = VariantResolver.Resolve([catalog], []);
        Assert.Equal(VariantResolutionStatus.NoPatterns, result.Status);
        Assert.Same(catalog, result.Selected);
    }

    [Fact]
    public void ConditionWithUnknownService_IsNeverCountedAsSatisfied()
    {
        var path = Path.Combine(_dir, "unk.odx");
        File.WriteAllText(path, OdxBuilder.RawDocument(
            Variant("VarA", 0xF189, "SW_1.0", 8).Replace("SHORT-NAME=\"Read_ReadIdVarA\"", "SHORT-NAME=\"Read_DoesNotExist\"")));
        var catalog = Assert.Single(DidCatalog.LoadAll(path));
        Assert.Null(Assert.Single(catalog.VariantMatches).Did);
        var result = VariantResolver.Resolve([catalog], [Ascii(0xF189, "SW_1.0")]);
        Assert.NotEqual(VariantResolutionStatus.Resolved, result.Status);
        Assert.Equal(1, result.Candidates[0].Unverifiable);
    }

    // ------------------------------------------------------------ value comparison

    [Theory]
    [InlineData("SW_1.0", "SW_1.0", true)]
    [InlineData("SW_1.0", "sw_1.0", false)]
    [InlineData("SW_1.0", "SW_1.1", false)]
    public void AsciiComparison(string observed, string expected, bool match) =>
        Assert.Equal(match, VariantResolver.Matches(Encoding.ASCII.GetBytes(observed), expected));

    [Fact]
    public void AsciiPaddingIsIgnored() =>
        Assert.True(VariantResolver.Matches([.. "AB"u8, 0x00, 0x00, 0x20], "AB"));

    [Theory]
    [InlineData("0x0102", true)]
    [InlineData("01 02", true)]
    [InlineData("0102", false)] // looks decimal: compared numerically (102 != 258)
    [InlineData("258", true)]
    [InlineData("0x0103", false)]
    public void HexAndNumericComparison(string expected, bool match) =>
        Assert.Equal(match, VariantResolver.Matches([0x01, 0x02], expected));

    [Fact]
    public void EmptyExpectedValueNeverMatches() => Assert.False(VariantResolver.Matches([], ""));

    [Fact]
    public void NonPrintableDataFallsBackToHexDescription()
    {
        var catalogs = TwoVariants();
        var result = VariantResolver.Resolve(catalogs, [new ObservedDidData(0xF189, [0x01, 0xFF])]);
        Assert.Contains(result.Candidates[0].Reasons, r => r.Contains("01FF"));
    }

    // ------------------------------------------------------------ layering

    private static DidCatalog Cdd(string name, Action<CddBuilder> configure)
    {
        var builder = new CddBuilder().Ecu("E");
        configure(builder);
        return builder.Load() with { Name = name };
    }

    [Fact]
    public void Layering_HigherPriorityWinsAndLowerFillsGaps()
    {
        var high = Cdd("high", b => b.Did(0xF001, "HighName", 16));
        var low = Cdd("low", b => b.Did(0xF001, "LowName", 8).Did(0xF002, "OnlyLow"));
        var layered = CatalogLayering.Layer([high, low]);
        Assert.Equal([0xF001, 0xF002], layered.Catalog.Parameters.Select(p => p.Did));
        Assert.Equal("HighName", layered.Catalog.Parameters[0].Name);
        var conflict = Assert.Single(layered.Conflicts);
        Assert.Equal(LayerConflictKind.DidDefinition, conflict.Kind);
        Assert.Equal("high", conflict.Winner);
        Assert.Equal("low", conflict.Loser);
        Assert.Contains("HighName", conflict.Detail);
    }

    [Fact]
    public void Layering_IdenticalDefinitionsAreNotConflicts()
    {
        var a = Cdd("a", b => b.Did(0xF001, "Same", 16, "V", 0.1));
        var b2 = Cdd("b", b => b.Did(0xF001, "Same", 16, "V", 0.1));
        Assert.Empty(CatalogLayering.Layer([a, b2]).Conflicts);
    }

    [Fact]
    public void Layering_FieldLayoutDifferenceIsReported()
    {
        var a = Cdd("a", b => b.DidRecord(0xF001, "Rec", new CddField { Name = "A", Bits = 8 }, new CddField { Name = "B", Bits = 8 }));
        var c = Cdd("c", b => b.DidRecord(0xF001, "Rec", new CddField { Name = "A", Bits = 16 }, new CddField { Name = "B", Bits = 8 }));
        var conflict = Assert.Single(CatalogLayering.Layer([a, c]).Conflicts);
        Assert.Contains("field layout", conflict.Detail);
    }

    [Fact]
    public void Layering_DtcAndRoutineConflictsAreListed()
    {
        var a = Cdd("a", b => b.Dtc(0x010101, "X", "First").Routine(0x0201, "R1"));
        var c = Cdd("c", b => b.Dtc(0x010101, "X", "Second").Routine(0x0201, "R2").Dtc(0x020202, "Y"));
        var layered = CatalogLayering.Layer([a, c]);
        Assert.Contains(layered.Conflicts, x => x.Kind == LayerConflictKind.DtcDefinition);
        Assert.Contains(layered.Conflicts, x => x.Kind == LayerConflictKind.RoutineDefinition);
        Assert.Equal(2, layered.Catalog.DtcDefinitions.Count);
    }

    [Fact]
    public void Layering_SingleCatalogIsUnchanged()
    {
        var a = Cdd("a", b => b.Did(0xF001, "X"));
        var layered = CatalogLayering.Layer([a]);
        Assert.Empty(layered.Conflicts);
        Assert.Single(layered.Catalog.Parameters);
    }

    [Fact]
    public void Layering_RejectsEmptyInput() =>
        Assert.Throws<ArgumentException>(() => CatalogLayering.Layer([]));
}
