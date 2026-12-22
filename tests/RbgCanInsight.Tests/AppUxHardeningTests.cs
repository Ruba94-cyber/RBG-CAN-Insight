using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Analysis.Reports;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO.Demo;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>Covers the analysis contracts backing the WPF App UX hardening changes (freeze-frames filter,
/// AnalysisInvalidation guards, multi-folder DBC memory resolution, DiagnosticPrescan sourceAt/seeding,
/// DiagnosticReportBuilder metadata sections, PanelLayout content-size persistence, and ghost row placement).</summary>
public sealed class AppUxHardeningTests
{
    [Fact]
    public void AnalysisInvalidation_UnrelatedBusyWorkDoesNotWidenVehicleEventsToFullRefresh()
    {
        var unrelatedBusy = AnalysisInvalidation.PlanFor(
            AnalysisSettingsSection.VehicleEvents,
            isBusy: true,
            isFullAnalysisRunning: false);
        Assert.False(unrelatedBusy.FullRefresh);
        Assert.True(unrelatedBusy.RebuildEvents);

        var fullRunning = AnalysisInvalidation.PlanFor(
            AnalysisSettingsSection.VehicleEvents,
            isBusy: true,
            isFullAnalysisRunning: true);
        Assert.True(fullRunning.FullRefresh);
        Assert.False(fullRunning.RebuildEvents);
    }

    [Fact]
    public void VehicleEventList_FreezeFramesOnlyFilter_ReturnsOnlyJ1939FreezeFrames()
    {
        var freeze = new VehicleEvent(
            1_000_000_000L,
            VehicleEventList.FreezeFrameKindId,
            VehicleEventCategory.Dtc,
            VehicleEventSeverity.Info,
            "SPN 100 FMI 3 freeze frame stored",
            [1],
            "ECU 0x00");
        var other = new VehicleEvent(
            2_000_000_000L,
            "dtc.j1939.active",
            VehicleEventCategory.Dtc,
            VehicleEventSeverity.Warning,
            "Active DTC",
            [2],
            "ECU 0x00");

        var list = new VehicleEventList();
        list.SetEvents([freeze, other]);
        Assert.Equal(2, list.Visible.Count);

        list.SetFilter(0, 0, "", freezeFramesOnly: true);
        Assert.True(list.FreezeFramesOnly);
        var only = Assert.Single(list.Visible);
        Assert.Equal(VehicleEventList.FreezeFrameKindId, only.Event.KindId);

        list.SetFilter(0, 0, "", freezeFramesOnly: false);
        Assert.Equal(2, list.Visible.Count);
    }

    [Fact]
    public void DbcFolderMemory_MultiFolderResolutionDeduplicatesSharedDbcsAndTracksMissing()
    {
        var memory = new DbcFolderMemory();
        var sharedDbc = @"C:\dbcs\shared.dbc";
        var extraDbc = @"C:\dbcs\extra.dbc";
        var missingDbc = @"C:\dbcs\gone.dbc";

        memory.Record(@"C:\traces\runA",
        [
            new RememberedDbc(sharedDbc, ChannelIndex: 1, MatchByPgn: true),
            new RememberedDbc(missingDbc)
        ]);
        memory.Record(@"C:\traces\runB",
        [
            new RememberedDbc(sharedDbc, ChannelIndex: 2, MatchByPgn: false),
            new RememberedDbc(extraDbc, ChannelIndex: 0, MatchByPgn: true)
        ]);

        bool Exists(string path) => !string.Equals(path, missingDbc, StringComparison.OrdinalIgnoreCase);

        var folders = new[] { @"C:\traces\runA", @"C:\traces\runB", @"C:\traces\runA" };
        var seenFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenExisting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenMissing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var existing = new List<RememberedDbc>();
        var missing = new List<string>();
        foreach (var folder in folders)
        {
            if (!seenFolders.Add(folder)) continue;
            var res = memory.Resolve(folder, Exists);
            foreach (var dbc in res.Existing)
                if (seenExisting.Add(dbc.Path)) existing.Add(dbc);
            foreach (var miss in res.Missing)
                if (seenMissing.Add(miss)) missing.Add(miss);
        }

        Assert.Equal(2, existing.Count);
        Assert.Equal(sharedDbc, existing[0].Path);
        Assert.Equal(1, existing[0].ChannelIndex);
        Assert.True(existing[0].MatchByPgn);
        Assert.Equal(extraDbc, existing[1].Path);
        Assert.Equal([missingDbc], missing);
    }

    [Fact]
    public void DiagnosticPrescan_IsForChecksSourceAtAndSeedUdsAvoidsSecondPass()
    {
        var frames = DemoTraceFactory.CreateFrames();
        Func<int, int> sourceA = _ => 0;
        Func<int, int> sourceB = _ => 1;

        var prescan = new DiagnosticPrescan(frames, [], sourceA);
        Assert.True(prescan.IsFor(frames, [], sourceA));
        Assert.False(prescan.IsFor(frames, [], sourceB));
        Assert.False(prescan.IsFor(frames, [], null));

        var seeded = Array.Empty<RbgCanInsight.Diagnostics.DiagnosticTransaction>();
        prescan.SeedUdsTransactions(seeded);
        var returned = prescan.UdsTransactions();
        Assert.Same(seeded, returned);
        Assert.False(prescan.Runs.ContainsKey("uds"));
    }

    [Fact]
    public void DiagnosticReportBuilder_PopulatesMarkersAnnotationsAndSettings()
    {
        var frames = DemoTraceFactory.CreateFrames();
        var markers = new[]
        {
            new ProjectMarker { FrameIndex = 1, TimestampSeconds = 0.01, Category = "Fault", Text = "Drop observed" }
        };
        var annotations = new[]
        {
            new ProjectAnnotation
            {
                Id = "n1",
                StartSeconds = 0.0,
                EndSeconds = 0.5,
                Title = "Cold start",
                Note = "Engine idling",
                Tags = ["startup"],
                Author = "analyst"
            }
        };
        var settings = new[]
        {
            new KeyValuePair<string, string>("J1939 UDS PGNs", "0xDA00")
        };

        var model = DiagnosticReportBuilder.Build(
            new DiagnosticReportInput("demo.asc", frames, DiagnosticReportData.Empty, [], markers, annotations, settings),
            new DiagnosticReportOptions { GeneratedText = "" });

        var notesSection = Assert.Single(model.Sections, s => s.Id == "annotations");
        Assert.Contains(notesSection.Tables, t => t.Caption == "Markers" && t.Rows.Count == 1);
        Assert.Contains(notesSection.Tables, t => t.Caption == "Annotations" && t.Rows.Count == 1);

        var appendix = Assert.Single(model.Sections, s => s.Id == "appendix");
        var table = Assert.Single(appendix.Tables);
        Assert.Contains(table.Rows, r => r[0] == "J1939 UDS PGNs" && r[1] == "0xDA00");
    }

    [Fact]
    public void PanelLayout_PreservesContentSizeAndMovesWithoutDuplicates()
    {
        var defaults = new[] { "tools", "overview", "frames" };
        var layout = PanelLayout.Default(defaults).WithSize("overview", 48);
        Assert.Equal(48, layout.Sizes["overview"]);

        var moved = layout.MoveDown("tools");
        Assert.Equal(["overview", "tools", "frames"], moved.Order);
        Assert.Equal(48, moved.Sizes["overview"]);
        Assert.Equal(["tools", "overview", "frames"], moved.MoveUp("tools").Order);
    }

    [Fact]
    public void TraceGhostRows_ForLatestRows_OrdersAndAttachesChangedPayloads()
    {
        var frames = new[]
        {
            new CanFrame(0, 0x100, [1], 0L),
            new CanFrame(0, 0x200, [10], 100_000_000L),
            new CanFrame(0, 0x100, [2], 200_000_000L),
            new CanFrame(0, 0x200, [20], 300_000_000L)
        };
        var previous = TraceFrameSelectionIndex.BuildPreviousIndices(frames).Global;
        var ghosts = TraceGhostRows.ForLatestRows(frames, previous, [2, 3], traceTimeNs: 400_000_000L, durationNs: 1_000_000_000L);
        Assert.Equal(2, ghosts.Count);
        Assert.Equal(0, ghosts[0].FrameIndex);
        Assert.Equal(2, ghosts[0].ParentFrameIndex);
        Assert.Equal(1, ghosts[1].FrameIndex);
        Assert.Equal(3, ghosts[1].ParentFrameIndex);
    }
}
