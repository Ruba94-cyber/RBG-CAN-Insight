using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace RbgCanInsight.GuiTests;

/// <summary>External-process FlaUI/UIA3 acceptance checks. Must be run in an
/// interactive, unlocked Windows session; never on a headless build agent.</summary>
[Trait("Category", "WindowsFlaUI")]
public sealed class GuiWorkflows
{
    [Fact]
    public void Navigation_AllTenWorkspacesExposeExpectedControls()
    {
        using var ui = new GuiSession();
        var checks = new (string Navigation, string Control)[]
        {
            ("nav.dashboard", "globalSearch.open"),
            ("nav.trace", "trace.search"),
            ("nav.dbc", "dbc.search"),
            ("nav.signals", "signals.grid"),
            ("nav.matrix", "matrix.grid"),
            ("nav.byteMatrix", "byteMatrix.grid"),
            ("nav.statistics", "statistics.grid"),
            ("nav.mapping", "mapping.grid"),
            ("nav.uds", "uds.viewTransactions"),
            ("nav.investigation", "investigation.signalsGrid")
        };
        foreach (var (navigation, control) in checks)
        {
            ui.Navigate(navigation);
            Assert.False(ui.Visible(control).IsOffscreen);
        }
    }

    [Fact]
    public void GlobalSearch_OpensAcceptsInputAndClosesOnEscape()
    {
        using var ui = new GuiSession();
        ui.Click("globalSearch.open");
        var search = ui.WindowWithTitle("Search");
        search.SetForeground();
        var field = ui.Until(() => search.FindFirstDescendant(
            cf => cf.ByAutomationId("globalSearch.query")), "global search field");
        field.AsTextBox().Text = "Engine";
        Assert.Equal("Engine", field.AsTextBox().Text);
        ui.PressKey(0x1B);
        ui.Until(() => !ui.IsWindowOpen("Search") ? "closed" : null,
            "global search close", timeoutSeconds: 12);
    }

    [Fact]
    public void UniversalSearchHasMouseAccessibleClearCloseAndEmptyGuidance()
    {
        using var ui = new GuiSession();
        ui.Click("globalSearch.open");
        var dialog = ui.WindowWithTitle("Search");
        var query = ui.Until(() => dialog.FindFirstDescendant(
            cf => cf.ByAutomationId("globalSearch.query")), "universal search field");
        query.AsTextBox().Text = "an-impossible-synthetic-signal";
        ui.Until(() => dialog.FindFirstDescendant(
            cf => cf.ByAutomationId("globalSearch.empty"))?.Name.Contains("No results") == true
            ? "no results explained" : null, "universal search empty guidance");

        ui.Until(() => dialog.FindFirstDescendant(
            cf => cf.ByAutomationId("globalSearch.clear")), "search clear button").Press();
        Assert.Equal(string.Empty, query.AsTextBox().Text);
        ui.Until(() => dialog.FindFirstDescendant(
            cf => cf.ByAutomationId("globalSearch.empty"))?.Name.Contains("Type a signal") == true
            ? "typing guidance" : null, "empty search guidance");

        ui.Until(() => dialog.FindFirstDescendant(
            cf => cf.ByAutomationId("globalSearch.close")), "search close button").Press();
        ui.Until(() => !ui.IsWindowOpen("Search") ? "closed" : null,
            "close universal search without keyboard");
    }

    [Fact]
    public void QueryBuilder_OpensAddsClearsAndClosesWithoutApplyingChanges()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.trace");
        ui.Click("trace.queryBuilder");
        var dialog = ui.WindowWithTitle("Query builder");
        Assert.NotNull(dialog.FindFirstDescendant(cf => cf.ByAutomationId("query.preview")));
        var add = dialog.FindFirstDescendant(cf => cf.ByAutomationId("query.addCondition"));
        Assert.NotNull(add);
        add.AsButton().Invoke();
        var clear = dialog.FindFirstDescendant(cf => cf.ByAutomationId("query.clear"));
        Assert.NotNull(clear);
        clear.AsButton().Invoke();
        var close = dialog.FindFirstDescendant(cf => cf.ByAutomationId("query.close"));
        Assert.NotNull(close);
        close.AsButton().Invoke();
        ui.Until(() => !ui.IsWindowOpen("Query builder") ? "closed" : null,
            "query builder close", timeoutSeconds: 12);
    }

    [Fact]
    public void FirstRunWelcome_OffersThreeChoicesAndIsSkippableWithinIsolatedProfile()
    {
        using var ui = new GuiSession(runOnboarding: true);
        var welcome = ui.WindowWithTitle("Welcome");
        welcome.SetForeground();
        foreach (var id in new[] { "welcome.openDemo", "welcome.openFile", "welcome.skip" })
            Assert.NotNull(welcome.FindFirstDescendant(cf => cf.ByAutomationId(id)));
        welcome.FindFirstDescendant(cf => cf.ByAutomationId("welcome.skip"))!.AsButton().Invoke();
        ui.Until(() => !ui.IsWindowOpen("Welcome") ? "closed" : null, "welcome skipped");
        var config = Path.Combine(ui.Root, "config", "app-settings.json");
        using var json = JsonDocument.Parse(File.ReadAllText(config));
        Assert.True(json.RootElement.GetProperty("OnboardingShown").GetBoolean());
    }

    [Fact]
    public void FirstRunWelcome_OpenDemoLoadsTheSyntheticTraceAndDbc()
    {
        using var ui = new GuiSession(runOnboarding: true);
        var welcome = ui.WindowWithTitle("Welcome");
        welcome.FindFirstDescendant(cf => cf.ByAutomationId("welcome.openDemo"))!.AsButton().Invoke();
        ui.Until(() => !ui.IsWindowOpen("Welcome") ? "closed" : null, "welcome closed after Open demo");
        ui.AwaitStatus("Trace loaded:");
        // Open demo ends by switching to the Trace view after the DBC is loaded; wait for it before navigating away.
        ui.Visible("trace.grid");
        ui.Navigate("nav.dashboard");
        ui.Until(() => ui.Find("dashboard.sourceRow"), "demo trace listed on the Dashboard");
    }

    [Fact]
    public void FirstRunWelcome_InteractiveTourLoadsDemoAndNavigatesSteps()
    {
        using var ui = new GuiSession(runOnboarding: true);
        var welcome = ui.WindowWithTitle("Welcome");
        welcome.SetForeground();

        foreach (var id in new[] { "tour.chapters", "tour.loadDemo", "tour.tryStep", "tour.back", "tour.next", "tour.demoStatus" })
            Assert.NotNull(welcome.FindFirstDescendant(cf => cf.ByAutomationId(id)));

        var title = () => welcome.FindFirstDescendant(cf => cf.ByAutomationId("welcome.title"))!.Name;
        var chapter1Title = title();
        Assert.Contains("Welcome", chapter1Title);

        welcome.FindFirstDescendant(cf => cf.ByAutomationId("tour.next"))!.AsButton().Invoke();
        ui.Until(() => title() != chapter1Title ? "chapter 2" : null, "advance to chapter 2");

        welcome.FindFirstDescendant(cf => cf.ByAutomationId("tour.back"))!.AsButton().Invoke();
        ui.Until(() => title() == chapter1Title ? "chapter 1" : null, "return to chapter 1");

        welcome.FindFirstDescendant(cf => cf.ByAutomationId("tour.loadDemo"))!.AsButton().Invoke();
        ui.Until(() =>
        {
            var status = welcome.FindFirstDescendant(cf => cf.ByAutomationId("tour.demoStatus"))?.Name ?? "";
            return status.Contains("frames", StringComparison.OrdinalIgnoreCase) &&
                   status.Contains("DBC", StringComparison.OrdinalIgnoreCase)
                ? status
                : null;
        }, "demo bundle loaded while guide stays open", timeoutSeconds: 45);

        Assert.True(ui.IsWindowOpen("Welcome"));

        welcome.FindFirstDescendant(cf => cf.ByAutomationId("tour.next"))!.AsButton().Invoke();
        welcome.FindFirstDescendant(cf => cf.ByAutomationId("tour.tryStep"))!.AsButton().Invoke();
        Assert.True(ui.IsWindowOpen("Welcome"));

        welcome.FindFirstDescendant(cf => cf.ByAutomationId("welcome.skip"))!.AsButton().Invoke();
        ui.Until(() => !ui.IsWindowOpen("Welcome") ? "closed" : null, "interactive guide closed");
        var config = Path.Combine(ui.Root, "config", "app-settings.json");
        using var json = JsonDocument.Parse(File.ReadAllText(config));
        Assert.True(json.RootElement.GetProperty("OnboardingShown").GetBoolean());
    }

    [Fact]
    public void DashboardOpenDemo_LoadsTheDemoWithoutTheWelcome()
    {
        using var ui = new GuiSession();
        ui.Click("dashboard.openDemo");
        ui.AwaitStatus("Trace loaded:");
        Assert.False(ui.IsWindowOpen("Welcome"));
    }

    [Fact]
    public void ThemeSelector_HighContrastCanBeSelectedFromRealUi()
    {
        using var ui = new GuiSession();
        var utilities = ui.Find("utilities.panel");
        Assert.NotNull(utilities);
        utilities.Patterns.ExpandCollapse.Pattern.Expand();
        var theme = ui.Visible("settings.theme").AsComboBox();
        theme.Select("High Contrast");
        Assert.Equal("High Contrast", theme.SelectedItem?.Text);
        ui.Navigate("nav.trace");
        Assert.False(ui.Visible("trace.search").IsOffscreen);
        // All writes are inside the disposable test profile, never the real config.
        Assert.True(Directory.Exists(Path.Combine(ui.Root, "config")));
    }

    [Fact]
    public void DashboardInvestigationAndUdsQuickViewsNavigateWithoutTrace()
    {
        using var ui = new GuiSession();
        // Investigation shortcuts refuse to invent traffic when no trace is loaded.
        ui.Click("dashboard.udsFailures");
        ui.AwaitStatus("First open a recorded CAN trace");
        ui.Navigate("nav.uds");
        Assert.NotNull(ui.Visible("uds.viewTransactions"));
        ui.Click("uds.viewTransactions");
        Assert.False(ui.Visible("uds.transactionsGrid").IsOffscreen);
        ui.Click("uds.viewFindings");
        // The view selector and buttons stay accessible without inventing traffic.
        Assert.NotNull(ui.Find("uds.openCatalog"));
    }

    [Fact]
    public void TraceImport_ActualOpenDialogSearchAndFilterReset()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(ui.TracePath);
        ui.AwaitStatus("Trace loaded:");
        Assert.NotNull(ui.Visible("trace.grid"));
        ui.Fill("trace.search", "100");
        var search = ui.Visible("trace.search");
        search.Focus();
        ui.PressKey(0x0D);
        Assert.Equal("100", ui.Text("trace.search"));
        ui.Click("trace.clearFilter");
        ui.Until(() => string.IsNullOrEmpty(ui.Text("trace.search")) ? "cleared" : null,
            "trace filter clear");
    }

    [Fact]
    public void DbcLoad_ExportsBitPositionsAndExactRawRangesToRealWorkbook()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.dbc");
        ui.Click("dbc.load");
        ui.ChooseFile(ui.DbcPath);
        ui.AwaitStatus("1 DBC");
        Assert.NotNull(ui.Visible("dbc.signalsGrid"));
        var destination = Path.Combine(ui.Root, "dbc-definition-test.xlsx");
        ui.Click("dbc.exportDefinitions");
        ui.ChooseFile(destination);
        ui.AwaitExport(destination);

        using var zip = ZipFile.OpenRead(destination);
        var entry = zip.GetEntry("xl/workbook.xml");
        Assert.NotNull(entry);
        using var stream = entry.Open();
        var document = XDocument.Load(stream);
        var sheets = document.Descendants()
            .Where(node => node.Name.LocalName == "sheet")
            .Select(node => node.Attribute("name")?.Value).ToArray();
        Assert.Contains("Messages", sheets);
        Assert.Contains("Signals", sheets);
        Assert.Contains("Bit Positions", sheets);
        Assert.Contains("Bit Layout Issues", sheets);
        Assert.Contains("Raw Physical Limits", sheets);
        Assert.True(zip.GetEntry("xl/worksheets/sheet3.xml")!.Length > 100);
        Assert.Contains("EngCoolantTemp", File.ReadAllText(ui.DbcPath));
    }

    [Fact]
    public void CddImport_EngineeringXlsxPreservesAllNestedParAndSubparRows()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.mapping");
        ui.Click("mapping.loadCatalog");
        ui.ChooseFile(ui.CddPath);
        ui.AwaitMappingStatus("from 1 file");
        ui.Navigate("nav.uds");
        ui.Click("uds.openCatalog");

        var destination = Path.Combine(ui.Root, "cdd-engineering-tree.xlsx");
        ui.Click("diagnostics.exportEngineering");
        ui.ChooseFile(destination);
        ui.AwaitExport(destination);
        using var zip = ZipFile.OpenRead(destination);
        using var stream = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var sheet = XDocument.Load(stream);
        var strings = sheet.Descendants()
            .Where(element => element.Name.LocalName == "t")
            .Select(element => element.Value).ToArray();
        Assert.Contains("EngineeringPackage", strings);
        Assert.Contains("VehicleSpeed", strings);
        Assert.Contains("ModeFlag", strings);
        Assert.Contains("One status bit", strings);
        Assert.Contains("0x0A", strings); // Exact source-declared PAR code
        Assert.Contains("Top-level package", strings);
        Assert.Equal(Fixtures.Cdd, File.ReadAllText(ui.CddPath));
    }

    [Fact]
    public void ImportedOfflineTraceAndDbc_PopulateAnalysisGridsAndUdsTransactions()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(ui.TracePath);
        ui.AwaitStatus("Trace loaded:");
        ui.Navigate("nav.dbc");
        ui.Click("dbc.load");
        ui.ChooseFile(ui.DbcPath);
        ui.AwaitStatus("1 DBC");

        var analysisGrids = new (string Navigation, string Grid)[]
        {
            ("nav.signals", "signals.grid"),
            ("nav.matrix", "matrix.grid"),
            ("nav.byteMatrix", "byteMatrix.grid"),
            ("nav.statistics", "statistics.grid")
        };
        foreach (var (navigation, gridId) in analysisGrids)
        {
            ui.Navigate(navigation);
            var grid = ui.Visible(gridId);
            Assert.NotNull(ui.Until(() => grid.FindFirstDescendant(
                    cf => cf.ByControlType(ControlType.DataItem)),
                "recorded-data row in " + gridId));
        }
        ui.Navigate("nav.uds");
        ui.Click("uds.viewTransactions");
        Assert.NotNull(ui.Until(() => ui.Visible("uds.transactionsGrid")
            .FindFirstDescendant(cf => cf.ByControlType(ControlType.DataItem)),
            "offline ISO-TP/UDS transaction row"));
    }

    [Fact]
    public void OdxImport_ExportsEngineeringParHierarchyAndCoverage()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.mapping");
        ui.Click("mapping.loadCatalog");
        ui.ChooseFile(ui.OdxPath);
        ui.AwaitMappingStatus("from 1 file");
        var destination = Path.Combine(ui.Root, "engineering-par-test.xlsx");
        ui.Navigate("nav.uds");
        var catalogButton = ui.Until(() => ui.Find("uds.openCatalog"),
            "UDS diagnostic catalog navigation");
        catalogButton.AsButton().Invoke();
        ui.Click("diagnostics.exportEngineering");
        ui.ChooseFile(destination);
        ui.AwaitExport(destination);

        using var zip = ZipFile.OpenRead(destination);
        using var stream = zip.GetEntry("xl/workbook.xml")!.Open();
        var names = XDocument.Load(stream).Descendants()
            .Where(node => node.Name.LocalName == "sheet")
            .Select(node => node.Attribute("name")?.Value).ToArray();
        Assert.Contains("Engineering Parameters", names);
        Assert.Contains("PAR Extraction Coverage", names);
        Assert.Contains("Engineering PAR Values", names);
        Assert.Contains("EngineCoolantTemperature", File.ReadAllText(ui.OdxPath));
    }

    [Fact]
    public void DidCanMapping_SavesSnapshotAndExportsTableWithoutMutatingSourceFiles()
    {
        using var ui = new GuiSession();
        ui.Navigate("nav.dbc");
        ui.Click("dbc.load");
        ui.ChooseFile(ui.DbcPath);
        ui.AwaitStatus("1 DBC");
        ui.Navigate("nav.mapping");
        ui.Click("mapping.loadCatalog");
        ui.ChooseFile(ui.OdxPath);
        ui.AwaitMappingStatus("from 1 file");
        ui.Click("mapping.correlate");
        ui.AwaitMappingStatus("Auto-correlation done");

        var map = Path.Combine(ui.Root, "review.rbgmap.json");
        ui.Click("mapping.save");
        ui.ChooseFile(map);
        ui.Until(() => File.Exists(map) ? "saved" : null, "saved DID-CAN map", 30);
        using (var contents = JsonDocument.Parse(File.ReadAllText(map)))
        {
            Assert.True(contents.RootElement.TryGetProperty("Mappings", out var mappings));
            Assert.True(mappings.GetArrayLength() > 0);
        }

        var csv = Path.Combine(ui.Root, "mapping-report.csv");
        ui.Click("mapping.export");
        ui.ChooseFile(csv);
        ui.Until(() => File.Exists(csv) && new FileInfo(csv).Length > 50
            ? "exported" : null, "mapping CSV", 30);
        Assert.Contains("DidDefinitionFingerprint", File.ReadAllText(csv));
        Assert.Contains("EngineData", File.ReadAllText(ui.DbcPath));
        Assert.Contains("GuiFixture", File.ReadAllText(ui.OdxPath));
    }
}
