using RbgCanInsight.Analysis.E2E;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Query;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using Xunit;

namespace RbgCanInsight.Tests.R4.B;

/// <summary>R4-12 / R4-13: behaviour that must not change while warnings, dead fields and duplicated helpers are removed.</summary>
public sealed class SourceWarningRegressionTests
{
    [Theory]
    [InlineData(0, 8, 0x0)]
    [InlineData(1, 8, 0x1)]
    [InlineData(0x1F, 8, 0xF)]
    [InlineData(0x0A, 12, 0xA)]
    [InlineData(0xFFFF, 12, 0xF)]
    [InlineData(long.MaxValue, 8, 0xF)]
    public void E2eProtector_NibbleCounter_WritesOnlyTheLowFourBitsIntoTheChosenNibble(long counter, int bitOffset, int expectedNibble)
    {
        var config = new E2eConfig { Profile = E2eProfile.P01, CrcBitOffset = 0, CounterBitOffset = bitOffset, DataId = 0x123 };
        var payload = new byte[8];
        payload[1] = 0xA5; // the neighbouring nibble must survive
        var protectedPayload = E2eProtector.Protect(config, payload, counter);
        if (bitOffset % 8 == 0)
        {
            Assert.Equal(expectedNibble, protectedPayload[1] & 0x0F);
            Assert.Equal(0xA0, protectedPayload[1] & 0xF0);
        }
        else
        {
            Assert.Equal(expectedNibble, protectedPayload[1] >> 4);
            Assert.Equal(0x05, protectedPayload[1] & 0x0F);
        }
    }

    [Fact]
    public void E2eProtector_P05ByteCounter_WritesTheWholeByte()
    {
        var config = new E2eConfig { Profile = E2eProfile.P05, CrcBitOffset = 0, CounterBitOffset = 16, DataId = 0x1234 };
        Assert.Equal(0xAB, E2eProtector.Protect(config, new byte[8], 0x1AB)[2]);
    }

    [Fact]
    public void UdsTransactionAnalyzer_AnalyzeMessagesWithoutAddressingPrefixes_GradesRecognitionWithoutThrowing()
    {
        // AnalyzeMessages(messages) has no CAN frames, hence no detected prefixes (null); grading must treat that as "no prefix".
        var request = FuzzSupport.Message(0x7E0, [0x22, 0xF1, 0x90]);
        var response = FuzzSupport.Message(0x7E8, [0x62, 0xF1, 0x90, 0x01, 0x02], 1, 1);
        var transactions = UdsTransactionAnalyzer.AnalyzeMessages([request, response]);
        var transaction = Assert.Single(transactions);
        Assert.Equal(DiagnosticOutcome.Positive, transaction.Outcome);
        Assert.NotNull(transaction.Recognition);
        Assert.False(string.IsNullOrWhiteSpace(transaction.Recognition!.Reason));
        // An orphan and an unpaired request take the same code path.
        Assert.NotEmpty(UdsTransactionAnalyzer.AnalyzeMessages([request]));
        Assert.NotEmpty(UdsTransactionAnalyzer.AnalyzeMessages([response]));
    }

    [Fact]
    public void DiagnosticQuery_StillParsesAfterTheUnusedParserParameterWasRemoved()
    {
        var result = DiagnosticQuery.Parse("svc=22");
        Assert.Empty(result.Errors);
        Assert.NotNull(result.Query);
        Assert.NotEmpty(DiagnosticQuery.Parse("svc=").Errors);
    }

    [Fact]
    public void VehicleEventEvidence_KeepsOnlyValidDistinctIndicesInFirstSeenOrderAndCaps()
    {
        Assert.Equal([3, 0, 4], VehicleEventEvidence.ValidFrameIndices([3, -1, 0, 3, 5, 4, 99], 5));
        Assert.Equal([3, 0], VehicleEventEvidence.ValidFrameIndices([3, -1, 0, 3, 5, 4], 5, 2));
        Assert.Empty(VehicleEventEvidence.ValidFrameIndices([0, 1, 2], 0));
        Assert.Empty(VehicleEventEvidence.ValidFrameIndices([], 10));
    }
}
