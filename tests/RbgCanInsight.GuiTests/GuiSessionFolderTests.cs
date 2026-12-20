using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>"Open session folder…": a synthetic CANedge-structured folder (device/session/split.MF4, generated at test time)
/// is opened through the session picker. A session is ONE source on the Dashboard, never its raw key, and removal, Undo and
/// project save/open treat it as a unit. Runs only on an interactive Windows desktop.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiSessionFolderTests
{
    private const long Sec = 1_000_000_000L;
    private static readonly long T0 = (new DateTime(2024, 3, 5, 10, 0, 0, DateTimeKind.Utc) - DateTime.UnixEpoch).Ticks * 100L;

    /// <summary>Writes one MF4 split with the given absolute start. Frame identifiers are 0x100 + index.</summary>
    private static void WriteSplit(string path, double startSeconds, int frames)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var list = Enumerable.Range(0, frames)
            .Select(i => new CanFrame(0, (uint)(0x100 + i), [(byte)i], i * Sec / 2)).ToList();
        Mdf4Writer.WriteAsync(path, list,
            options: new Mdf4WriteOptions(StartTimeUtcNanoseconds: T0 + (long)(startSeconds * Sec)))
            .GetAwaiter().GetResult();
    }

    /// <summary>Two devices: device A has one session of three splits, device B one session of one split.</summary>
    private static void SeedCanEdgeCard(string root)
    {
        WriteSplit(Path.Combine(root, "2F6913DB", "00000001", "00000001.MF4"), 0, 4);
        WriteSplit(Path.Combine(root, "2F6913DB", "00000001", "00000002.MF4"), 10, 4);
        WriteSplit(Path.Combine(root, "2F6913DB", "00000001", "00000003.MF4"), 20, 4);
        WriteSplit(Path.Combine(root, "7A10C0DE", "00000007", "00000001.MF4"), 3600, 4);
    }

    private static AutomationElement[] SourceRows(GuiSession ui) =>
        ui.Visible("dashboard.sources").FindAllDescendants(cf => cf.ByAutomationId("dashboard.sourceRow"));

    private static Window Picker(GuiSession ui) => ui.WindowWithTitle("Open log session");

    private static AutomationElement[] PickerRows(Window picker) =>
        picker.FindFirstDescendant(cf => cf.ByAutomationId("sessions.grid"))!
            .FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem));

    private static void Select(AutomationElement row, bool add) =>
        _ = add ? Try(() => row.Patterns.SelectionItem.Pattern.AddToSelection()) : Try(() => row.Patterns.SelectionItem.Pattern.Select());

    private static bool Try(Action action) { action(); return true; }

    private static void Press(Window w, string id) =>
        (w.FindFirstDescendant(cf => cf.ByAutomationId(id)) ?? throw new InvalidOperationException("Missing control " + id))
            .Patterns.Invoke.Pattern.Invoke();

    /// <summary>Opens the picker, selects the rows at the given display positions and confirms.</summary>
    private static void OpenSessions(GuiSession ui, params int[] positions)
    {
        ui.Navigate("nav.dashboard");
        ui.Click("dashboard.openSessionFolder");
        var picker = Picker(ui);
        var rows = ui.Until(() => PickerRows(picker) is { Length: > 0 } r ? r : null, "session rows");
        for (var i = 0; i < positions.Length; i++) Select(rows[positions[i]], add: i > 0);
        Press(picker, "sessions.open");
        if (positions.Length > 1)
            Press(ui.WindowWithTitle("Merge mode"), "merge.ok");
        ui.AwaitStatus("Trace loaded:");
    }

    [Fact]
    public void PickerListsEverySessionWithItsDetailsAndCancelLoadsNothing()
    {
        using var ui = new GuiSession();
        SeedCanEdgeCard(ui.SessionFolder);
        ui.Navigate("nav.dashboard");
        ui.Click("dashboard.openSessionFolder");
        var picker = Picker(ui);
        var rows = ui.Until(() => PickerRows(picker) is { Length: 2 } r ? r : null, "two session rows");
        var text = string.Join(" | ", rows.SelectMany(row => row.FindAllDescendants()).Select(e => e.Name ?? ""));
        Assert.Contains("2F6913DB", text, StringComparison.Ordinal);
        Assert.Contains("7A10C0DE", text, StringComparison.Ordinal);
        Assert.DoesNotContain("rbgsession", text, StringComparison.Ordinal);
        Assert.DoesNotContain(":\\", text, StringComparison.Ordinal);
        Assert.DoesNotContain(rows, row => (row.Name ?? "").Contains("rbgsession", StringComparison.Ordinal) ||
                                           (row.Name ?? "").Contains(ui.SessionFolder, StringComparison.OrdinalIgnoreCase));
        Assert.False(picker.FindFirstDescendant(cf => cf.ByAutomationId("sessions.open"))!.IsEnabled,
            "Open stays disabled until a session is selected");
        Press(picker, "sessions.cancel");
        ui.Until(() => ui.IsWindowOpen("Open log session") ? null : "closed", "picker closed");
        Assert.Empty(SourceRows(ui));
    }

    [Fact]
    public void ASessionOpensAsOneDashboardRowWithItsDisplayName()
    {
        using var ui = new GuiSession();
        SeedCanEdgeCard(ui.SessionFolder);
        OpenSessions(ui, 0);
        ui.Navigate("nav.dashboard");
        var row = Assert.Single(SourceRows(ui));
        Assert.Contains("2F6913DB", row.Name, StringComparison.Ordinal);
        Assert.DoesNotContain("rbgsession", row.Name, StringComparison.Ordinal);
        Assert.DoesNotContain("00000002.MF4", row.Name, StringComparison.Ordinal);
        Assert.DoesNotContain("rbgsession", ui.Status, StringComparison.Ordinal);
    }

    [Fact]
    public void NoRawSessionKeyAppearsOnTheMainScreens()
    {
        using var ui = new GuiSession();
        SeedCanEdgeCard(ui.SessionFolder);
        OpenSessions(ui, 0);
        foreach (var nav in new[] { "nav.dashboard", "nav.trace", "nav.signals" })
        {
            ui.Navigate(nav);
            var names = ui.Main.FindAllDescendants().Select(e => e.Name ?? "").Where(n => n.Length > 0);
            Assert.DoesNotContain(names, name => name.Contains("rbgsession:", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void RemovingASessionRemovesItAsAUnitAndUndoRestoresIt()
    {
        using var ui = new GuiSession();
        SeedCanEdgeCard(ui.SessionFolder);
        OpenSessions(ui, 0);
        ui.Navigate("nav.dashboard");
        Assert.Single(SourceRows(ui));
        ui.Visible("dashboard.removeSource").Press();
        ui.AwaitStatus("Removed 1 file");
        ui.Until(() => SourceRows(ui).Length == 0 ? "empty" : null, "session row removed");
        Assert.DoesNotContain("rbgsession", ui.Visible("notice.text").Name, StringComparison.Ordinal);

        ui.Click("notice.action");
        ui.AwaitStatus("Restored 1 removed file");
        ui.Until(() => SourceRows(ui).Length == 1 ? "one" : null, "Undo restores the session");
    }

    [Fact]
    public void TwoSessionsAreMergedWithTheMergeModeDialogAndRemovedIndependently()
    {
        using var ui = new GuiSession();
        SeedCanEdgeCard(ui.SessionFolder);
        OpenSessions(ui, 0, 1);
        ui.Navigate("nav.dashboard");
        Assert.Equal(2, SourceRows(ui).Length);

        SourceRows(ui)[1].RightClick();
        ui.Visible("source.menuRemove").Patterns.Invoke.Pattern.Invoke();
        ui.AwaitStatus("Removed 1 file");
        ui.Until(() => SourceRows(ui).Length == 1 ? "one left" : null, "one session left");
    }

    [Fact]
    public void ShowOnlyAppliesToAWholeSession()
    {
        using var ui = new GuiSession();
        SeedCanEdgeCard(ui.SessionFolder);
        OpenSessions(ui, 0, 1);
        ui.Navigate("nav.dashboard");
        SourceRows(ui)[0].RightClick();
        ui.Visible("source.menuShowOnly").Patterns.Invoke.Pattern.Invoke();
        ui.AwaitStatus("Trace rows focused on");
        ui.Navigate("nav.trace");
        ui.Visible("trace.sourceFocusStatus");
    }

    [Fact]
    public void ProjectSaveAndOpenKeepsTheSessionAsOneSource()
    {
        using var ui = new GuiSession();
        SeedCanEdgeCard(ui.SessionFolder);
        OpenSessions(ui, 0);
        ui.Navigate("nav.dashboard");
        // Saved next to the session folder, so the folder is stored as a relative, verifiable reference.
        var project = Path.Combine(ui.Root, "card.rbgproj");
        ui.Click("project.save");
        ui.ChooseFile(project);
        ui.AnswerMessageBox("Project saved", 2);
        var json = File.ReadAllText(project);
        Assert.Contains("00000003.MF4", json, StringComparison.Ordinal);
        Assert.DoesNotContain("rbgsession", json, StringComparison.Ordinal);

        ui.Click("dashboard.removeAll");
        ui.AwaitStatus("Removed 1 file");
        ui.Until(() => SourceRows(ui).Length == 0 ? "empty" : null, "workspace emptied");

        ui.Click("project.open");
        ui.ChooseFile(project);
        ui.AwaitStatus("Project opened:");
        ui.Navigate("nav.dashboard"); // opening a project may land on another page
        ui.Until(() => SourceRows(ui).Length == 1 ? "one" : null, "the session is back as one source");
        Assert.DoesNotContain("rbgsession", SourceRows(ui)[0].Name, StringComparison.Ordinal);
    }

    [Fact]
    public void FilesWithoutAbsoluteTimeShowAWarningNotice()
    {
        using var ui = new GuiSession();
        // Plain ASC files carry no absolute start in this fixture style: the session is chained in file order.
        File.WriteAllText(Path.Combine(ui.SessionFolder, "run_1.asc"), Fixtures.Trace);
        File.WriteAllText(Path.Combine(ui.SessionFolder, "run_2.asc"), Fixtures.Trace);
        ui.Navigate("nav.dashboard");
        ui.Click("dashboard.openSessionFolder");
        var picker = Picker(ui);
        var rows = ui.Until(() => PickerRows(picker) is { Length: > 0 } r ? r : null, "session rows");
        Select(rows[0], add: false);
        Press(picker, "sessions.open");
        ui.AwaitStatus("Trace loaded:");
        Assert.Contains("absolute time", ui.Visible("notice.text").Name, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AFolderWithoutLogsExplainsWhatIsSupported()
    {
        using var ui = new GuiSession();
        File.WriteAllText(Path.Combine(ui.SessionFolder, "readme.txt"), "not a log");
        ui.Navigate("nav.dashboard");
        ui.Click("dashboard.openSessionFolder");
        ui.AnswerMessageBox("Open session folder", 1);
        Assert.Contains("No log sessions", ui.Status, StringComparison.Ordinal);
        Assert.Empty(SourceRows(ui));
    }

    [Fact]
    public void SavedSessionFilesRefuseLogSessionsWithAClearMessage()
    {
        using var ui = new GuiSession();
        SeedCanEdgeCard(ui.SessionFolder);
        OpenSessions(ui, 0);
        ui.Visible("utilities.panel").Patterns.ExpandCollapse.Pattern.Expand();
        ui.Click("utilities.saveSession");
        ui.AnswerMessageBox("Session not saved", 1);
        Assert.Contains("cannot store log sessions", ui.Status, StringComparison.Ordinal);
    }
}
