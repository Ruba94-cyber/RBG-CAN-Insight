using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.R3.B2;

/// <summary>R3-13 self-tests of the unverified NRC applicability table (internal consistency only, never a claim that the
/// table matches ISO 14229-1) and the group-clear coverage rules.</summary>
public sealed class UdsNrcRulesSelfTests
{
    private static readonly byte[] Services =
        [0x10, 0x11, 0x14, 0x19, 0x22, 0x23, 0x24, 0x27, 0x28, 0x29, 0x2A, 0x2C, 0x2E, 0x2F, 0x31, 0x34, 0x35, 0x36, 0x37,
         0x38, 0x3D, 0x3E, 0x83, 0x84, 0x85, 0x86, 0x87];

    [Fact]
    public void EveryNamedStandardNrcIsKnownToTheRuleTable()
    {
        for (var code = 0; code <= 255; code++)
        {
            if (!UdsServiceDecoder.IsStandardNrc((byte)code)) continue;
            Assert.True(UdsNrcRules.Judge(0x22, (byte)code) != UdsNrcVerdict.ReservedByIso, $"NRC 0x{code:X2} is named by the decoder but judged reserved");
        }
    }

    [Fact]
    public void EveryNamedNrcBelow0x38IsListedForAtLeastOneServiceOrUniversal()
    {
        var listed = Services.SelectMany(s => UdsNrcRules.AllowedFor(s)).ToHashSet();
        for (var code = 0; code <= 0x37; code++)
            if (UdsServiceDecoder.IsStandardNrc((byte)code))
                Assert.True(listed.Contains((byte)code), $"NRC 0x{code:X2} ({UdsServiceDecoder.NrcName((byte)code)}) is in no service row");
    }

    [Fact]
    public void EveryServiceRowOnlyUsesNamedOrConditionNrcs()
    {
        foreach (var sid in Services)
            foreach (var nrc in UdsNrcRules.AllowedFor(sid))
                Assert.True(UdsServiceDecoder.IsStandardNrc(nrc), $"service 0x{sid:X2} lists unnamed NRC 0x{nrc:X2}");
    }

    [Fact]
    public void UnlistedServicesAreNeverJudged()
    {
        Assert.Equal(UdsNrcVerdict.NotVerifiable, UdsNrcRules.Judge(0xBA, 0x31));
        Assert.False(UdsNrcRules.IsKnownService(0xBA));
    }

    [Fact]
    public void Nrc26IsUniversalAndTheCaveatSaysSo()
    {
        foreach (var sid in Services)
            Assert.Equal(UdsNrcVerdict.Allowed, UdsNrcRules.Judge(sid, 0x26));
        Assert.Contains("0x26", UdsNrcRules.Caveat);
        Assert.Contains("0x25", UdsNrcRules.Caveat);
        Assert.Contains("not verified", UdsNrcRules.Caveat);
    }

    // ------------------------------------------------------------------ group clear (0x14) coverage

    private static DtcObservation Obs(long t, DtcObservationKind kind, int code, byte? status = null) =>
        new(t, DtcProtocol.Uds, "ECU 1", kind, code, $"0x{code:X6}", status, "", [(int)t]);

    [Theory]
    [InlineData(0x123400, true)]    // same leading two bytes, low byte zero: a range prefix
    [InlineData(0x120000, true)]    // same leading byte: existing high-byte rule
    [InlineData(0xFFFF77, true)]    // an unknown functional group
    [InlineData(0x123500, false)]   // a different range prefix
    [InlineData(0x130000, false)]
    public void RangeStyleClearIsPossiblyCoveringOnlyWhenThePrefixMatches(int clearCode, bool possible)
    {
        var report = DtcLifecycleBuilder.Build(
        [
            Obs(1, DtcObservationKind.Reported, 0x123456, 0x09),
            Obs(2, DtcObservationKind.ClearAcknowledged, clearCode)
        ]);
        var story = Assert.Single(report.Stories);
        Assert.Equal(0, story.ClearCount);                  // a range is never a certain clear
        Assert.Equal(possible, story.ClearResultUnknown);
        if (possible) Assert.Contains(story.Steps, s => s.Kind == DtcStoryStepKind.ClearUnconfirmed && s.Text.Contains("possibly"));
    }

    [Fact]
    public void ExactCodeAndAllGroupsStayCertain()
    {
        foreach (var code in new[] { 0x123456, 0xFFFFFF })
        {
            var report = DtcLifecycleBuilder.Build(
            [
                Obs(1, DtcObservationKind.Reported, 0x123456, 0x09),
                Obs(2, DtcObservationKind.ClearAcknowledged, code)
            ]);
            Assert.Equal(1, Assert.Single(report.Stories).ClearCount);
        }
    }
}
