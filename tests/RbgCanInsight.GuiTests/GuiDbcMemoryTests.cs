using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>DBC files are remembered per trace folder and restored when a trace of that folder is opened
/// again with no DBC loaded. Projects keep their own DBC references.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiDbcMemoryTests
{
    private static void OpenTrace(GuiSession ui)
    {
        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(ui.TracePath);
        ui.AwaitAnyStatus("Trace loaded:", "frames loaded"); // the remembered DBC replaces the one-off message
    }

    [Fact]
    public void DbcIsRememberedWhenReopeningATraceFromTheSameFolder()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.dbc");
        ui.Click("dbc.load");
        ui.ChooseFile(ui.DbcPath);
        ui.AwaitStatus("1 DBC");
        OpenTrace(ui); // the DBC in use is recorded for this folder

        ui.Reopen(); // restart on the same settings: nothing is loaded now
        OpenTrace(ui);
        var banner = ui.Visible("notice.banner");
        Assert.Contains("fixture.dbc", banner.Name, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(ui.Find("notice.action"));
        ui.AwaitStatus("1 DBC");

        // "Change..." opens the DBC manager.
        ui.Click("notice.action");
        ui.Visible("dbc.messagesGrid");
    }

    [Fact]
    public void RemovingTheDbcIsRememberedToo()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.dbc");
        ui.Click("dbc.load");
        ui.ChooseFile(ui.DbcPath);
        ui.AwaitStatus("1 DBC");
        OpenTrace(ui);
        ui.Navigate("nav.dbc");
        ui.Click("dbc.unloadAll");
        ui.AwaitStatus("All DBC databases removed.");

        ui.Reopen();
        OpenTrace(ui);
        Assert.Null(ui.Find("notice.banner"));
    }

    [Fact]
    public void RememberedDbcIsNotAppliedWhenAProjectProvidesDbcs()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.dbc");
        ui.Click("dbc.load");
        ui.ChooseFile(ui.DbcPath);
        ui.AwaitStatus("1 DBC");
        OpenTrace(ui);
        ui.Navigate("nav.dashboard");
        var proj = Path.Combine(Path.GetDirectoryName(ui.TracePath)!, "memory.rbgproj");
        ui.Click("project.save");
        ui.ChooseFile(proj);
        ui.AnswerMessageBox("Project saved", 2);
        ui.AwaitFile(proj);

        ui.Reopen();
        ui.Click("project.open");
        ui.ChooseFile(proj);
        ui.AwaitStatus("Project opened:");
        // The project's own DBC reference prevails: no "remembered DBC" notice is shown.
        Assert.Null(ui.Find("notice.banner"));
    }
}
