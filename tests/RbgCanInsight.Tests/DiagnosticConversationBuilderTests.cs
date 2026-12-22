using RbgCanInsight.Analysis;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class DiagnosticConversationBuilderTests
{
    private static CanFrame Std(uint id, byte[] data, long ms) => new(0, id, data, ms * 1_000_000, CanFrameFlags.None);
    private static CanFrame Ext(uint id, byte[] data, long ms) => new(0, id, data, ms * 1_000_000, CanFrameFlags.Extended);

    private static IReadOnlyList<DiagnosticConversation> Build(IReadOnlyList<CanFrame> frames) =>
        DiagnosticConversationBuilder.Build(frames, UdsTransactionAnalyzer.Analyze(frames));

    // SPN 110, FMI 3, occurrence 1; MIL lamp on.
    private static readonly byte[] Dm1OneDtc = [0x40, 0xFF, 0x6E, 0x00, 0x03, 0x01, 0xFF, 0xFF];
    private static readonly byte[] Dm1NoDtc = [0x00, 0xFF, 0x00, 0x00, 0x00, 0x00, 0xFF, 0xFF];

    private static byte[] Dm1ThreeDtcs() =>
    [
        0x40, 0xFF,
        0x6E, 0x00, 0x03, 0x01,
        0x5C, 0x00, 0x04, 0x02,
        0x10, 0x01, 0x05, 0x03
    ];

    private static IEnumerable<CanFrame> Bam(byte sa, ushort pgn, byte[] payload, long startMs, long seqBase = 0)
    {
        var packets = (payload.Length + 6) / 7;
        yield return Ext(0x1CECFF00u | sa,
            [32, (byte)(payload.Length & 0xFF), (byte)(payload.Length >> 8), (byte)packets, 0xFF,
                (byte)(pgn & 0xFF), (byte)(pgn >> 8), 0x00], startMs);
        for (var n = 1; n <= packets; n++)
        {
            var d = new byte[8];
            Array.Fill(d, (byte)0xFF);
            d[0] = (byte)n;
            for (var i = 0; i < 7 && (n - 1) * 7 + i < payload.Length; i++) d[i + 1] = payload[(n - 1) * 7 + i];
            yield return Ext(0x1CEBFF00u | sa, d, startMs + n * 50);
        }
    }

    // ---------------------------------------------------------------- J1939

    [Fact]
    public void Dm1SingleFrame_ProducesOneJ1939Conversation()
    {
        var c = Assert.Single(Build([Ext(0x18FECA00, Dm1OneDtc, 0)]));
        Assert.Equal(RecognitionProtocol.J1939Dm, c.Protocol);
        Assert.Equal(RecognitionAddressing.J1939, c.Recognition.Addressing);
        Assert.Equal(RecognitionConfidence.Confirmed, c.Recognition.Confidence);
        Assert.Equal("PGN 0xFECA is J1939 DM1", c.Recognition.Reason);
        Assert.Contains("DM1: 1 active DTC(s)", c.Subject);
        Assert.Contains("SPN 110 FMI 3", c.Subject);
        Assert.Contains("MIL on", c.Subject);
        Assert.Equal("OK", c.OutcomeText);
        Assert.Equal("SA 0x00", c.Ecu);
        Assert.True(c.HasDtc);
        Assert.Equal([0], c.FrameIndices);
    }

    [Fact]
    public void Dm1ZeroDtcs_IsNoActiveDtcs()
    {
        var c = Assert.Single(Build([Ext(0x18FECA17, Dm1NoDtc, 0)]));
        Assert.Equal("DM1: No active DTCs", c.Subject);
        Assert.False(c.HasDtc);
        Assert.Equal("SA 0x17", c.Ecu);
    }

    [Fact]
    public void Dm2_IsLabelledPreviouslyActive()
    {
        var c = Assert.Single(Build([Ext(0x18FECB00, Dm1OneDtc, 0)]));
        Assert.Contains("DM2: 1 previously active DTC(s)", c.Subject);
        Assert.Equal("PGN 0xFECB is J1939 DM2", c.Recognition.Reason);
    }

    [Theory]
    [InlineData(0x0CFECA00u)]
    [InlineData(0x1CFECA00u)]
    [InlineData(0x18FECA80u)]
    public void Dm1_AnyPriorityAndSourceAddress_IsRecognised(uint id) =>
        Assert.Single(Build([Ext(id, Dm1OneDtc, 0)]));

    [Fact]
    public void Dm1ViaBam_ProducesOneConversationWithAllDtcs()
    {
        var frames = Bam(0x00, 0xFECA, Dm1ThreeDtcs(), 0).ToList();
        var c = Assert.Single(Build(frames));
        Assert.Equal(RecognitionProtocol.J1939Dm, c.Protocol);
        Assert.Contains("3 active DTC(s)", c.Subject);
        Assert.Contains("SPN 110 FMI 3", c.Subject);
        Assert.Contains("SPN 92 FMI 4", c.Subject);
        Assert.Contains("SPN 272 FMI 5", c.Subject);
        Assert.Equal(frames.Count, c.FrameIndices.Count);
    }

    [Fact]
    public void Dm2ViaBam_IsRecognised()
    {
        var c = Assert.Single(Build(Bam(0x03, 0xFECB, Dm1ThreeDtcs(), 0).ToList()));
        Assert.Contains("DM2: 3 previously active DTC(s)", c.Subject);
        Assert.Equal("SA 0x03", c.Ecu);
    }

    [Fact]
    public void IncompleteBam_IsMalformedNotInvented()
    {
        var frames = Bam(0x00, 0xFECA, Dm1ThreeDtcs(), 0).ToList();
        frames.RemoveAt(2); // drop one TP.DT
        var c = Assert.Single(Build(frames));
        Assert.Equal("Malformed", c.OutcomeText);
        Assert.Equal(ConversationOutcomeKind.Malformed, c.OutcomeKind);
        Assert.DoesNotContain("SPN", c.Subject);
    }

    [Fact]
    public void NonDiagnosticBam_IsIgnored()
    {
        // BAM for PGN 0xFEEC (vehicle identification), not DM1/DM2.
        Assert.Empty(Build(Bam(0x00, 0xFEEC, new byte[20], 0).ToList()));
    }

    [Fact]
    public void RepeatedIdenticalDm1_IsCollapsedWithCount()
    {
        var frames = Enumerable.Range(0, 5).Select(i => Ext(0x18FECA00, Dm1OneDtc, i * 1000L)).ToList();
        var c = Assert.Single(Build(frames));
        Assert.Contains("repeated 5\u00d7", c.Subject);
    }

    [Fact]
    public void ChangedDm1_ProducesNewConversation()
    {
        var frames = new List<CanFrame>
        {
            Ext(0x18FECA00, Dm1NoDtc, 0), Ext(0x18FECA00, Dm1NoDtc, 1000),
            Ext(0x18FECA00, Dm1OneDtc, 2000), Ext(0x18FECA00, Dm1NoDtc, 3000)
        };
        var result = Build(frames);
        Assert.Equal(3, result.Count);
        Assert.Contains("No active DTCs", result[0].Subject);
        Assert.Contains("1 active DTC(s)", result[1].Subject);
        Assert.Contains("No active DTCs", result[2].Subject);
    }

    [Fact]
    public void Dm1FromTwoEcus_AreSeparateConversations()
    {
        var result = Build([Ext(0x18FECA00, Dm1OneDtc, 0), Ext(0x18FECA0B, Dm1OneDtc, 1)]);
        Assert.Equal(2, result.Count);
        Assert.Equal(new[] { "SA 0x00", "SA 0x0B" }, result.Select(c => c.Ecu));
    }

    [Fact]
    public void Dm1WithUndecodablePayload_IsMalformed()
    {
        var c = Assert.Single(Build([Ext(0x18FECA00, [0x00, 0xFF, 0x6E, 0x00, 0x03, 0x01, 0x12, 0x34], 0)]));
        Assert.Equal("Malformed", c.OutcomeText);
    }

    [Fact]
    public void J1939NonDm1Traffic_IsNotRecognised()
    {
        var frames = new[]
        {
            Ext(0x0CF00400, [1, 2, 3, 4, 5, 6, 7, 8], 0),
            Ext(0x18FEF100, [1, 2, 3, 4, 5, 6, 7, 8], 1),
            Ext(0x18EEFF00, [1, 2, 3, 4, 5, 6, 7, 8], 2)
        };
        Assert.Empty(Build(frames));
    }

    [Fact]
    public void Dm1PgnOnStandardFrame_IsNotJ1939()
    {
        Assert.Empty(Build([Std(0x6CA, Dm1OneDtc, 0)]));
    }

    // ---------------------------------------------------------------- OBD

    [Fact]
    public void ObdEngineSpeed_ProducesObdConversation()
    {
        var frames = new[]
        {
            Std(0x7DF, [0x02, 0x01, 0x0C, 0, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x04, 0x41, 0x0C, 0x1A, 0xF8, 0, 0, 0], 5)
        };
        var c = Assert.Single(Build(frames));
        Assert.Equal(RecognitionProtocol.Obd, c.Protocol);
        Assert.Contains("Engine speed", c.Subject);
        Assert.Contains("1726", c.Subject);
        Assert.Equal("OK", c.OutcomeText);
        Assert.Equal("ECU 0", c.Ecu);
        Assert.Equal(RecognitionConfidence.Confirmed, c.Recognition.Confidence);
        Assert.Equal(RecognitionAddressing.Normal, c.Recognition.Addressing);
        Assert.Equal(2, c.FrameIndices.Count);
    }

    [Fact]
    public void ObdRequest_IsNotAlsoListedAsUds()
    {
        var frames = new[]
        {
            Std(0x7DF, [0x02, 0x01, 0x0C, 0, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x04, 0x41, 0x0C, 0x1A, 0xF8, 0, 0, 0], 5)
        };
        Assert.DoesNotContain(Build(frames), c => c.Protocol == RecognitionProtocol.Uds);
    }

    [Fact]
    public void ObdUnanswered_IsNoResponse()
    {
        var c = Assert.Single(Build([Std(0x7DF, [0x02, 0x01, 0x0C, 0, 0, 0, 0, 0], 0)]));
        Assert.Equal("No response", c.OutcomeText);
        Assert.Equal(ConversationOutcomeKind.NoResponse, c.OutcomeKind);
    }

    [Fact]
    public void ObdMode03StoredDtcs_ListsCodesAndIsDtc()
    {
        var frames = new[]
        {
            Std(0x7DF, [0x01, 0x03, 0, 0, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x04, 0x43, 0x01, 0x01, 0x33, 0, 0, 0], 5)
        };
        var c = Assert.Single(Build(frames));
        Assert.Equal(RecognitionProtocol.Obd, c.Protocol);
        Assert.True(c.HasDtc);
        Assert.Contains("DTC", c.Subject);
    }

    [Fact]
    public void Obd29Bit_IsNormalFixedAddressing()
    {
        var frames = new[]
        {
            Ext(0x18DB33F1, [0x02, 0x01, 0x0C, 0, 0, 0, 0, 0], 0),
            Ext(0x18DAF110, [0x04, 0x41, 0x0C, 0x1A, 0xF8, 0, 0, 0], 5)
        };
        var c = Assert.Single(Build(frames));
        Assert.Equal(RecognitionProtocol.Obd, c.Protocol);
        Assert.Equal(RecognitionAddressing.NormalFixed, c.Recognition.Addressing);
        Assert.Equal("0x10", c.Ecu);
    }

    [Fact]
    public void ObdNegativeResponse_CarriesNrc()
    {
        var frames = new[]
        {
            Std(0x7E0, [0x02, 0x01, 0xFF, 0, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x03, 0x7F, 0x01, 0x12, 0, 0, 0, 0], 5)
        };
        var c = Assert.Single(Build(frames));
        Assert.Equal(ConversationOutcomeKind.Negative, c.OutcomeKind);
        Assert.Equal((byte)0x12, c.NegativeResponseCode);
    }

    // ---------------------------------------------------------------- UDS passthrough

    [Fact]
    public void UdsPositive_PassesThroughWithRecognition()
    {
        var frames = new[]
        {
            Std(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x05, 0x62, 0xF1, 0x90, 0x41, 0x42, 0, 0], 5)
        };
        var c = Assert.Single(Build(frames));
        Assert.Equal(RecognitionProtocol.Uds, c.Protocol);
        Assert.Equal("OK", c.OutcomeText);
        Assert.NotNull(c.Transaction);
        Assert.Equal(RecognitionConfidence.Confirmed, c.Recognition.Confidence);
        Assert.Contains("F190", c.Subject, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(c.Transaction!.Recognition, c.Recognition);
    }

    [Fact]
    public void UdsNegative_Nrc0x31_IsRequestOutOfRange()
    {
        var frames = new[]
        {
            Std(0x7E0, [0x04, 0x31, 0x01, 0xFF, 0x00, 0, 0, 0], 0),
            Std(0x7E8, [0x03, 0x7F, 0x31, 0x31, 0, 0, 0, 0], 5)
        };
        var c = Assert.Single(Build(frames));
        Assert.Equal("Negative: requestOutOfRange", c.OutcomeText);
        Assert.Equal((byte)0x31, c.NegativeResponseCode);
        Assert.Equal("requestOutOfRange", c.NegativeResponseName);
        Assert.Equal(ConversationOutcomeKind.Negative, c.OutcomeKind);
    }

    [Fact]
    public void UdsResponsePendingThenPositive_IsOk()
    {
        var frames = new[]
        {
            Std(0x7E0, [0x04, 0x31, 0x01, 0xFF, 0x00, 0, 0, 0], 0),
            Std(0x7E8, [0x03, 0x7F, 0x31, 0x78, 0, 0, 0, 0], 10),
            Std(0x7E8, [0x03, 0x7F, 0x31, 0x78, 0, 0, 0, 0], 1000),
            Std(0x7E8, [0x05, 0x71, 0x01, 0xFF, 0x00, 0x00, 0, 0], 2000)
        };
        var c = Assert.Single(Build(frames));
        Assert.Equal("OK", c.OutcomeText);
        Assert.Null(c.NegativeResponseCode);
        Assert.Equal(4, c.FrameIndices.Count);
    }

    [Fact]
    public void UdsUnanswered_IsNoResponse()
    {
        var c = Assert.Single(Build([Std(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0)]));
        Assert.Equal("No response", c.OutcomeText);
        Assert.Equal(ConversationOutcomeKind.NoResponse, c.OutcomeKind);
    }

    [Fact]
    public void UdsOrphanNegative_ExposesNrcWithoutTextParsing()
    {
        var c = Assert.Single(Build([Std(0x7E8, [0x03, 0x7F, 0x22, 0x31, 0, 0, 0, 0], 0)]));
        Assert.Equal(ConversationOutcomeKind.Orphan, c.OutcomeKind);
        Assert.Equal("Orphan response (negative: requestOutOfRange, no request seen)", c.OutcomeText);
        Assert.Equal((byte)0x31, c.NegativeResponseCode);
        Assert.Equal("requestOutOfRange", c.NegativeResponseName);
    }

    [Fact]
    public void UdsOrphanPositive_HasNoNrc()
    {
        var c = Assert.Single(Build([Std(0x7E8, [0x05, 0x62, 0xF1, 0x90, 0x41, 0x42, 0, 0], 0)]));
        Assert.Equal("Orphan response (no request seen)", c.OutcomeText);
        Assert.Null(c.NegativeResponseCode);
        Assert.Null(c.NegativeResponseName);
    }

    [Fact]
    public void UdsOrphanResponsePendingOnly_DoesNotInventNrc()
    {
        var c = Assert.Single(Build([Std(0x7E8, [0x03, 0x7F, 0x22, 0x78, 0, 0, 0, 0], 0)]));
        Assert.Equal(ConversationOutcomeKind.Orphan, c.OutcomeKind);
        Assert.Null(c.NegativeResponseCode);
    }

    [Fact]
    public void UdsMultiFrameResponse_KeepsAllFrameIndices()
    {
        var frames = new[]
        {
            Std(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x10, 0x14, 0x62, 0xF1, 0x90, 0x44, 0x45, 0x4D], 5),
            Std(0x7E0, [0x30, 0x00, 0x00, 0, 0, 0, 0, 0], 6),
            Std(0x7E8, [0x21, 0x4F, 0x56, 0x49, 0x4E, 0x30, 0x30, 0x30], 8),
            Std(0x7E8, [0x22, 0x30, 0x30, 0x30, 0x30, 0x30, 0x31, 0xAA], 10)
        };
        var c = Assert.Single(Build(frames));
        Assert.Equal("OK", c.OutcomeText);
        Assert.Equal([0, 1, 2, 3, 4], c.FrameIndices);
    }

    [Fact]
    public void UdsReadDtc_ShowsDtcCodeAndFlag()
    {
        var frames = new[]
        {
            Std(0x7E0, [0x03, 0x19, 0x02, 0xFF, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x07, 0x59, 0x02, 0xFF, 0x12, 0x34, 0x56, 0x09], 5)
        };
        var c = Assert.Single(Build(frames));
        Assert.True(c.HasDtc);
        Assert.Contains("1 DTC(s)", c.Subject);
    }

    [Fact]
    public void UdsMalformedTransport_IsMalformed()
    {
        var frames = new[]
        {
            Std(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x10, 0x14, 0x62, 0xF1, 0x90, 0x44, 0x45, 0x4D], 5),
            Std(0x7E8, [0x23, 0x4F, 0x56, 0x49, 0x4E, 0x30, 0x30, 0x30], 8) // wrong sequence number
        };
        var result = Build(frames);
        Assert.Contains(result, c => c.OutcomeKind == ConversationOutcomeKind.Malformed);
    }

    // ---------------------------------------------------------------- mixed / generic

    [Fact]
    public void MixedProtocols_AreSortedByTimeWithSequentialNumbers()
    {
        var frames = new[]
        {
            Ext(0x18FECA00, Dm1OneDtc, 30),
            Std(0x7DF, [0x02, 0x01, 0x0C, 0, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x04, 0x41, 0x0C, 0x1A, 0xF8, 0, 0, 0], 5),
            Std(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 10),
            Std(0x7E8, [0x05, 0x62, 0xF1, 0x90, 0x41, 0x42, 0, 0], 15)
        }.OrderBy(f => f.TimestampNanoseconds).ToArray();
        var result = Build(frames);
        Assert.Equal(3, result.Count);
        Assert.Equal(new[] { 1, 2, 3 }, result.Select(c => c.Sequence));
        Assert.Equal(new[] { RecognitionProtocol.Obd, RecognitionProtocol.Uds, RecognitionProtocol.J1939Dm },
            result.Select(c => c.Protocol));
        Assert.Equal(result.OrderBy(c => c.TimestampNanoseconds).ToArray(), result.ToArray());
    }

    [Fact]
    public void NonDiagnosticTraffic_ProducesNothing()
    {
        var frames = new List<CanFrame>();
        for (var i = 0; i < 50; i++)
        {
            frames.Add(Std(0x123, [0x22, 0xF1, 0x90, 0x00, 0x00, 0x00, 0x00, 0x00], i * 10));
            frames.Add(Std(0x321, [0x02, 0x3E, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00], i * 10 + 1));
            frames.Add(Ext(0x0CF00400, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], i * 10 + 2));
            frames.Add(Ext(0x18FEF100, [0x7F, 0x22, 0x31, 0, 0, 0, 0, 0], i * 10 + 3));
        }
        Assert.Empty(Build(frames));
    }

    [Fact]
    public void EmptyInput_ProducesNothing() => Assert.Empty(Build([]));

    [Fact]
    public void Cancellation_IsHonoured()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            DiagnosticConversationBuilder.Build([Std(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0)], [], null, cts.Token));
    }

    [Fact]
    public void NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => DiagnosticConversationBuilder.Build(null!, []));
        Assert.Throws<ArgumentNullException>(() => DiagnosticConversationBuilder.Build([], null!));
    }

    [Fact]
    public void EveryConversation_HasReasonAndFrames()
    {
        var frames = new List<CanFrame>
        {
            Std(0x7DF, [0x02, 0x01, 0x0C, 0, 0, 0, 0, 0], 0),
            Std(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 100),
            Std(0x7E8, [0x03, 0x7F, 0x22, 0x31, 0, 0, 0, 0], 105),
            Std(0x7E8, [0x03, 0x7F, 0x2E, 0x33, 0, 0, 0, 0], 5000),
            Ext(0x18FECA00, Dm1OneDtc, 6000)
        };
        frames.AddRange(Bam(0x00, 0xFECB, Dm1ThreeDtcs(), 7000));
        foreach (var c in Build(frames))
        {
            Assert.False(string.IsNullOrWhiteSpace(c.Recognition.Reason));
            Assert.False(string.IsNullOrWhiteSpace(c.Subject));
            Assert.NotEmpty(c.FrameIndices);
            Assert.False(string.IsNullOrWhiteSpace(c.OutcomeText));
        }
    }
}
