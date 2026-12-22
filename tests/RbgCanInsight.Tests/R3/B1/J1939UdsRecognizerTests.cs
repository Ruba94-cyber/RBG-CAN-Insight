using RbgCanInsight.Analysis;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.R3.B1;

/// <summary>R3-04: UDS-on-J1939 recognition from payload shape only. The PGN used below is an arbitrary synthetic
/// value; the recognizer must work for any PGN and never assume one.</summary>
public sealed class J1939UdsRecognizerTests
{
    private const byte Tester = 0xF9;
    private const byte Ecu = 0x01;
    private const uint SyntheticPgn = 0xEF00;

    private static byte[] Pad(int length, params byte[] head) =>
        head.Concat(Enumerable.Repeat((byte)0xAA, Math.Max(0, length - head.Length))).ToArray();

    private static J1939Builder Exchange(J1939Builder b, uint pgn, byte sid, byte[] response)
    {
        b.RtsCts(pgn, Tester, Ecu, Pad(10, sid, 0xF1, 0x90)).Advance(20);
        b.RtsCts(pgn, Ecu, Tester, response).Advance(200);
        return b;
    }

    [Fact]
    public void TwoMatchingPairs_AreProbable_AndEffective()
    {
        var b = new J1939Builder().At(1);
        Exchange(b, SyntheticPgn, 0x22, Pad(12, 0x62, 0xF1, 0x90));
        Exchange(b, SyntheticPgn, 0x2E, Pad(9, 0x6E, 0xF1, 0x90));
        var result = J1939UdsRecognizer.Analyze(b.Frames);
        var c = Assert.Single(result.Candidates);
        Assert.Equal(SyntheticPgn, c.Pgn);
        Assert.Equal(J1939UdsCertainty.Probable, c.Certainty);
        Assert.Equal(2, c.PairCount);
        Assert.False(c.FromOverride);
        Assert.Contains((byte)Tester, c.Addresses);
        Assert.Contains((byte)Ecu, c.Addresses);
        Assert.NotEmpty(c.EvidenceFrames);
        Assert.Equal([SyntheticPgn], result.EffectivePgns);
    }

    [Fact]
    public void NegativeResponse_CountsAsAPair()
    {
        var b = new J1939Builder().At(1);
        Exchange(b, SyntheticPgn, 0x22, [0x7F, 0x22, 0x31]);
        Exchange(b, SyntheticPgn, 0x31, [0x7F, 0x31, 0x22]);
        Assert.Equal(J1939UdsCertainty.Probable, Assert.Single(J1939UdsRecognizer.Analyze(b.Frames).Candidates).Certainty);
    }

    [Fact]
    public void SinglePair_IsOnlyHypothetical_AndNotUsedAutomatically()
    {
        var b = new J1939Builder().At(1);
        Exchange(b, SyntheticPgn, 0x22, Pad(10, 0x62, 0xF1, 0x90));
        var result = J1939UdsRecognizer.Analyze(b.Frames);
        Assert.Equal(J1939UdsCertainty.Hypothetical, Assert.Single(result.Candidates).Certainty);
        Assert.Empty(result.EffectivePgns);
    }

    [Fact]
    public void ThereIsNoConfirmedCertainty()
    {
        Assert.Equal(["Hypothetical", "Probable"], Enum.GetNames<J1939UdsCertainty>().OrderBy(x => x));
    }

    [Fact]
    public void RandomTransportTraffic_IsNotRecognized()
    {
        var rng = new Random(99);
        var b = new J1939Builder().At(1);
        for (var i = 0; i < 40; i++)
        {
            var payload = new byte[rng.Next(9, 60)];
            rng.NextBytes(payload);
            var sa = (byte)rng.Next(0, 0xF0);
            var da = (byte)rng.Next(0, 0xF0);
            var pgn = (uint)(0xEF00 + (rng.Next(0, 3) << 8) & 0xFF00);
            if (i % 2 == 0) b.Bam(0xFECA, sa, payload); else b.RtsCts(pgn, sa, da, payload);
            b.Advance(rng.Next(1, 300));
        }
        var result = J1939UdsRecognizer.Analyze(b.Frames);
        Assert.Empty(result.EffectivePgns);
        Assert.DoesNotContain(result.Candidates, c => c.Certainty == J1939UdsCertainty.Probable);
    }

    [Fact]
    public void BroadcastBam_AndSameDirectionTraffic_NeverPair()
    {
        var b = new J1939Builder().At(1);
        for (var i = 0; i < 3; i++)
        {
            b.Bam(SyntheticPgn, Tester, Pad(10, 0x22, 0xF1, 0x90)).Advance(10);
            b.Bam(SyntheticPgn, Ecu, Pad(10, 0x62, 0xF1, 0x90)).Advance(10);
        }
        Assert.Empty(J1939UdsRecognizer.Analyze(b.Frames).Candidates);

        var same = new J1939Builder().At(1);
        for (var i = 0; i < 3; i++)
        {
            same.RtsCts(SyntheticPgn, Tester, Ecu, Pad(10, 0x22, 0xF1, 0x90)).Advance(10);
            same.RtsCts(SyntheticPgn, Tester, Ecu, Pad(10, 0x62, 0xF1, 0x90)).Advance(10); // not reverse direction
        }
        Assert.Empty(J1939UdsRecognizer.Analyze(same.Frames).Candidates);
    }

    [Fact]
    public void ResponseWithAnotherServiceId_OrOutsideTheWindow_DoesNotPair()
    {
        var wrong = new J1939Builder().At(1);
        Exchange(wrong, SyntheticPgn, 0x22, Pad(10, 0x6E, 0xF1, 0x90));
        Assert.Empty(J1939UdsRecognizer.Analyze(wrong.Frames).Candidates);

        var late = new J1939Builder().At(1);
        late.RtsCts(SyntheticPgn, Tester, Ecu, Pad(10, 0x22, 0xF1, 0x90)).Advance(6000);
        late.RtsCts(SyntheticPgn, Ecu, Tester, Pad(10, 0x62, 0xF1, 0x90));
        Assert.Empty(J1939UdsRecognizer.Analyze(late.Frames).Candidates);
        Assert.Single(J1939UdsRecognizer.Analyze(late.Frames, responseWindowNanoseconds: 10_000_000_000L).Candidates);
    }

    [Fact]
    public void OverrideList_ReplacesAutoDetection_AndIsAlwaysListed()
    {
        var b = new J1939Builder().At(1);
        Exchange(b, SyntheticPgn, 0x22, Pad(10, 0x62, 0xF1, 0x90));
        Exchange(b, SyntheticPgn, 0x22, Pad(10, 0x62, 0xF1, 0x90));

        var other = J1939UdsRecognizer.Analyze(b.Frames, [0xEE00u]);
        Assert.Equal([0xEE00u], other.EffectivePgns);
        Assert.Contains(other.Candidates, c => c.Pgn == 0xEE00 && c.FromOverride && c.Certainty == J1939UdsCertainty.Hypothetical);
        Assert.Contains(other.Candidates, c => c.Pgn == SyntheticPgn && !c.FromOverride && c.Certainty == J1939UdsCertainty.Probable);

        var same = J1939UdsRecognizer.Analyze(b.Frames, [SyntheticPgn | 0x05u]); // destination byte is normalised away
        Assert.Equal([SyntheticPgn], same.EffectivePgns);
        var c1 = Assert.Single(same.Candidates);
        Assert.True(c1.FromOverride);
        Assert.Equal(J1939UdsCertainty.Probable, c1.Certainty);
    }

    [Fact]
    public void EffectivePgns_FeedTheAdapter()
    {
        var b = new J1939Builder().At(1);
        Exchange(b, SyntheticPgn, 0x22, Pad(10, 0x62, 0xF1, 0x90));
        Exchange(b, SyntheticPgn, 0x22, Pad(10, 0x62, 0xF1, 0x90));
        var transport = J1939TransportAnalyzer.Reassemble(b.Frames);
        var result = J1939UdsRecognizer.Analyze(transport);
        var iso = J1939UdsAdapter.ToIsoTpMessages(transport, result.EffectivePgns);
        Assert.Equal(4, iso.Count);
        Assert.Equal(2, iso.Count(m => m.Payload[0] == 0x22));
    }

    [Fact]
    public void Cancellation_IsHonoured()
    {
        var b = new J1939Builder().At(1);
        for (var i = 0; i < 5; i++) Exchange(b, SyntheticPgn, 0x22, Pad(10, 0x62, 0xF1, 0x90));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => J1939UdsRecognizer.Analyze(b.Frames, cancellationToken: cts.Token));
    }

    [Fact]
    public void ResultIsDeterministic()
    {
        var b = new J1939Builder().At(1);
        for (var i = 0; i < 3; i++) Exchange(b, SyntheticPgn, 0x22, Pad(10, 0x62, 0xF1, 0x90));
        Assert.Equivalent(J1939UdsRecognizer.Analyze(b.Frames), J1939UdsRecognizer.Analyze(b.Frames));
    }
}
