using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>A table inside a scrolling page must not trap the mouse wheel.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiWheelTests
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
    // FlaUI's Mouse.Scroll turns a negative amount into zero on current .NET, so the wheel is sent directly.
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint x, uint y, int data, nuint extra);

    [Fact]
    public void WheelOverATableThatCannotScrollMovesThePage()
    {
        SetProcessDPIAware(); // the pointer position must be in real pixels
        using var ui = new GuiSession();
        ui.ResizeTo(1600, 1000);
        ui.Click("dashboard.openDemo");
        ui.AwaitStatus("Trace loaded:");
        ui.Navigate("nav.dataStudio");
        ui.Until(() => ui.Main.FindFirstDescendant(c => c.ByControlType(ControlType.Button).And(c.ByName("4 · Compare"))), "compare step").Press();
        var grid = ui.Visible("studio.udsSourceGrid");
        var box = grid.BoundingRectangle;
        var x = box.Left + box.Width / 2;
        var y = box.Top + Math.Min(box.Height / 2, 60);
        var nudge = 0;
        ui.Until(() =>
        {
            Mouse.MoveTo(x + (nudge ^= 4), y);
            Thread.Sleep(200);
            mouse_event(0x0800, 0, 0, -120, 0);
            Thread.Sleep(300);
            return grid.BoundingRectangle.Top < box.Top - 20 ? "moved" : null;
        }, "page scrolled with the pointer over the table", 8);
    }
}
