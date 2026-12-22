using RbgCanInsight.Analysis;
using Xunit;

namespace RbgCanInsight.Tests.R3.B1;

/// <summary>R3-06: internal-consistency self-check. A pass means the tables agree with each other, never that
/// they agree with the licensed standards.</summary>
public sealed class J1939LayoutSelfCheckTests
{
    [Fact]
    public void SelfCheck_ReportsNoInconsistency() => Assert.Empty(J1939LayoutSelfCheck.Run());

    [Fact]
    public void EveryDecoderFieldCarriesTheUnverifiedTag()
    {
        Assert.Contains("not verified", J1939MemoryAccessDecoders.LayoutNote);
        Assert.Equal(J1939MemoryAccessDecoders.LayoutNote, J1939ReadinessDecoders.LayoutNote);
        Assert.True(J1939ReadinessDecoders.TryDecodeDm26(new byte[8], out var d26));
        Assert.Contains("not verified", d26!.LayoutNote);
        Assert.True(J1939ReadinessDecoders.TryDecodeDm24([1, 0, 0, 1], out var d24));
        Assert.Contains("not verified", d24!.LayoutNote);
    }

    [Fact]
    public void LifecycleAndDecoderPgnsHaveOneSource()
    {
        Assert.Equal(J1939Catalog.Dm14Pgn, J1939MemoryAccessDecoders.Dm14Pgn);
        Assert.Equal("DM12", J1939Catalog.TryDescribe(J1939DiagnosticDecoder.Dm12Pgn)!.Acronym);
        Assert.Equal("DM4", J1939Catalog.TryDescribe(J1939DiagnosticDecoder.Dm4Pgn)!.Acronym);
    }
}
