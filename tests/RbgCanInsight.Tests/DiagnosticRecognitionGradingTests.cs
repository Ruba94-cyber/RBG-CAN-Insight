using RbgCanInsight.Correlation;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class DiagnosticRecognitionGradingTests
{
    private static CanFrame Std(uint id, byte[] data, long ms) => new(0, id, data, ms * 1_000_000, CanFrameFlags.None);
    private static CanFrame Ext(uint id, byte[] data, long ms) => new(0, id, data, ms * 1_000_000, CanFrameFlags.Extended);

    // ---------------------------------------------------------------- frame level

    [Theory]
    [InlineData(0x7E0u, false)]
    [InlineData(0x7E8u, false)]
    [InlineData(0x7DFu, false)]
    [InlineData(0x18DA10F1u, true)]
    [InlineData(0x1CDAF110u, true)]
    public void Recognize_StandardId_Confirmed(uint id, bool ext)
    {
        var r = UdsFrameInterpreter.Recognize([0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], id, ext, false);
        Assert.NotNull(r);
        Assert.Equal(RecognitionConfidence.Confirmed, r!.Confidence);
        Assert.Equal(RecognitionReasons.StandardIdentifier, r.Reason);
        Assert.Equal(ext ? RecognitionAddressing.NormalFixed : RecognitionAddressing.Normal, r.Addressing);
        Assert.Equal(RecognitionProtocol.Uds, r.Protocol);
    }

    [Fact]
    public void Recognize_StandardIdWithFlowControlAndContinuation_StillConfirmed()
    {
        Assert.Equal(RecognitionConfidence.Confirmed,
            UdsFrameInterpreter.Recognize([0x30, 0x00, 0x00, 0, 0, 0, 0, 0], 0x7E0, false, false)!.Confidence);
        Assert.Equal(RecognitionConfidence.Confirmed,
            UdsFrameInterpreter.Recognize([0x21, 1, 2, 3, 4, 5, 6, 7], 0x7E8, false, false)!.Confidence);
    }

    [Fact]
    public void Recognize_StandardIdWithGarbagePayload_IsNotRecognised()
    {
        Assert.Null(UdsFrameInterpreter.Recognize([0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], 0x7E0, false, false));
        Assert.Null(UdsFrameInterpreter.Recognize([], 0x7E0, false, false));
    }

    [Fact]
    public void Recognize_OemIdLearned_Probable()
    {
        var r = UdsFrameInterpreter.Recognize([0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0x6F1, false, true);
        Assert.Equal(RecognitionConfidence.Probable, r!.Confidence);
        Assert.Equal(RecognitionReasons.LearnedIdentifier, r.Reason);
    }

    [Fact]
    public void Recognize_OemIdLearned_ButNotShapedLikeIsoTp_IsNull() =>
        Assert.Null(UdsFrameInterpreter.Recognize([0xAA, 0xBB, 0xCC, 0xDD, 0, 0, 0, 0], 0x6F1, false, true));

    [Fact]
    public void Recognize_OemIdWithShapeOnly_IsHypothetical()
    {
        var r = UdsFrameInterpreter.Recognize([0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0x6F1, false, false);
        Assert.Equal(RecognitionConfidence.Hypothetical, r!.Confidence);
        Assert.Equal(RecognitionReasons.PayloadShapeOnly, r.Reason);
    }

    [Theory]
    [InlineData(0x123u, false)]
    [InlineData(0x0CF00400u, true)]
    [InlineData(0x18FEF100u, true)]
    public void Recognize_RandomIdWithSidLikeByte_NeverConfirmedOrProbable(uint id, bool ext)
    {
        var r = UdsFrameInterpreter.Recognize([0x02, 0x3E, 0x00, 0, 0, 0, 0, 0], id, ext, false);
        Assert.True(r is null || r.Confidence == RecognitionConfidence.Hypothetical);
    }

    [Theory]
    [InlineData(0x22)]
    [InlineData(0x3E)]
    [InlineData(0x10)]
    [InlineData(0x27)]
    public void Recognize_SignalFrameStartingWithSid_OnNonDiagnosticId_StaysAtMostHypothetical(byte first)
    {
        var r = UdsFrameInterpreter.Recognize([first, 0x12, 0x34, 0x56, 0x78, 0x9A, 0xBC, 0xDE], 0x321, false, false);
        Assert.True(r is null || r.Confidence == RecognitionConfidence.Hypothetical);
    }

    [Fact]
    public void Recognize_CatalogDidOnOemId_Confirmed()
    {
        var r = UdsFrameInterpreter.Recognize([0x03, 0x22, 0xF4, 0x05, 0, 0, 0, 0], 0x650, false, false,
            did => did == 0xF405 ? "Load" : null);
        Assert.Equal(RecognitionConfidence.Confirmed, r!.Confidence);
        Assert.Equal(RecognitionReasons.CatalogDid, r.Reason);
    }

    [Theory]
    [InlineData(0x00, 0x22)]   // single frame with length 0
    [InlineData(0x02, 0x22)]   // length too short to hold SID + DID
    [InlineData(0x08, 0x22)]   // length above 7
    [InlineData(0x10, 0x05)]   // first frame whose total length does not need segmentation
    public void Recognize_CatalogDidInMalformedIsoTpFrame_DoesNotConfirm(byte pci, byte second)
    {
        var payload = pci >> 4 == 1
            ? new byte[] { pci, second, 0x22, 0xF4, 0x05, 0, 0, 0 }
            : new byte[] { pci, 0x22, 0xF4, 0x05, 0, 0, 0, 0 };
        var r = UdsFrameInterpreter.Recognize(payload, 0x650, false, false, did => did == 0xF405 ? "Load" : null);
        Assert.True(r is null || r.Reason != RecognitionReasons.CatalogDid);
    }

    [Fact]
    public void Recognize_CatalogDidInValidFirstFrame_Confirms()
    {
        var r = UdsFrameInterpreter.Recognize([0x10, 0x0A, 0x62, 0xF4, 0x05, 1, 2, 3], 0x650, false, false,
            did => did == 0xF405 ? "Load" : null);
        Assert.Equal(RecognitionReasons.CatalogDid, r!.Reason);
    }

    [Fact]
    public void Recognize_CatalogResolverMiss_DoesNotConfirm()
    {
        var r = UdsFrameInterpreter.Recognize([0x03, 0x22, 0xF4, 0x06, 0, 0, 0, 0], 0x650, false, false, _ => null);
        Assert.True(r is null || r.Confidence == RecognitionConfidence.Hypothetical);
    }

    [Fact]
    public void Recognize_ReasonIsAlwaysOneNonEmptyLine()
    {
        foreach (var (id, ext, learned) in new[] { (0x7E0u, false, false), (0x6F1u, false, true), (0x6F1u, false, false) })
        {
            var r = UdsFrameInterpreter.Recognize([0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], id, ext, learned);
            Assert.False(string.IsNullOrWhiteSpace(r!.Reason));
            Assert.DoesNotContain('\n', r.Reason);
        }
    }

    // ---------------------------------------------------------------- transaction level

    [Fact]
    public void Analyze_OemIdPair_IsConfirmedByPairing()
    {
        var frames = new[]
        {
            Std(0x6F1, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0),
            Std(0x6F9, [0x05, 0x62, 0xF1, 0x90, 0x41, 0x42, 0, 0], 5)
        };
        var t = Assert.Single(UdsTransactionAnalyzer.Analyze(frames));
        Assert.Equal(RecognitionConfidence.Confirmed, t.Recognition!.Confidence);
        Assert.Equal("Request and response pair (service 0x22 \u2192 0x62)", t.Recognition.Reason);
    }

    [Fact]
    public void Analyze_OemIdMultiFramePair_IsConfirmedByPairing()
    {
        var frames = new[]
        {
            Std(0x6F1, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0),
            Std(0x6F9, [0x10, 0x0A, 0x62, 0xF1, 0x90, 0x41, 0x42, 0x43], 5),
            Std(0x6F1, [0x30, 0x00, 0x00, 0, 0, 0, 0, 0], 6),
            Std(0x6F9, [0x21, 0x44, 0x45, 0x46, 0xAA, 0xAA, 0xAA, 0xAA], 8)
        };
        var t = Assert.Single(UdsTransactionAnalyzer.Analyze(frames));
        Assert.Equal(DiagnosticOutcome.Positive, t.Outcome);
        Assert.Equal(RecognitionConfidence.Confirmed, t.Recognition!.Confidence);
    }

    [Fact]
    public void Analyze_OemIdNegativeResponse_IsConfirmedByPairing()
    {
        var frames = new[]
        {
            Std(0x6F1, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0),
            Std(0x6F9, [0x03, 0x7F, 0x22, 0x31, 0, 0, 0, 0], 5)
        };
        var t = Assert.Single(UdsTransactionAnalyzer.Analyze(frames));
        Assert.Equal(DiagnosticOutcome.Negative, t.Outcome);
        Assert.Equal(RecognitionConfidence.Confirmed, t.Recognition!.Confidence);
        Assert.Contains("0x22", t.Recognition.Reason);
    }

    [Fact]
    public void Analyze_OemIdResponsePending_ThenPositive_IsOnePairedConfirmed()
    {
        var frames = new[]
        {
            Std(0x6F1, [0x04, 0x31, 0x01, 0xFF, 0x00, 0, 0, 0], 0),
            Std(0x6F9, [0x03, 0x7F, 0x31, 0x78, 0, 0, 0, 0], 10),
            Std(0x6F9, [0x03, 0x7F, 0x31, 0x78, 0, 0, 0, 0], 2000),
            Std(0x6F9, [0x05, 0x71, 0x01, 0xFF, 0x00, 0x00, 0, 0], 4000)
        };
        var t = Assert.Single(UdsTransactionAnalyzer.Analyze(frames));
        Assert.Equal(DiagnosticOutcome.Positive, t.Outcome);
        Assert.Equal(3, t.Responses.Count);
        Assert.Equal(RecognitionConfidence.Confirmed, t.Recognition!.Confidence);
    }

    [Fact]
    public void Analyze_StandardIdUnanswered_IsConfirmedNoResponse()
    {
        var frames = new[] { Std(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0) };
        var t = Assert.Single(UdsTransactionAnalyzer.Analyze(frames));
        Assert.Equal(DiagnosticOutcome.NoResponse, t.Outcome);
        Assert.Equal(RecognitionConfidence.Confirmed, t.Recognition!.Confidence);
        Assert.Equal(RecognitionReasons.StandardIdentifier, t.Recognition.Reason);
    }

    [Fact]
    public void Analyze_StandardIdOrphanPositiveResponse_IsRecognised()
    {
        var frames = new[] { Std(0x7E8, [0x05, 0x62, 0xF1, 0x90, 0x41, 0x42, 0, 0], 0) };
        var t = Assert.Single(UdsTransactionAnalyzer.Analyze(frames));
        Assert.Equal(DiagnosticOutcome.OrphanResponse, t.Outcome);
        Assert.Null(t.Request);
        Assert.Equal(RecognitionConfidence.Confirmed, t.Recognition!.Confidence);
    }

    [Fact]
    public void Analyze_StandardIdOrphanNegativeResponse_IsRecognised()
    {
        var frames = new[] { Std(0x7E8, [0x03, 0x7F, 0x22, 0x31, 0, 0, 0, 0], 0) };
        var t = Assert.Single(UdsTransactionAnalyzer.Analyze(frames));
        Assert.Equal(DiagnosticOutcome.OrphanResponse, t.Outcome);
        Assert.NotNull(t.Recognition);
    }

    [Fact]
    public void Analyze_OemIdUnansweredWithCatalogDid_IsConfirmedByCatalog()
    {
        var catalog = new DidCatalog("ECM", "ECM", "synthetic.odx",
            [new DidParameter(0xF405, "Load", "Load", "", "", null, null, 1, 0, "A_UINT8", 8, "ECM", "synthetic.odx")]);
        var frames = new[] { Std(0x650, [0x03, 0x22, 0xF4, 0x05, 0, 0, 0, 0], 0) };
        var t = Assert.Single(UdsTransactionAnalyzer.Analyze(frames, [catalog]));
        Assert.Equal(DiagnosticOutcome.NoResponse, t.Outcome);
        Assert.Equal(RecognitionConfidence.Confirmed, t.Recognition!.Confidence);
        Assert.Equal(RecognitionReasons.CatalogDid, t.Recognition.Reason);
    }

    [Fact]
    public void Analyze_OemIdUnansweredAfterProvenPair_CatalogHitStillConfirms()
    {
        var catalog = new DidCatalog("ECM", "ECM", "synthetic.odx",
            [new DidParameter(0xF405, "Load", "Load", "", "", null, null, 1, 0, "A_UINT8", 8, "ECM", "synthetic.odx")]);
        var frames = new[]
        {
            Std(0x6F1, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0),
            Std(0x6F9, [0x05, 0x62, 0xF1, 0x90, 0x41, 0x42, 0, 0], 5),
            // Same identifier later asks a catalogued DID nobody answers.
            Std(0x6F1, [0x03, 0x22, 0xF4, 0x05, 0, 0, 0, 0], 100_000)
        };
        var result = UdsTransactionAnalyzer.Analyze(frames, [catalog]);
        var unanswered = Assert.Single(result, t => t.Outcome == DiagnosticOutcome.NoResponse);
        Assert.Equal(RecognitionConfidence.Confirmed, unanswered.Recognition!.Confidence); // catalog hit wins
    }

    [Fact]
    public void Analyze_Priority7Pair_RecordsStandardIdReason()
    {
        var frames = new[]
        {
            Ext(0x1CDA10F1, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0),
            Ext(0x1CDAF110, [0x05, 0x62, 0xF1, 0x90, 0x41, 0x42, 0, 0], 5)
        };
        var t = Assert.Single(UdsTransactionAnalyzer.Analyze(frames));
        Assert.Equal(RecognitionAddressing.NormalFixed, t.Recognition!.Addressing);
        Assert.Equal(RecognitionConfidence.Confirmed, t.Recognition.Confidence);
    }

    [Fact]
    public void Analyze_ExtendedAddressingPair_ReportsExtendedAddressing()
    {
        var frames = new List<CanFrame>();
        for (var i = 0; i < 2; i++)
        {
            frames.Add(Std(0x6F1, [0xF1, 0x03, 0x22, 0xF1, 0x90, 0, 0, 0], i * 1000));
            frames.Add(Std(0x6F9, [0xF1, 0x05, 0x62, 0xF1, 0x90, 0x41, 0x42, 0], i * 1000 + 5));
        }
        var result = UdsTransactionAnalyzer.Analyze(frames);
        Assert.All(result, t => Assert.Equal(RecognitionAddressing.Extended, t.Recognition!.Addressing));
        Assert.All(result, t => Assert.Equal(RecognitionConfidence.Confirmed, t.Recognition!.Confidence));
    }

    [Fact]
    public void Analyze_EveryTransactionHasARecognition()
    {
        var frames = new[]
        {
            Std(0x7DF, [0x02, 0x3E, 0x00, 0, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x02, 0x7E, 0x00, 0, 0, 0, 0, 0], 3),
            Std(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 10),
            Std(0x7E8, [0x03, 0x7F, 0x22, 0x31, 0, 0, 0, 0], 12),
            Std(0x7E0, [0x03, 0x22, 0xF1, 0x91, 0, 0, 0, 0], 5000)
        };
        var result = UdsTransactionAnalyzer.Analyze(frames);
        Assert.NotEmpty(result);
        Assert.All(result, t => Assert.False(string.IsNullOrWhiteSpace(t.Recognition?.Reason)));
    }
}
