using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class IsoTpAddressingDetectorTests
{
    private static CanFrame Std(uint id, byte[] data, long ms, int channel = 0) =>
        new(channel, id, data, ms * 1_000_000, CanFrameFlags.None);

    private static CanFrame Ext(uint id, byte[] data, long ms) =>
        new(0, id, data, ms * 1_000_000, CanFrameFlags.Extended);

    private static int Prefix(IReadOnlyList<CanFrame> frames, int channel, uint id, bool ext)
    {
        var map = IsoTpAddressingDetector.DetectPrefixes(frames);
        return map.TryGetValue((channel, id, ext), out var p) ? p : 0;
    }

    [Fact]
    public void DetectPrefixes_ExtendedAddressing_ReturnsOne()
    {
        var frames = new List<CanFrame>();
        for (var i = 0; i < 3; i++)
        {
            frames.Add(Std(0x6F1, [0xF1, 0x03, 0x22, 0xF1, 0x90, 0, 0, 0], i * 100));
            frames.Add(Std(0x6F1, [0xF1, 0x03, 0x22, 0xF1, 0x8C, 0, 0, 0], i * 100 + 50));
        }
        Assert.Equal(1, Prefix(frames, 0, 0x6F1, false));
    }

    [Fact]
    public void DetectPrefixes_NormalAddressing_ReturnsZero()
    {
        var frames = new List<CanFrame>();
        for (var i = 0; i < 4; i++)
            frames.Add(Std(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], i * 100));
        Assert.Equal(0, Prefix(frames, 0, 0x7E0, false));
    }

    [Fact]
    public void DetectPrefixes_StaticCyclicDataFrame_IsNotDetected()
    {
        // Byte 1 = 0x03 (SF length 3), byte 2 = 0x22 (a known SID): looks prefixed, but it never changes.
        var frames = new List<CanFrame>();
        for (var i = 0; i < 50; i++)
            frames.Add(Std(0x3A0, [0x20, 0x03, 0x22, 0xF1, 0x90, 0, 0, 0], i * 100));
        Assert.Equal(0, Prefix(frames, 0, 0x3A0, false));
    }

    [Fact]
    public void DetectPrefixes_StaticCyclicExtendedIdFrame_IsNotDetected()
    {
        var frames = new List<CanFrame>();
        for (var i = 0; i < 20; i++)
            frames.Add(Ext(0x18FF1234, [0xA5, 0x02, 0x3E, 0x80, 0, 0, 0, 0], i * 20));
        Assert.Equal(0, Prefix(frames, 0, 0x18FF1234, true));
    }

    [Fact]
    public void DetectPrefixes_MostlyOtherTrafficOnTheIdentifier_IsNotDetected()
    {
        // Three frames look prefixed but they are a small share of what this identifier carries.
        var frames = new List<CanFrame>();
        for (var i = 0; i < 3; i++)
            frames.Add(Std(0x3B0, [0xF1, 0x03, 0x22, 0xF1, 0x90, (byte)i, 0, 0], i * 10));
        for (var i = 0; i < 20; i++)
            frames.Add(Std(0x3B0, [0xFF, 0xFF, (byte)i, 0, 0, 0, 0, 0], 100 + i * 10));
        Assert.Equal(0, Prefix(frames, 0, 0x3B0, false));
    }

    [Fact]
    public void DetectPrefixes_Ambiguous_ReturnsZero()
    {
        // [03 10 0A 22 ..] parses as SF(10 0A 22) without prefix and as FF with SID 0x22 with prefix.
        var frames = new List<CanFrame>();
        for (var i = 0; i < 5; i++)
            frames.Add(Std(0x6F1, [0x03, 0x10, 0x0A, 0x22, 0xF1, 0x90, 0, 0], i * 100));
        Assert.Equal(0, Prefix(frames, 0, 0x6F1, false));
    }

    [Fact]
    public void DetectPrefixes_SingleCandidateFrame_IsNotEnough()
    {
        var frames = new[] { Std(0x6F1, [0xF1, 0x03, 0x22, 0xF1, 0x90, 0, 0, 0], 0) };
        Assert.Equal(0, Prefix(frames, 0, 0x6F1, false));
    }

    [Fact]
    public void DetectPrefixes_EmptyAndGarbage_NeverThrowsAndReturnsEmpty()
    {
        Assert.Empty(IsoTpAddressingDetector.DetectPrefixes([]));
        var frames = new List<CanFrame>
        {
            Std(0x100, [], 0), Std(0x100, [0x01], 1), Std(0x100, [0xFF, 0xFF], 2),
            Std(0x100, [0x10], 3), Std(0x100, [0x7F, 0x7F, 0x7F], 4), Std(0x100, [0x00, 0x00, 0x00], 5)
        };
        Assert.Empty(IsoTpAddressingDetector.DetectPrefixes(frames));
    }

    [Fact]
    public void DetectPrefixes_PerIdentifier_AreIndependent()
    {
        var frames = new List<CanFrame>();
        for (var i = 0; i < 3; i++)
        {
            frames.Add(Std(0x6F1, [0xF1, 0x03, 0x22, 0xF1, 0x90, 0, 0, 0], i * 10));
            frames.Add(Std(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], i * 10 + 1));
            frames.Add(Std(0x6F1, [0xF1, 0x03, 0x22, 0xF1, 0x90, 0, 0, 0], i * 10 + 2, channel: 1));
        }
        Assert.Equal(1, Prefix(frames, 0, 0x6F1, false));
        Assert.Equal(1, Prefix(frames, 1, 0x6F1, false));
        Assert.Equal(0, Prefix(frames, 0, 0x7E0, false));
    }

    [Fact]
    public void DetectPrefixes_IgnoresErrorAndRemoteFrames()
    {
        var frames = new List<CanFrame>
        {
            new(0, 0x6F1, [], 0, CanFrameFlags.Remote, 0, 8),
            new(0, 0x6F1, [], 1, CanFrameFlags.Remote, 0, 8)
        };
        Assert.Empty(IsoTpAddressingDetector.DetectPrefixes(frames));
    }

    [Fact]
    public void DetectPrefixes_ExtendedAddressingWithFirstFrames_ReturnsOne()
    {
        var frames = new List<CanFrame>
        {
            Std(0x6F9, [0xF1, 0x10, 0x14, 0x62, 0xF1, 0x90, 0x41, 0x42], 0),
            Std(0x6F9, [0xF1, 0x10, 0x14, 0x62, 0xF1, 0x8C, 0x41, 0x42], 100)
        };
        Assert.Equal(1, Prefix(frames, 0, 0x6F9, false));
    }

    [Fact]
    public void Reassemble_PerKeyPrefix_AppliedOnlyToThatIdentifier()
    {
        var frames = new List<CanFrame>
        {
            Std(0x6F1, [0xF1, 0x03, 0x22, 0xF1, 0x90, 0, 0, 0], 0),
            Std(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 1)
        };
        var map = new Dictionary<(int, uint, bool), int> { [(0, 0x6F1u, false)] = 1 };
        var messages = IsoTpReassembler.Reassemble(frames, prefixByKey: map);
        Assert.Equal(2, messages.Count);
        Assert.All(messages, m => Assert.Equal(new byte[] { 0x22, 0xF1, 0x90 }, m.Payload));
    }

    [Fact]
    public void Reassemble_ExtendedAddressingMultiFrame_ReassemblesAndSkipsAddressByte()
    {
        var frames = new List<CanFrame>
        {
            Std(0x6F9, [0xF1, 0x10, 0x0A, 0x62, 0xF1, 0x90, 0x41, 0x42], 0),
            Std(0x6F9, [0xF1, 0x21, 0x43, 0x44, 0x45, 0x46, 0xAA, 0xAA], 5)
        };
        var map = new Dictionary<(int, uint, bool), int> { [(0, 0x6F9u, false)] = 1 };
        var message = Assert.Single(IsoTpReassembler.Reassemble(frames, prefixByKey: map));
        Assert.True(message.IsComplete);
        Assert.Equal(new byte[] { 0x62, 0xF1, 0x90, 0x41, 0x42, 0x43, 0x44, 0x45, 0x46, 0xAA }, message.Payload);
    }

    [Fact]
    public void Analyze_ExtendedAddressing_PairsRequestAndResponse()
    {
        var frames = new List<CanFrame>
        {
            Std(0x6F1, [0xF1, 0x03, 0x22, 0xF1, 0x90, 0, 0, 0], 0),
            Std(0x6F9, [0xF1, 0x05, 0x62, 0xF1, 0x90, 0x41, 0x42, 0], 5),
            Std(0x6F1, [0xF1, 0x03, 0x22, 0xF1, 0x8C, 0, 0, 0], 100),
            Std(0x6F9, [0xF1, 0x05, 0x62, 0xF1, 0x8C, 0x43, 0x44, 0], 105)
        };
        var transactions = UdsTransactionAnalyzer.Analyze(frames);
        Assert.Equal(2, transactions.Count);
        Assert.All(transactions, t => Assert.Equal(DiagnosticOutcome.Positive, t.Outcome));
        Assert.All(transactions, t => Assert.Contains("Extended", t.Endpoint.Addressing));
    }

    [Fact]
    public void Analyze_ExtendedAddressingMultiFrameResponse_IsPositiveAndSourceVerified()
    {
        var frames = new List<CanFrame>
        {
            Std(0x6F1, [0xF1, 0x03, 0x22, 0xF1, 0x90, 0, 0, 0], 1000),
            Std(0x6F9, [0xF1, 0x10, 0x0A, 0x62, 0xF1, 0x90, 0x41, 0x42], 1005),
            Std(0x6F1, [0xF1, 0x30, 0x00, 0x00, 0, 0, 0, 0], 1006),
            Std(0x6F9, [0xF1, 0x21, 0x43, 0x44, 0x45, 0x46, 0xAA, 0xAA], 1008),
            Std(0x6F1, [0xF1, 0x03, 0x22, 0xF1, 0x90, 0, 0, 0], 2000),
            Std(0x6F9, [0xF1, 0x10, 0x0A, 0x62, 0xF1, 0x90, 0x41, 0x42], 2005),
            Std(0x6F1, [0xF1, 0x30, 0x00, 0x00, 0, 0, 0, 0], 2006),
            Std(0x6F9, [0xF1, 0x21, 0x43, 0x44, 0x45, 0x46, 0xAA, 0xAA], 2008)
        };
        var transactions = UdsTransactionAnalyzer.Analyze(frames);
        Assert.Equal(2, transactions.Count);
        var t = transactions[0];
        Assert.Equal(DiagnosticOutcome.Positive, t.Outcome);
        Assert.Equal(10, t.Responses[0].Payload.Length);
        Assert.Contains(3, t.FrameIndices);
    }

    [Fact]
    public void Analyze_NormalAddressingTrace_IsNotMarkedExtended()
    {
        var frames = new List<CanFrame>
        {
            Std(0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 0),
            Std(0x7E8, [0x05, 0x62, 0xF1, 0x90, 0x41, 0x42, 0, 0], 5)
        };
        var t = Assert.Single(UdsTransactionAnalyzer.Analyze(frames));
        Assert.DoesNotContain("Extended addressing", t.Endpoint.Addressing);
    }

    [Fact]
    public void IsoTpSourceByteIndex_WithPrefix_MapsBytesPastAddressByte()
    {
        var frames = new List<CanFrame> { Std(0x6F9, [0xF1, 0x05, 0x62, 0xF1, 0x90, 0x41, 0x42, 0], 0) };
        var map = new Dictionary<(int, uint, bool), int> { [(0, 0x6F9u, false)] = 1 };
        var message = Assert.Single(IsoTpReassembler.Reassemble(frames, prefixByKey: map));
        Assert.False(IsoTpSourceByteIndex.TryBuild(frames, message, out _));
        Assert.True(IsoTpSourceByteIndex.TryBuild(frames, message, out var index, 1));
        Assert.True(index!.TryMap(24, 16, out var spans));
        Assert.Equal(5, spans[0].CanPayloadByteOffset);
    }
}
