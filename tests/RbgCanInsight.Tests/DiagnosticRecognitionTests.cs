using RbgCanInsight.Diagnostics;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class DiagnosticRecognitionTests
{
    [Theory]
    [InlineData(0x18DA10F1u)]
    [InlineData(0x1CDA10F1u)]
    [InlineData(0x14DB33F1u)]
    [InlineData(0x18DB33F1u)]
    [InlineData(0x1CDAF110u)]
    [InlineData(0x00DA10F1u)]
    [InlineData(0x1EDAF1FAu)]
    public void ClassifyId_29BitAnyPriority_IsNormalFixed(uint id) =>
        Assert.Equal(RecognitionAddressing.NormalFixed, DiagnosticIdClassifier.ClassifyId(id, true));

    [Theory]
    [InlineData(0x700u)]
    [InlineData(0x7DFu)]
    [InlineData(0x7E0u)]
    [InlineData(0x7E8u)]
    [InlineData(0x7FFu)]
    public void ClassifyId_11Bit700Range_IsNormal(uint id) =>
        Assert.Equal(RecognitionAddressing.Normal, DiagnosticIdClassifier.ClassifyId(id, false));

    [Theory]
    [InlineData(0x0CF00400u)] // EEC1
    [InlineData(0x18FECA00u)] // DM1
    [InlineData(0x18EA00F1u)] // request PGN
    [InlineData(0x18DC10F1u)] // PF 0xDC is not diagnostic
    [InlineData(0x18D910F1u)]
    [InlineData(0x1CECFF00u)] // TP.CM
    public void ClassifyId_NonDiagnostic29Bit_IsNull(uint id) =>
        Assert.Null(DiagnosticIdClassifier.ClassifyId(id, true));

    [Theory]
    [InlineData(0x123u)]
    [InlineData(0x6FFu)]
    [InlineData(0x000u)]
    [InlineData(0x400u)]
    public void ClassifyId_NonDiagnostic11Bit_IsNull(uint id) =>
        Assert.Null(DiagnosticIdClassifier.ClassifyId(id, false));

    [Fact]
    public void ClassifyId_11BitValueInExtendedFrame_IsNotDiagnostic() =>
        Assert.Null(DiagnosticIdClassifier.ClassifyId(0x7E0u, true));

    [Fact]
    public void ClassifyId_29BitDaPatternInStandardFrame_IsNotDiagnostic() =>
        Assert.Null(DiagnosticIdClassifier.ClassifyId(0x18DA10F1u, false));

    [Theory]
    [InlineData(0x18DB33F1u, true)]
    [InlineData(0x1CDB33F1u, true)]
    [InlineData(0x18DA33F1u, false)]
    [InlineData(0x0CF00400u, false)]
    public void IsFunctional29Bit_DetectsPfDb(uint id, bool expected) =>
        Assert.Equal(expected, DiagnosticIdClassifier.IsFunctional29Bit(id));

    [Fact]
    public void ConfidenceOrdering_ConfirmedIsHighest()
    {
        Assert.True(RecognitionConfidence.Confirmed > RecognitionConfidence.Probable);
        Assert.True(RecognitionConfidence.Probable > RecognitionConfidence.Hypothetical);
    }
}
