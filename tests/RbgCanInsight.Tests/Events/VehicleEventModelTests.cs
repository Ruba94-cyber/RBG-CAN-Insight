using RbgCanInsight.Analysis.Events;
using Xunit;

namespace RbgCanInsight.Tests.Events;

public sealed class VehicleEventModelTests
{
    private static VehicleEvent Make(long t = 1, string kind = "x.y", int[]? frames = null, string desc = "d",
        VehicleEventCategory cat = VehicleEventCategory.BusState, string source = "",
        VehicleEventConfidence conf = VehicleEventConfidence.Observed) =>
        new(t, kind, cat, VehicleEventSeverity.Warning, desc, frames ?? [5, 6], source, conf);

    [Fact]
    public void PrimaryFrame_IsTheFirstEvidenceFrame() => Assert.Equal(5, Make().PrimaryFrameIndex);

    [Fact]
    public void PrimaryFrame_WithoutEvidence_IsMinusOne() => Assert.Equal(-1, Make(frames: []).PrimaryFrameIndex);

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void BlankKindId_IsRejected(string kind) => Assert.Throws<ArgumentException>(() => Make(kind: kind));

    [Fact]
    public void NullDescriptionOrFrames_AreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => new VehicleEvent(1, "a.b", VehicleEventCategory.Gap,
            VehicleEventSeverity.Info, null!, []));
        Assert.Throws<ArgumentNullException>(() => new VehicleEvent(1, "a.b", VehicleEventCategory.Gap,
            VehicleEventSeverity.Info, "x", null!));
    }

    [Fact]
    public void NullSource_BecomesEmpty() =>
        Assert.Equal("", new VehicleEvent(1, "a.b", VehicleEventCategory.Gap, VehicleEventSeverity.Info, "x", [], null!).Source);

    [Fact]
    public void Equality_ComparesEvidenceByContent()
    {
        Assert.Equal(Make(frames: [1, 2]), Make(frames: [1, 2]));
        Assert.NotEqual(Make(frames: [1, 2]), Make(frames: [2, 1]));
        Assert.Equal(Make(frames: [1, 2]).GetHashCode(), Make(frames: [1, 2]).GetHashCode());
    }

    [Fact]
    public void Equality_ChecksEveryField()
    {
        var baseline = Make();
        Assert.NotEqual(baseline, Make(t: 2));
        Assert.NotEqual(baseline, Make(kind: "x.z"));
        Assert.NotEqual(baseline, Make(desc: "e"));
        Assert.NotEqual(baseline, Make(source: "ECU"));
        Assert.NotEqual(baseline, Make(cat: VehicleEventCategory.Gap));
        Assert.NotEqual(baseline, Make(conf: VehicleEventConfidence.Inferred));
        Assert.NotEqual(baseline, baseline with { DetectorId = "q" });
        Assert.False(baseline.Equals(null));
    }

    [Theory]
    [InlineData(VehicleEventConfidence.Observed, false)]
    [InlineData(VehicleEventConfidence.Inferred, true)]
    [InlineData(VehicleEventConfidence.Hypothetical, true)]
    public void IsInferred_FollowsConfidence(VehicleEventConfidence c, bool inferred) =>
        Assert.Equal(inferred, Make(conf: c).IsInferred);

    [Fact]
    public void ToString_IsInvariantAndMentionsKind() =>
        Assert.Contains("x.y", Make().ToString());

    [Fact]
    public void CategoryOrder_KeepsTheOriginalSevenFirst()
    {
        Assert.Equal(
            ["UdsRequest", "UdsResponse", "Nrc", "Dtc", "ErrorFrame", "Gap", "Marker"],
            Enum.GetNames<VehicleEventCategory>().Take(7));
    }

    [Fact]
    public void CoreKindIds_AreLowerCaseDotted()
    {
        var ids = typeof(VehicleEventKinds).GetFields().Select(f => (string)f.GetRawConstantValue()!).ToArray();
        Assert.NotEmpty(ids);
        Assert.All(ids, id => Assert.Matches("^[a-z]+(\\.[a-z-]+)+$", id));
        Assert.Equal(ids.Length, ids.Distinct().Count());
    }

    // ------------------------------------------------------------------ validator

    [Fact]
    public void Validator_AcceptsGoodEvents() =>
        Assert.Empty(VehicleEventValidator.Validate([Make(frames: [0, 3])], 10));

    [Fact]
    public void Validator_FlagsMissingEvidenceExceptForMarkers()
    {
        Assert.Single(VehicleEventValidator.Validate([Make(frames: [])], 10));
        Assert.Empty(VehicleEventValidator.Validate([Make(frames: [], cat: VehicleEventCategory.Marker)], 10));
    }

    [Fact]
    public void Validator_FlagsOutOfRangeAndDuplicateFrames()
    {
        Assert.NotEmpty(VehicleEventValidator.Validate([Make(frames: [10])], 10));
        Assert.NotEmpty(VehicleEventValidator.Validate([Make(frames: [-1])], 10));
        Assert.NotEmpty(VehicleEventValidator.Validate([Make(frames: [1, 1])], 10));
    }

    [Fact]
    public void Validator_FlagsBlankDescriptionAndBadKindId()
    {
        Assert.NotEmpty(VehicleEventValidator.Validate([Make(desc: " ")], 10));
        Assert.NotEmpty(VehicleEventValidator.Validate([Make(kind: "Bus.Error")], 10));
        Assert.NotEmpty(VehicleEventValidator.Validate([Make(kind: "bus error")], 10));
    }

    [Fact]
    public void Validator_RequiresInferredEventsToSayTheyAreInferred()
    {
        Assert.NotEmpty(VehicleEventValidator.Validate(
            [Make(desc: "Bus-off", conf: VehicleEventConfidence.Inferred)], 10));
        Assert.Empty(VehicleEventValidator.Validate(
            [Make(desc: "Bus-off inferred from silence", conf: VehicleEventConfidence.Inferred)], 10));
        Assert.Empty(VehicleEventValidator.Validate(
            [Make(desc: "Candidate wake source", conf: VehicleEventConfidence.Hypothetical)], 10));
    }
}
