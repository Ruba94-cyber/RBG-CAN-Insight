using RbgCanInsight.Analysis;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class PanelLayoutTests
{
    private static readonly string[] Defaults = ["toolbar", "overview", "grid"];

    [Fact]
    public void DefaultKeepsTheDefaultOrder()
    {
        var layout = PanelLayout.Default(Defaults);
        Assert.Equal(Defaults, layout.Order);
        Assert.True(layout.IsDefault);
    }

    [Fact]
    public void UnknownAndDuplicateIdsAreDroppedAndMissingOnesAppended()
    {
        var layout = PanelLayout.Validate(["grid", "ghost", "grid", "toolbar"], null, Defaults);
        Assert.Equal(["grid", "toolbar", "overview"], layout.Order);
    }

    [Fact]
    public void InvalidSizesAreDiscardedAndValidOnesClamped()
    {
        var layout = PanelLayout.Validate(null, new Dictionary<string, double>
        {
            ["overview"] = double.NaN, ["grid"] = -5, ["toolbar"] = 1e9, ["ghost"] = 100
        }, Defaults);
        Assert.Single(layout.Sizes);
        Assert.Equal(PanelLayout.MaxSize, layout.Sizes["toolbar"]);
    }

    [Fact]
    public void MoveDownAndUpSwapNeighboursAndStopAtTheEdges()
    {
        var layout = PanelLayout.Default(Defaults).MoveDown("toolbar");
        Assert.Equal(["overview", "toolbar", "grid"], layout.Order);
        Assert.Equal(["toolbar", "overview", "grid"], layout.MoveUp("toolbar").Order);
        Assert.Equal(Defaults, PanelLayout.Default(Defaults).MoveUp("toolbar").Order);
        Assert.Equal(Defaults, PanelLayout.Default(Defaults).MoveDown("grid").Order);
        Assert.False(PanelLayout.Default(Defaults).CanMoveUp("toolbar"));
        Assert.True(PanelLayout.Default(Defaults).CanMoveDown("toolbar"));
        Assert.Equal(Defaults, PanelLayout.Default(Defaults).MoveDown("nope").Order);
    }

    [Fact]
    public void MoveToPlacesThePanelAtTheIndex()
    {
        Assert.Equal(["grid", "toolbar", "overview"], PanelLayout.Default(Defaults).MoveTo("grid", 0).Order);
        Assert.Equal(["overview", "grid", "toolbar"], PanelLayout.Default(Defaults).MoveTo("toolbar", 99).Order);
    }

    [Fact]
    public void ResetRestoresDefaults()
    {
        var layout = PanelLayout.Default(Defaults).MoveDown("toolbar").WithSize("overview", 120).Reset();
        Assert.True(layout.IsDefault);
        Assert.Empty(layout.Sizes);
    }

    [Fact]
    public void SetRoundTripsThroughJson()
    {
        var set = new PanelLayoutSet();
        set.Set("trace", PanelLayout.Default(Defaults).MoveDown("toolbar").WithSize("overview", 90));
        var restored = PanelLayoutSet.FromJson(set.ToJson()).Get("trace", Defaults);
        Assert.Equal(["overview", "toolbar", "grid"], restored.Order);
        Assert.Equal(90, restored.Sizes["overview"]);
    }

    [Fact]
    public void DefaultLayoutsAreNotStored()
    {
        var set = new PanelLayoutSet();
        set.Set("trace", PanelLayout.Default(Defaults).MoveDown("toolbar"));
        set.Set("trace", PanelLayout.Default(Defaults));
        Assert.Equal(0, set.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"views\":5}")]
    [InlineData("{\"views\":{\"trace\":{\"order\":[1,null,\"grid\"],\"sizes\":{\"overview\":\"x\"}}}}")]
    public void CorruptDataFallsBackSafely(string? json)
    {
        var layout = PanelLayoutSet.FromJson(json).Get("trace", Defaults);
        Assert.Equal(3, layout.Order.Count);
        Assert.Empty(layout.Sizes);
    }

    [Fact]
    public void StoredLayoutAdaptsWhenTheViewGainsOrLosesPanels()
    {
        var set = new PanelLayoutSet();
        set.Set("trace", PanelLayout.Default(Defaults).MoveUp("grid").MoveUp("grid"));
        var evolved = PanelLayoutSet.FromJson(set.ToJson()).Get("trace", ["toolbar", "grid", "extra"]);
        Assert.Equal(["grid", "toolbar", "extra"], evolved.Order);
    }
}
