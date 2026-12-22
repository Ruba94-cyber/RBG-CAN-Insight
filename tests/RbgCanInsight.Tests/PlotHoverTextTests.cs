using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Analytics;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class PlotHoverTextTests
{
    private static PlotHoverHeader Header(string unit = "km/h", bool ext = true, string id = "18FEF100",
        string? path = null, bool full = false) =>
        new("CCVS1", "WheelSpeed", unit, "CAN 1", ext, id, path, full);

    private static PlotSampleInspection Reading(long cursorNs, SignalSample? last,
        SignalSample? before = null, SignalSample? after = null, double? raw = null, string? state = null) =>
        new(cursorNs, last, before, after) { RawValue = raw, DbcState = state };

    private static string Row(IReadOnlyList<(string Label, string Value)> rows, string label) =>
        rows.Single(r => r.Label == label).Value;

    [Fact]
    public void RowOrder_WithValue()
    {
        var rows = PlotHoverText.Build(Header(), Reading(2_000_000_000, new SignalSample(1_000_000_000, 12.5, 4), raw: 125));
        Assert.Equal(["Signal", "Value", "Time", "Frame", "Source", "Raw/DBC", "Change"],
            rows.Select(r => r.Label).ToArray());
    }

    [Fact]
    public void Value_UsesUnit()
    {
        var rows = PlotHoverText.Build(Header(), Reading(1_000_000_000, new SignalSample(1_000_000_000, 12.5, 0)));
        Assert.Equal("12.5 km/h", Row(rows, "Value"));
    }

    [Fact]
    public void Value_WithoutUnit_HasNoTrailingSpace()
    {
        var rows = PlotHoverText.Build(Header(unit: " "), Reading(0, new SignalSample(0, 3, 0)));
        Assert.Equal("3", Row(rows, "Value"));
    }

    [Fact]
    public void Value_WithEnumLabel_AppendsLabel()
    {
        var rows = PlotHoverText.Build(Header(unit: ""), Reading(0, new SignalSample(0, 2, 0), raw: 2, state: "Drive"));
        Assert.Equal("2 · Drive", Row(rows, "Value"));
        Assert.Equal("raw 2 · DBC: Drive", Row(rows, "Raw/DBC"));
    }

    [Fact]
    public void Source_ExtendedAndStandard()
    {
        var ext = PlotHoverText.Build(Header(), Reading(0, null));
        Assert.Equal("CAN 1 · 29-bit extended · 0x18FEF100", Row(ext, "Source"));
        var std = PlotHoverText.Build(Header(ext: false, id: "123"), Reading(0, null));
        Assert.Equal("CAN 1 · 11-bit standard · 0x123", Row(std, "Source"));
    }

    [Fact]
    public void NoValue_ShowsNoRecordedValueYet()
    {
        var rows = PlotHoverText.Build(Header(), Reading(500_000_000, null));
        Assert.Equal("No recorded value yet", Row(rows, "Value"));
        Assert.Equal("0.500000000 s", Row(rows, "Time"));
        Assert.DoesNotContain(rows, r => r.Label == "Raw/DBC");
        Assert.Equal("None; no value before the cursor", Row(rows, "Change"));
    }

    [Fact]
    public void Time_AtExactSample_IsActualFrameTime()
    {
        var rows = PlotHoverText.Build(Header(), Reading(1_000_000_000, new SignalSample(1_000_000_000, 1, 0)));
        Assert.Equal("1.000000000 s · actual frame time", Row(rows, "Time"));
    }

    [Theory]
    [InlineData(0L, "actual frame time")]
    [InlineData(-5L, "actual frame time")]
    [InlineData(999_000L, "held 999 µs")]
    [InlineData(12_500_000L, "held 12.5 ms")]
    [InlineData(2_500_000_000L, "held 2.50 s")]
    public void AgeText_Formats(long ns, string expected) => Assert.Equal(expected, PlotHoverText.AgeText(ns));

    [Fact]
    public void Time_HeldValue_ShowsAge()
    {
        var rows = PlotHoverText.Build(Header(), Reading(1_012_500_000, new SignalSample(1_000_000_000, 1, 0)));
        Assert.Equal("1.012500000 s · held 12.5 ms", Row(rows, "Time"));
    }

    [Fact]
    public void Frame_ShowsFrameNumberAndObservedTime()
    {
        var rows = PlotHoverText.Build(Header(), Reading(2_000_000_000, new SignalSample(1_000_000_000, 1, 41)));
        Assert.Equal("frame #42 · observed at 1.000000000 s", Row(rows, "Frame"));
    }

    [Fact]
    public void Frame_UnknownFrameIndex_SaysUnavailable()
    {
        var rows = PlotHoverText.Build(Header(), Reading(0, new SignalSample(0, 1, -1)));
        Assert.StartsWith("source frame unavailable", Row(rows, "Frame"));
    }

    [Fact]
    public void Raw_Unavailable_WhenNoRawValue()
    {
        var rows = PlotHoverText.Build(Header(), Reading(0, new SignalSample(0, 1, 0)));
        Assert.Equal("raw unavailable", Row(rows, "Raw/DBC"));
    }

    [Fact]
    public void Raw_FullScale_IsFlagged()
    {
        var rows = PlotHoverText.Build(Header(full: true), Reading(0, new SignalSample(0, 255, 0), raw: 255));
        Assert.Equal("raw 255 · full-scale raw (all bits set)", Row(rows, "Raw/DBC"));
    }

    [Fact]
    public void Raw_IsRoundedToInteger()
    {
        var rows = PlotHoverText.Build(Header(), Reading(0, new SignalSample(0, 1, 0), raw: 99.6));
        Assert.Equal("raw 100", Row(rows, "Raw/DBC"));
    }

    [Fact]
    public void Recording_UsesSourceDisplayName_OrIsOmitted()
    {
        var without = PlotHoverText.Build(Header(), Reading(0, null));
        Assert.DoesNotContain(without, r => r.Label == "Recording");
        var withFile = PlotHoverText.Build(Header(path: Path.Combine("logs", "drive-01.mf4")), Reading(0, null));
        Assert.Equal("drive-01.mf4", Row(withFile, "Recording"));
    }

    [Fact]
    public void Recording_SessionKey_NeverShowsTheRawKey()
    {
        var key = "rbgsession:root|abc";
        SourceDisplayName.Register(key, "Logger A / session 3");
        try
        {
            var rows = PlotHoverText.Build(Header(path: key), Reading(0, null));
            if (SourceDisplayName.IsSession(key))
            {
                Assert.Equal("Logger A / session 3", Row(rows, "Recording"));
                Assert.DoesNotContain(rows, r => r.Value.Contains("rbgsession:", StringComparison.Ordinal));
            }
        }
        finally { SourceDisplayName.ClearRegistered(); }
    }

    [Fact]
    public void Change_Observed_ShowsBeforeAfterAndDelta()
    {
        var rows = PlotHoverText.Build(Header(),
            Reading(1_500_000_000, new SignalSample(1_000_000_000, 10, 1),
                new SignalSample(1_000_000_000, 10, 1), new SignalSample(1_200_000_000, 12.5, 2)));
        Assert.Equal("10 → 12.5 km/h · Δ +2.5", Row(rows, "Change"));
        Assert.Equal("#2 at 1.000000000 s → #3 at 1.200000000 s · Ctrl+click: Trace", Row(rows, "Change frames"));
    }

    [Fact]
    public void Change_AfterCursor_IsLabelledNext()
    {
        var rows = PlotHoverText.Build(Header(),
            Reading(1_000_000_000, new SignalSample(1_000_000_000, 10, 1),
                new SignalSample(1_000_000_000, 10, 1), new SignalSample(1_200_000_000, 7, 2)));
        Assert.Contains(rows, r => r.Label == "Next change");
        Assert.Equal("10 → 7 km/h · Δ -3", Row(rows, "Next change"));
    }

    [Fact]
    public void Change_ZeroDelta_ShowsZero()
    {
        var rows = PlotHoverText.Build(Header(),
            Reading(2_000_000_000, new SignalSample(1, 5, 0), new SignalSample(1, 5, 0), new SignalSample(2, 5, 1)));
        Assert.EndsWith("Δ 0", Row(rows, "Change"));
    }

    [Fact]
    public void NoChangePair_HintsToZoom()
    {
        var rows = PlotHoverText.Build(Header(), Reading(0, new SignalSample(0, 1, 0)));
        Assert.Contains("zoom in", Row(rows, "Change"));
    }

    [Fact]
    public void Numbers_AreInvariantCulture()
    {
        var old = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            var rows = PlotHoverText.Build(Header(), Reading(0, new SignalSample(0, 12.5, 0), raw: 125));
            Assert.Equal("12.5 km/h", Row(rows, "Value"));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = old; }
    }

    [Fact]
    public void Build_NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => PlotHoverText.Build(null!, Reading(0, null)));
        Assert.Throws<ArgumentNullException>(() => PlotHoverText.Build(Header(), null!));
    }

    [Fact]
    public void Rows_AreNeverEmpty()
    {
        var rows = PlotHoverText.Build(Header(), Reading(7, new SignalSample(3, 1.25, 9), raw: 5, state: "On"));
        Assert.All(rows, r =>
        {
            Assert.False(string.IsNullOrWhiteSpace(r.Label));
            Assert.False(string.IsNullOrWhiteSpace(r.Value));
        });
    }
}
