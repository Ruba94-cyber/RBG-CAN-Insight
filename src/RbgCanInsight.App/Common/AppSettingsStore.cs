using System.IO;
using System.Text.Json;
using RbgCanInsight.Analysis;

namespace RbgCanInsight.App.Common;

/// <summary>Small persisted store for cross-session app-level preferences (selected theme,
/// whether the first-run tour has been shown) that are not tied to a specific workspace preset
/// or table layout.</summary>
public static class AppSettingsStore
{
    private sealed record Settings(
        int ThemeIndex,
        bool OnboardingShown = false,
        IReadOnlyList<string>? WorkspaceOrder = null,
        bool UtilityPanelExpanded = false,
        double TraceOverviewHeight = 48,
        int SelectedNavIndex = 9, // Fresh install: simple CAN signal explorer; existing saved workspace stays unchanged.
        bool QuickPlotDetailsExpanded = true,
        double PlaybackSpeed = 1,
        double ByteMatrixOverviewHeight = 140,
        double MatrixDetailHeight = 180,
        double ByteMatrixDecodedHeight = 170,
        int TraceTimeDisplayModeIndex = 0,
        string? ReferenceTracePath = null,
        bool SignalsLinearInterpolation = false,
        int SignalsYAxisModeIndex = 0,
        bool SignalsInlineLegend = false,
        bool SignalsCumulativeReveal = false,
        int SettingsVersion = 0,
        bool ShowAdvancedViews = false,
        int NavProfileVersion = 0,
        string? DbcFolderMemoryJson = null,
        string? PanelLayoutJson = null,
        double TraceGhostSeconds = 2,
        bool NextStepsDismissed = false,
        string? J1939UdsPgns = null,
        int LanguageIndex = 0);

    /// <summary>Bumped when a stored value needs a one-time migration. Files written before 5.0.3 have no marker (0).</summary>
    private const int CurrentSettingsVersion = 1;

    /// <summary>The stable reference (baseline) trace the analyst last compared against, so a new
    /// capture can be checked against it again with one click.</summary>
    public static string? LoadReferenceTracePath() => Load().ReferenceTracePath;
    public static void SaveReferenceTracePath(string? path) => Save(Load() with { ReferenceTracePath = path });

    private static string SettingsPath => Path.Combine(AppStorage.ConfigDirectory, "app-settings.json");

    public static int LoadThemeIndex() => Load().ThemeIndex;

    public static void SaveThemeIndex(int themeIndex) => Save(Load() with { ThemeIndex = themeIndex });

    /// <summary>0 = English, 1 = Italian. Read once at startup.</summary>
    public static int LoadLanguageIndex() => Load().LanguageIndex;
    public static void SaveLanguageIndex(int languageIndex) => Save(Load() with { LanguageIndex = languageIndex });

    /// <summary>True once the first-launch tour has been completed or skipped.</summary>
    public static bool LoadOnboardingShown() => Load().OnboardingShown;

    public static void SaveOnboardingShown() => Save(Load() with { OnboardingShown = true });

    /// <summary>True once the user chose "Don't show again" on the Next steps panel.</summary>
    public static bool LoadNextStepsDismissed() => Load().NextStepsDismissed;
    public static void SaveNextStepsDismissed(bool dismissed) => Save(Load() with { NextStepsDismissed = dismissed });

    public static IReadOnlyList<string> LoadWorkspaceOrder() => Load().WorkspaceOrder ?? [];
    public static void SaveWorkspaceOrder(IReadOnlyList<string> order) =>
        Save(Load() with { WorkspaceOrder = order.ToArray() });

    public static bool LoadUtilityPanelExpanded() => Load().UtilityPanelExpanded;
    public static void SaveUtilityPanelExpanded(bool expanded) =>
        Save(Load() with { UtilityPanelExpanded = expanded });

    /// <summary>Saved density-strip height. Before 5.0.3 the default was 190, which starved the frame grid. Files
    /// without a settings-version marker (written by an older build) are migrated once: a stored 190 becomes the
    /// compact default. After that the marker is stamped, so a height the user picks later is never overridden.</summary>
    public static double LoadTraceOverviewHeight()
    {
        var settings = Load();
        if (settings.SettingsVersion < CurrentSettingsVersion)
        {
            settings = settings with
            {
                TraceOverviewHeight = Math.Abs(settings.TraceOverviewHeight - 190) < 1 ? 48 : settings.TraceOverviewHeight,
                SettingsVersion = CurrentSettingsVersion
            };
            Save(settings);
        }

        return Math.Clamp(settings.TraceOverviewHeight, 36, 520);
    }
    public static void SaveTraceOverviewHeight(double height) =>
        Save(Load() with { TraceOverviewHeight = Math.Clamp(height, 36, 520) });

    public static double LoadByteMatrixOverviewHeight() => Math.Clamp(Load().ByteMatrixOverviewHeight, 70, 420);
    public static void SaveByteMatrixOverviewHeight(double height) =>
        Save(Load() with { ByteMatrixOverviewHeight = Math.Clamp(height, 70, 420) });

    public static double LoadMatrixDetailHeight() => Math.Clamp(Load().MatrixDetailHeight, 80, 600);
    public static void SaveMatrixDetailHeight(double height) =>
        Save(Load() with { MatrixDetailHeight = Math.Clamp(height, 80, 600) });

    public static double LoadByteMatrixDecodedHeight() => Math.Clamp(Load().ByteMatrixDecodedHeight, 80, 600);
    public static void SaveByteMatrixDecodedHeight(double height) =>
        Save(Load() with { ByteMatrixDecodedHeight = Math.Clamp(height, 80, 600) });

    /// <summary>Trace grid Time column mode: 0 Absolute, 1 Relative to trace start,
    /// 2 Delta from previous frame, 3 Delta from previous frame of the same identifier.</summary>
    public static int LoadTraceTimeDisplayModeIndex() => Load().TraceTimeDisplayModeIndex;
    public static void SaveTraceTimeDisplayModeIndex(int index) =>
        Save(Load() with { TraceTimeDisplayModeIndex = index });

    /// <summary>Latest-per-ID ghost rows: fade duration in trace seconds (0 = off, default 2).</summary>
    public static double LoadTraceGhostSeconds() =>
        double.IsFinite(Load().TraceGhostSeconds) ? Math.Clamp(Load().TraceGhostSeconds, 0, 60) : 2;
    public static void SaveTraceGhostSeconds(double seconds) =>
        Save(Load() with { TraceGhostSeconds = seconds });

    /// <summary>The workspace tab open when the app was last closed, so relaunching returns to
    /// where the operator left off instead of always starting at the Dashboard.</summary>
    public static int LoadSelectedNavIndex() => Load().SelectedNavIndex;
    public static void SaveSelectedNavIndex(int index) => Save(Load() with { SelectedNavIndex = index });

    /// <summary>The persisted "Show advanced views" choice. Settings written before the Essential profile
    /// existed get Essential applied once (and are stamped, so the user's later toggle is respected);
    /// <c>AnnounceUpgrade</c> is true only for that one load of an existing install.</summary>
    public static (bool ShowAdvanced, bool AnnounceUpgrade) LoadNavProfile()
    {
        var settings = Load();
        var announce = NavigationProfile.ShouldAnnounceEssentialUpgrade(settings.NavProfileVersion, settings.OnboardingShown);
        var show = NavigationProfile.ResolveShowAdvanced(settings.ShowAdvancedViews, settings.NavProfileVersion);
        if (settings.NavProfileVersion < NavigationProfile.CurrentProfileVersion)
            Save(settings with { ShowAdvancedViews = show, NavProfileVersion = NavigationProfile.CurrentProfileVersion });
        return (show, announce);
    }

    public static void SaveShowAdvancedViews(bool show) =>
        Save(Load() with { ShowAdvancedViews = show, NavProfileVersion = NavigationProfile.CurrentProfileVersion });

    /// <summary>Reorderable/resizable panel layout of the Trace, Signals and DBC Manager views. Corrupt or missing data gives defaults.</summary>
    public static PanelLayoutSet LoadPanelLayouts() => PanelLayoutSet.FromJson(Load().PanelLayoutJson);
    public static void SavePanelLayouts(PanelLayoutSet layouts) =>
        Update(s => s with { PanelLayoutJson = layouts.Count == 0 ? null : layouts.ToJson() });

    /// <summary>Persists both the preferred trace density-strip height and the panel layout set in one atomic write.</summary>
    public static void SaveTraceOverviewAndPanelLayouts(double traceOverviewHeight, PanelLayoutSet layouts) =>
        Update(s => s with
        {
            TraceOverviewHeight = Math.Clamp(traceOverviewHeight, 36, 520),
            PanelLayoutJson = layouts.Count == 0 ? null : layouts.ToJson()
        });

    /// <summary>Persists all window-close preferences in a single atomic write instead of separate read-modify-write passes.</summary>
    public static void SaveWindowCloseState(
        bool utilityPanelExpanded,
        double traceOverviewHeight,
        double byteMatrixOverviewHeight,
        int selectedNavIndex,
        bool linear,
        int yAxisMode,
        bool legend,
        bool cumulative) =>
        Update(s => s with
        {
            UtilityPanelExpanded = utilityPanelExpanded,
            TraceOverviewHeight = Math.Clamp(traceOverviewHeight, 36, 520),
            ByteMatrixOverviewHeight = Math.Clamp(byteMatrixOverviewHeight, 70, 420),
            SelectedNavIndex = selectedNavIndex,
            SignalsLinearInterpolation = linear,
            SignalsYAxisModeIndex = Math.Clamp(yAxisMode, 0, 2),
            SignalsInlineLegend = legend,
            SignalsCumulativeReveal = cumulative
        });

    /// <summary>Per-folder DBC memory (file paths, local to this user only). Corrupt or missing data gives an empty memory.</summary>
    public static DbcFolderMemory LoadDbcFolderMemory() => DbcFolderMemory.FromJson(Load().DbcFolderMemoryJson);
    public static void SaveDbcFolderMemory(DbcFolderMemory memory) =>
        Save(Load() with { DbcFolderMemoryJson = memory.ToJson() });

    /// <summary>Whether the Quick Plot window's details panel (DBC description, scaling, value
    /// table, observed statistics) was left open, remembered across every Quick Plot window since
    /// it is a per-feature preference, not a per-signal one.</summary>
    public static bool LoadQuickPlotDetailsExpanded() => Load().QuickPlotDetailsExpanded;
    public static void SaveQuickPlotDetailsExpanded(bool expanded) =>
        Save(Load() with { QuickPlotDetailsExpanded = expanded });

    /// <summary>PGNs the analyst confirmed as carrying UDS over J1939 (hexadecimal, comma separated). No default.</summary>
    public static string LoadJ1939UdsPgns() => Load().J1939UdsPgns ?? "";
    public static void SaveJ1939UdsPgns(string text) =>
        Save(Load() with { J1939UdsPgns = string.IsNullOrWhiteSpace(text) ? null : text });

    /// <summary>Shared playback speed for every offline transport control (Trace, Signals &amp;
    /// Plot, Byte Matrix, Quick Plot) — see <see cref="PlaybackSpeedStore"/>.</summary>
    public static double LoadPlaybackSpeed() => Load().PlaybackSpeed;
    public static void SavePlaybackSpeed(double speed) => Save(Load() with { PlaybackSpeed = speed });

    /// <summary>Only visual chart preferences persist across launches;
    /// search and visibility filters deliberately start clear, so users
    /// cannot accidentally hide recorded evidence on the next session.</summary>
    public static (bool Linear, int YAxisMode, bool Legend, bool Cumulative)
        LoadSignalsChartPreferences()
    {
        var s = Load();
        return (s.SignalsLinearInterpolation,
            Math.Clamp(s.SignalsYAxisModeIndex, 0, 2),
            s.SignalsInlineLegend, s.SignalsCumulativeReveal);
    }

    public static void SaveSignalsChartPreferences(
        bool linear, int yAxisMode, bool legend, bool cumulative)
    {
        var s = Load();
        Save(s with
        {
            SignalsLinearInterpolation = linear,
            SignalsYAxisModeIndex = Math.Clamp(yAxisMode, 0, 2),
            SignalsInlineLegend = legend,
            SignalsCumulativeReveal = cumulative
        });
    }

    private static readonly object CacheLock = new();
    private static (string Path, long Ticks, Settings Value)? _cache;

    private static void Update(Func<Settings, Settings> mutate)
    {
        lock (CacheLock)
        {
            Save(mutate(LoadUnlocked()));
        }
    }

    private static Settings Load()
    {
        lock (CacheLock)
        {
            return LoadUnlocked();
        }
    }

    private static Settings LoadUnlocked()
    {
        try
        {
            var path = SettingsPath;
            if (!File.Exists(path)) return new Settings(0);
            var ticks = File.GetLastWriteTimeUtc(path).Ticks;
            if (_cache is { } hit && string.Equals(hit.Path, path, StringComparison.OrdinalIgnoreCase) && hit.Ticks == ticks)
                return hit.Value;
            var loaded = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? new Settings(0);
            _cache = (path, ticks, loaded);
            return loaded;
        }
        catch
        {
            return new Settings(0);
        }
    }

    /// <summary>Writes <paramref name="content"/> to a sibling temp file and replaces <paramref name="path"/>
    /// atomically so a crash or power loss never leaves a truncated settings file.</summary>
    internal static void WriteAtomic(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, content);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
                // Best effort cleanup of leftover temp file.
            }
        }
    }

    private static void Save(Settings settings)
    {
        try
        {
            var path = SettingsPath;
            WriteAtomic(path, JsonSerializer.Serialize(settings));
            var ticks = File.GetLastWriteTimeUtc(path).Ticks;
            lock (CacheLock)
            {
                _cache = (path, ticks, settings);
            }
        }
        catch
        {
            // Best effort: settings persistence is convenience-only.
        }
    }
}
