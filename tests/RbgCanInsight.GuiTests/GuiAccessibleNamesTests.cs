using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>Grids expose a human-readable accessible name to assistive technology (roadmap 4, R4-40).
/// Runs only on an interactive Windows desktop with the built WPF application.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiAccessibleNamesTests
{
    [Fact]
    public void TraceFrameGridHasAnAccessibleName()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.trace");
        var grid = ui.Find("trace.grid");
        Assert.NotNull(grid);
        Assert.Equal("Trace frames table", grid!.Name);
    }

    [Fact]
    public void GridIsFoundByItsAccessibleName()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.trace");
        var byName = ui.Main.FindFirstDescendant(c => c.ByName("Trace frames table"));
        Assert.NotNull(byName);
        Assert.Equal("trace.grid", byName!.AutomationId);
    }
}
