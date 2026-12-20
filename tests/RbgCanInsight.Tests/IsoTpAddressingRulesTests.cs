using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class IsoTpAddressingRulesTests
{
    [Fact]
    public void DecodeFixed_PhysicalAndFunctional()
    {
        var physical = IsoTpAddressingRules.TryDecodeFixed(0x18DA10F1, true);
        Assert.Equal(new IsoTpFixedAddress(6, false, false, 0x10, 0xF1), physical);
        var functional = IsoTpAddressingRules.TryDecodeFixed(0x18DB33F1, true);
        Assert.Equal(new IsoTpFixedAddress(6, true, false, 0x33, 0xF1), functional);
        Assert.Equal(7, IsoTpAddressingRules.TryDecodeFixed(0x1CDA10F1, true)!.Value.Priority);
    }

    [Fact]
    public void DecodeFixed_MixedAndNonDiagnostic()
    {
        Assert.True(IsoTpAddressingRules.TryDecodeFixed(0x18CE10F1, true)!.Value.IsMixed);
        var cd = IsoTpAddressingRules.TryDecodeFixed(0x18CD10F1, true)!.Value;
        Assert.True(cd.IsMixed);
        Assert.True(cd.IsFunctional);
        Assert.Null(IsoTpAddressingRules.TryDecodeFixed(0x18FEF100, true));
        Assert.Null(IsoTpAddressingRules.TryDecodeFixed(0x7DA, false));
    }

    [Theory]
    [InlineData(0x7E0u, false, 0, RecognitionAddressing.Normal)]
    [InlineData(0x6A1u, false, 1, RecognitionAddressing.Extended)]
    [InlineData(0x18DA10F1u, true, 0, RecognitionAddressing.NormalFixed)]
    [InlineData(0x18DB33F1u, true, 0, RecognitionAddressing.NormalFixed)]
    [InlineData(0x18CE10F1u, true, 1, RecognitionAddressing.Mixed)]
    [InlineData(0x12345678u, true, 0, RecognitionAddressing.Normal)]
    [InlineData(0x12345678u, true, 1, RecognitionAddressing.Extended)]
    public void Classify_ByIdentifierAndPrefix(uint id, bool ext, int prefix, RecognitionAddressing expected) =>
        Assert.Equal(expected, IsoTpAddressingRules.Classify(id, ext, prefix));

    [Theory]
    [InlineData(0x7DFu, true)]
    [InlineData(0x7E0u, false)]
    public void FunctionalRequest_11Bit(uint id, bool expected) =>
        Assert.Equal(expected, IsoTpAddressingRules.IsFunctionalRequest(id, false));

    [Theory]
    [InlineData(0x18DB33F1u, true)]
    [InlineData(0x18DA33F1u, false)]
    public void FunctionalRequest_29Bit(uint id, bool expected) =>
        Assert.Equal(expected, IsoTpAddressingRules.IsFunctionalRequest(id, true));

    [Theory]
    [InlineData(0x7E0u, 0x7E8u, true)]
    [InlineData(0x7E3u, 0x7EBu, true)]
    [InlineData(0x7E3u, 0x7E8u, false)]
    [InlineData(0x7DFu, 0x7E8u, true)]
    [InlineData(0x7DFu, 0x7EFu, true)]
    [InlineData(0x7DFu, 0x7F0u, false)]
    [InlineData(0x7DFu, 0x7DFu, false)]
    [InlineData(0x123u, 0x12Bu, false)]
    public void ResponseId_11Bit(uint request, uint response, bool expected) =>
        Assert.Equal(expected, IsoTpAddressingRules.IsResponseIdFor(request, response, false));

    [Theory]
    [InlineData(0x18DA10F1u, 0x18DAF110u, true)]
    [InlineData(0x18DA10F1u, 0x18DAF120u, false)]
    [InlineData(0x18DA10F1u, 0x18DA10F1u, false)]
    [InlineData(0x18DB33F1u, 0x18DAF110u, true)]
    [InlineData(0x18DB33F1u, 0x18DAF1FFu, true)]
    [InlineData(0x18DB33F1u, 0x18DAF210u, false)]
    [InlineData(0x18DB33F1u, 0x18DB33F1u, false)]
    [InlineData(0x18DA10F1u, 0x18CEF110u, false)]
    public void ResponseId_29BitFixed(uint request, uint response, bool expected) =>
        Assert.Equal(expected, IsoTpAddressingRules.IsResponseIdFor(request, response, true));

    [Fact]
    public void ClassifyAll_UsesTraceEvidenceForPrefixes()
    {
        var b = new TraceBuilder();
        for (var i = 0; i < 3; i++)
        {
            b.Frame(0x6F1, [0xF1, 0x03, 0x22, 0xF1, 0x90, 0, 0, 0]).Advance(10);
            b.Frame(0x6F1, [0xF1, 0x03, 0x22, 0xF1, 0x8C, 0, 0, 0]).Advance(10);
        }
        b.Frame(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0]).Advance(10);
        b.Frame(0x18DA10F1, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], extended: true).Advance(10);
        var map = IsoTpAddressingRules.ClassifyAll(b.ToFrames());
        Assert.Equal(RecognitionAddressing.Extended, map[(0, 0x6F1, false)]);
        Assert.Equal(RecognitionAddressing.Normal, map[(0, 0x7E0, false)]);
        Assert.Equal(RecognitionAddressing.NormalFixed, map[(0, 0x18DA10F1, true)]);
    }
}
