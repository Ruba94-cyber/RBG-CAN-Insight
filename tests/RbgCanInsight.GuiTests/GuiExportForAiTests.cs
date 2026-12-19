using Xunit;

namespace RbgCanInsight.GuiTests;

[Trait("Category", "WindowsFlaUI")]
public sealed class GuiExportForAiTests
{
    [Fact]
    public void ExportForAiWritesMarkdownWithDecodedSignalsAndNoFullPaths()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.dbc");
        ui.Click("dbc.load");
        ui.ChooseFile(ui.DbcPath);
        ui.AwaitStatus("1 DBC");
        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(ui.TracePath);
        ui.AwaitStatus("Trace loaded:");

        ui.Navigate("nav.dashboard");
        var destination = Path.Combine(ui.Root, "fixture-ai-context.md");
        ui.Click("dashboard.exportForAi");
        ui.ChooseFile(destination);
        ui.AwaitStatus("AI context written");

        Assert.True(File.Exists(destination));
        var text = File.ReadAllText(destination);
        Assert.Contains("## Signals", text);
        Assert.Contains("EngCoolantTemp", text);
        Assert.DoesNotContain(ui.Root, text, StringComparison.OrdinalIgnoreCase);
    }
}
