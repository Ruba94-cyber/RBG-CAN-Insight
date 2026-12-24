using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RbgCanInsight.Analysis;
using RbgCanInsight.App.Common;
using RbgCanInsight.App.Localization;
using RbgCanInsight.App.ViewModels;

namespace RbgCanInsight.App;

/// <summary>What the user picked on the welcome window.</summary>
public enum WelcomeChoice { OpenDemo, OpenFile, Skip }

/// <summary>
/// Interactive 12-chapter guided onboarding for RBG CAN Insight with live demo integration.
/// Closing it any way (including Esc) counts as Skip and records that the welcome was shown, so it
/// never comes back on its own; it can be reopened anytime with F1 or the "Interactive guide" button.
/// Nothing is loaded from disk in the constructor, so opening and clicking Skip stays instant.
/// </summary>
public partial class OnboardingWindow : Window
{
    private readonly MainViewModel? _viewModel;
    private readonly List<GuideChapter> _chapters;
    private readonly HashSet<int> _visited = [];
    private int _currentIndex;
    private bool _syncingSelection;
    private bool _actionBusy;

    public OnboardingWindow() : this(null) { }

    public OnboardingWindow(MainViewModel? viewModel)
    {
        _viewModel = viewModel;
        _chapters = InChosenLanguage(BuildChapters());

        InitializeComponent();
        TitleBarTheme.Hook(this);

        ChapterList.ItemsSource = _chapters;

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        Closed += (_, _) =>
        {
            if (_viewModel is not null)
            {
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            }
            AppSettingsStore.SaveOnboardingShown();
        };

        UpdateDemoStatus();
        GoToChapter(0);
    }

    /// <summary>The picked action. Skip unless a bottom quick-choice button was used.</summary>
    public WelcomeChoice Choice { get; private set; } = WelcomeChoice.Skip;

    /// <summary>Total number of chapters in the interactive guide.</summary>
    public int ChapterCount => _chapters.Count;

    private void Choose(WelcomeChoice choice)
    {
        Choice = choice;
        Close();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.FrameCount)
            or nameof(MainViewModel.TraceName)
            or nameof(MainViewModel.DbcSummary)
            or nameof(MainViewModel.IsBusy)
            or nameof(MainViewModel.BusyText))
        {
            Dispatcher.BeginInvoke(UpdateDemoStatus);
        }
    }

    private void UpdateDemoStatus()
    {
        if (_viewModel is null)
        {
            DemoStatusBadge.Text = UiText.Message("Standalone");
            DemoStatusText.Text = UiText.Message("Open via main window to load interactively.");
            LoadDemoTourButton.IsEnabled = false;
            return;
        }

        if (_actionBusy || _viewModel.IsBusy)
        {
            DemoStatusBadge.Text = UiText.Message("Loading");
            DemoStatusText.Text = UiText.Message(string.IsNullOrWhiteSpace(_viewModel.BusyText)
                ? "Loading demo bundle…"
                : _viewModel.BusyText);
            LoadDemoTourButton.IsEnabled = false;
            TryStepButton.IsEnabled = false;
            return;
        }

        LoadDemoTourButton.IsEnabled = true;
        TryStepButton.IsEnabled = true;

        if (_viewModel.Frames.Count > 0)
        {
            DemoStatusBadge.Text = UiText.Message("Loaded");
            var traceLabel = string.IsNullOrWhiteSpace(_viewModel.TraceName) ? "Trace" : _viewModel.TraceName;
            DemoStatusText.Text =
                UiText.Message($"{traceLabel} · {_viewModel.Frames.Count:N0} frames · {_viewModel.DbcDatabases.Count} DBC · {_viewModel.Mapping.CatalogCount} CDD/ODX");
        }
        else
        {
            DemoStatusBadge.Text = UiText.Message("Ready");
            DemoStatusText.Text = UiText.Message("Not loaded yet — click below to load all 3 files.");
        }
    }

    private void GoToChapter(int index)
    {
        if (index < 0 || index >= _chapters.Count) return;

        _currentIndex = index;
        var chapter = _chapters[index];
        _visited.Add(index);
        chapter.MarkVisited();

        _syncingSelection = true;
        try
        {
            ChapterList.SelectedIndex = index;
            ChapterList.ScrollIntoView(chapter);
        }
        finally
        {
            _syncingSelection = false;
        }

        ProgressText.Text = UiText.Message($"Chapter {index + 1} of {_chapters.Count} · {_visited.Count}/{_chapters.Count} explored");
        TourProgressBar.Maximum = _chapters.Count;
        TourProgressBar.Value = index + 1;

        StepKicker.Text = UiText.Message($"CHAPTER {index + 1} OF {_chapters.Count} · {chapter.Section}");
        StepTitle.Text = chapter.Title;
        StepBody.Text = chapter.Body;
        ExampleTitle.Text = chapter.ExampleTitle;
        ExampleBody.Text = chapter.ExampleBody;
        TryStepButton.Content = chapter.ActionLabel;
        ActionFeedbackText.Text = chapter.ActionHint;
        TipBody.Text = chapter.Tip;

        BackButton.IsEnabled = index > 0;
        NextButton.Content = UiText.Message(index == _chapters.Count - 1 ? "Finish ✓" : "Next ▶");
        NextButton.SetValue(System.Windows.Automation.AutomationProperties.NameProperty,
            index == _chapters.Count - 1 ? "Finish interactive guide" : "Next chapter");

        ContentScrollViewer.ScrollToHome();
    }

    private void OnChapterSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection) return;
        if (ChapterList.SelectedIndex >= 0 && ChapterList.SelectedIndex != _currentIndex)
        {
            GoToChapter(ChapterList.SelectedIndex);
        }
    }

    private async Task<bool> EnsureDemoLoadedAsync(bool forceLoad)
    {
        if (_viewModel is null)
        {
            ActionFeedbackText.Text = UiText.Message("Interactive workspace actions require opening this guide from the main window.");
            return false;
        }

        if (!forceLoad && _viewModel.Frames.Count > 0)
        {
            return true;
        }

        _actionBusy = true;
        UpdateDemoStatus();
        try
        {
            ActionFeedbackText.Text = UiText.Message("Loading bundled demo (demo.asc, demo.dbc, demo.cdd)…");
            await _viewModel.OpenDemoAsync();
            return _viewModel.Frames.Count > 0;
        }
        catch (Exception ex)
        {
            ActionFeedbackText.Text = UiText.Message($"Could not load demo bundle: {ex.Message}");
            return false;
        }
        finally
        {
            _actionBusy = false;
            UpdateDemoStatus();
        }
    }

    private async void OnLoadDemoTourClick(object sender, RoutedEventArgs e)
    {
        if (_actionBusy) return;
        if (await EnsureDemoLoadedAsync(forceLoad: true) && _viewModel is not null)
        {
            ActionFeedbackText.Text =
                UiText.Message($"Loaded {_viewModel.Frames.Count:N0} frames, {_viewModel.DbcDatabases.Count} DBC ({_viewModel.DbcSignals.Count} signals), and {_viewModel.Mapping.CatalogCount} CDD catalog. Guide stays open so you can explore every chapter.");
        }
    }

    private async void OnTryStepClick(object sender, RoutedEventArgs e)
    {
        if (_actionBusy) return;
        var chapter = _chapters[_currentIndex];
        if (!await EnsureDemoLoadedAsync(forceLoad: false) || _viewModel is null)
        {
            return;
        }

        _actionBusy = true;
        UpdateDemoStatus();
        try
        {
            ActionFeedbackText.Text = UiText.Message(chapter.Execute(_viewModel));
        }
        catch (Exception ex)
        {
            ActionFeedbackText.Text = UiText.Message($"Action could not complete: {ex.Message}");
        }
        finally
        {
            _actionBusy = false;
            UpdateDemoStatus();
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (_currentIndex > 0) GoToChapter(_currentIndex - 1);
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (_currentIndex < _chapters.Count - 1)
            GoToChapter(_currentIndex + 1);
        else
            Choose(WelcomeChoice.Skip);
    }

    private void OnOpenDemoClick(object sender, RoutedEventArgs e) => Choose(WelcomeChoice.OpenDemo);

    private void OnOpenFileClick(object sender, RoutedEventArgs e) => Choose(WelcomeChoice.OpenFile);

    private void OnSkipClick(object sender, RoutedEventArgs e) => Choose(WelcomeChoice.Skip);

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Choose(WelcomeChoice.Skip);
            return;
        }

        if ((e.Key == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt) || e.Key == Key.PageUp)
        {
            if (_currentIndex > 0)
            {
                GoToChapter(_currentIndex - 1);
                e.Handled = true;
            }
            return;
        }

        if ((e.Key == Key.Right && Keyboard.Modifiers == ModifierKeys.Alt) || e.Key == Key.PageDown)
        {
            if (_currentIndex < _chapters.Count - 1)
            {
                GoToChapter(_currentIndex + 1);
                e.Handled = true;
            }
        }
    }

    private sealed class GuideChapter : ObservableObject
    {
        private bool _isVisited;

        public required int Number { get; init; }
        public required string Section { get; set; }
        public required string ShortTitle { get; set; }
        public required string Title { get; set; }
        public required string Body { get; set; }
        public required string ExampleTitle { get; set; }
        public required string ExampleBody { get; set; }
        public required string ActionLabel { get; set; }
        public required string ActionHint { get; set; }
        public required string Tip { get; set; }
        public required Func<MainViewModel, string> Execute { get; init; }

        public string NumberText => Number.ToString();
        public string VisitedGlyph => _isVisited ? "✓" : string.Empty;

        public void MarkVisited()
        {
            if (!_isVisited)
            {
                _isVisited = true;
                OnPropertyChanged(nameof(VisitedGlyph));
            }
        }
    }

    /// <summary>The Italian guide replaces the texts only: the actions of the chapters are the same.</summary>
    private static List<GuideChapter> InChosenLanguage(List<GuideChapter> chapters)
    {
        if (UiText.ItalianGuide() is not { } italian) return chapters;
        for (var i = 0; i < chapters.Count && i < italian.Count; i++)
        {
            var (chapter, text) = (chapters[i], italian[i]);
            chapter.Section = text[nameof(GuideChapter.Section)];
            chapter.ShortTitle = text[nameof(GuideChapter.ShortTitle)];
            chapter.Title = text[nameof(GuideChapter.Title)];
            chapter.Body = text[nameof(GuideChapter.Body)];
            chapter.ExampleTitle = text[nameof(GuideChapter.ExampleTitle)];
            chapter.ExampleBody = text[nameof(GuideChapter.ExampleBody)];
            chapter.ActionLabel = text[nameof(GuideChapter.ActionLabel)];
            chapter.ActionHint = text[nameof(GuideChapter.ActionHint)];
            chapter.Tip = text[nameof(GuideChapter.Tip)];
        }
        return chapters;
    }

    private static List<GuideChapter> BuildChapters() =>
    [
        new GuideChapter
        {
            Number = 1,
            Section = "GETTING STARTED",
            ShortTitle = "Welcome & Formats",
            Title = "Welcome to RBG CAN Insight — Offline & Format Guide",
            Body =
                "RBG CAN Insight is a 100% offline engineering studio for recorded CAN, CAN FD, CAN XL, LIN, FlexRay, and DoIP captures. " +
                "Your traces, DBCs, and diagnostic catalogs never leave your machine — no telemetry, no cloud uploads, and zero network calls.\n\n" +
                "Supported input formats:\n" +
                "• Traces: Vector ASCII (.asc), Vector binary (.blf), ASAM MDF4 (.mf4/.mdf), PCAN trace (.trc), CSV (.csv), candump (.log/.txt), and SocketCAN/DoIP captures (.pcap/.pcapng).\n" +
                "• Databases: CAN DBC (.dbc) and AUTOSAR ARXML (.arxml).\n" +
                "• Diagnostic catalogs: Vector CANdela (.cdd), ASAM ODX (.odx), and packed PDX (.pdx).\n" +
                "• Vector project metadata: .cfg, .xvp panels, and .vsysvar system variables (imported non-destructively).",
            ExampleTitle = "INCLUDED SYNTHETIC DEMO BUNDLE (SAFE TO EXPLORE)",
            ExampleBody =
                "demo.asc  — 4,580 frames over 30.000 s (synthetic, no real vehicle data)\n" +
                "            • Periodic CAN IDs: 0x100, 0x200, 0x300\n" +
                "            • UDS 11-bit (0x7E0/0x7E8), UDS 29-bit (0x18DA10F1/0x18DAF110)\n" +
                "            • J1939 DM1 (0x18FECA00), ErrorFrames (~14.3 s), Reset gap (21.95–23.50 s)\n" +
                "demo.dbc  — 3 messages / 8 signals (EngineData, VehicleData, BodyStatus)\n" +
                "demo.cdd  — DemoEngineEcu catalog (DIDs F190/F186, Routine FF00, DTC P0123)",
            ActionLabel = "Open Dashboard with demo",
            ActionHint = "Loads the demo bundle if needed and opens the Dashboard behind this guide.",
            Tip =
                "You can keep this guide open while clicking around the workspace behind it! Press F1 anytime to reopen it, or use Alt+Left / Alt+Right (PageUp / PageDown) to flip chapters.",
            Execute = vm =>
            {
                vm.SelectedNavIndex = NavigationProfile.DashboardIndex;
                return $"Dashboard active with {vm.Frames.Count:N0} frames, {vm.DbcDatabases.Count} DBC, and {vm.Mapping.CatalogCount} catalog loaded.";
            }
        },
        new GuideChapter
        {
            Number = 2,
            Section = "SESSION & IMPORT",
            ShortTitle = "Dashboard & Multi-File",
            Title = "Dashboard, Multi-File Sessions, DBC Memory & Vector Import",
            Body =
                "The Dashboard gives an instant health snapshot of every loaded recording, DBC coverage, and diagnostic finding. " +
                "You can open multiple trace files at once as a single aligned session — choose time-merge or sequential mode, focus on one logger source, or remove a source without reloading the rest.\n\n" +
                "DBC Folder Memory remembers which DBC(s), channel index, and J1939 PGN matching mode you last used for each trace folder. " +
                "When you open another recording from that folder, the matching databases load automatically (and missing files are clearly reported).\n\n" +
                "Importing Vector configurations (.cfg, .xvp, .vsysvar) is read-only: your original Vector files are never modified.",
            ExampleTitle = "DEMO WORKSPACE COUNTS & SESSION EXAMPLES",
            ExampleBody =
                "Single-file session : demo.asc (Logger 1, Ch 1, 30.000 s)\n" +
                "Auto-paired DBC     : demo.dbc (BU_: ECM BCM)\n" +
                "Auto-paired CDD     : demo.cdd (ECU: DemoEngineEcu)\n" +
                "Dashboard quick-links: Load trace · Open session folder · Open demo ·\n" +
                "                       UDS failures · Export for AI · Search (Ctrl+K)",
            ActionLabel = "Inspect Dashboard",
            ActionHint = "Switches to the Dashboard so you can inspect source rows and quick actions.",
            Tip =
                "Select multiple .asc/.blf/.mf4 files in the Open dialog to merge them into one session. Use 'Open session folder…' to discover split logger-card recordings automatically.",
            Execute = vm =>
            {
                vm.SelectedNavIndex = NavigationProfile.DashboardIndex;
                return $"Dashboard shows {vm.TraceSummary} · {vm.DbcSummary} · {vm.Mapping.CatalogCount} catalog(s).";
            }
        },
        new GuideChapter
        {
            Number = 3,
            Section = "RAW TRAFFIC",
            ShortTitle = "Trace Explorer",
            Title = "Trace Explorer — Latest per ID, Ghost Rows & Search",
            Body =
                "The Trace workspace displays every frame in a virtualized grid capable of handling huge multi-megabyte captures.\n\n" +
                "• View modes: All frames (chronological log), Latest per ID (fixed CANalyzer-style rows updated in place), and Changes only (hides duplicate consecutive payloads).\n" +
                "• Ghost Rows (Latest per ID): briefly fade and retain the previous payload right beneath an updated row (configurable 1–10 s or Off) so transient flips never vanish before you spot them.\n" +
                "• Search & Quick Lenses: filter by hex ID, signal/message name, payload bytes, or keywords like 'uds', 'uds:neg', 'error', 'fd', 'remote', and 'unmatched'.\n" +
                "• Bookmark Rules & Panels: define editable colour/bookmark rules, toggle Absolute / Relative / Δ prev / Δ same-ID timestamps, and expand Replay Tools or Source Explorer only when needed.",
            ExampleTitle = "TRY THESE IN demo.asc TRACE EXPLORER",
            ExampleBody =
                "0x100 EngineData  : 10 ms cycle · EngineSpeed, Throttle, EngineState\n" +
                "0x200 VehicleData : 20 ms cycle · VehicleSpeed, Gear\n" +
                "0x300 BodyStatus  : 100 ms cycle · CoolantTemp, FuelLevel, DoorOpen\n" +
                "Quick query 'uds'     → shows 0x7E0/0x7E8 & 0x18DA10F1/0x18DAF110\n" +
                "Quick query 'uds:neg' → 8.0 s NRC 0x31 (RC FF00) & 16.0 s NRC 0x37 (SecAcc)\n" +
                "Quick query 'error'   → 3 ErrorFrames at 14.300 s, 14.310 s, 14.550 s",
            ActionLabel = "Open Trace (Latest per ID)",
            ActionHint = "Navigates to Trace Explorer in Latest per ID mode with Ghost Rows active.",
            Tip =
                "Shortcuts in Trace: Ctrl+F focuses search, F3 / Shift+F3 jumps between matches, Ctrl+G jumps to a timestamp (e.g. 21.9), M toggles a frame marker, and Space toggles playback.",
            Execute = vm =>
            {
                vm.Trace.SearchText = string.Empty;
                vm.Trace.ViewModeIndex = 1; // Latest per ID
                vm.Trace.ApplyFilterCommand.Execute(null);
                vm.SelectedNavIndex = NavigationProfile.TraceIndex;
                return "Trace Explorer opened in Latest per ID mode (Ghost Rows active). Try typing 'uds:neg' or 'error' in the search box.";
            }
        },
        new GuideChapter
        {
            Number = 4,
            Section = "SIGNAL DEFINITIONS",
            ShortTitle = "DBC Manager",
            Title = "DBC Manager & Signal Decoding",
            Body =
                "The DBC Manager loads one or more CAN DBC or AUTOSAR ARXML files, showing parse warnings, message coverage against the open trace, nominal cycle times (GenMsgCycleTime), bit layout, scaling, offsets, ranges, and value tables (VAL_).\n\n" +
                "Per-database options let you scope a DBC to a specific CAN channel (e.g. Ch 1 only) or enable J1939 PGN matching so frames match by 18-bit PGN instead of the full 29-bit identifier. " +
                "Built-in Signal Inspector, Value Explorer, Bit-Position Workbook Export (.xlsx), DBC Diff/Merge, and Consistency Checks (DBC-0xx rules) help catch overlapping bits or missing value tables before trusting a plot.",
            ExampleTitle = "EXACT DEFINITIONS INSIDE demo.dbc",
            ExampleBody =
                "BO_ 256 (0x100) EngineData  [ECM, 8 B, 10 ms]\n" +
                "  EngineSpeed : 0|16@1+  (0.25, 0)   [0..16383.75] rpm\n" +
                "  Throttle    : 16|8@1+  (0.4, 0)    [0..100] %\n" +
                "  EngineState : 24|2@1+  (1, 0)      0=Off, 1=Cranking, 2=Running\n\n" +
                "BO_ 512 (0x200) VehicleData [BCM, 8 B, 20 ms]\n" +
                "  VehicleSpeed: 0|16@1+  (0.01, 0)   [0..250] km/h\n" +
                "  Gear        : 16|4@1+  (1, 0)      0=Neutral, 1..4, 15=Reverse\n\n" +
                "BO_ 768 (0x300) BodyStatus  [BCM, 8 B, 100 ms]\n" +
                "  CoolantTemp : 0|8@1+   (1, -40)    [-40..215] degC\n" +
                "  FuelLevel   : 8|8@1+   (0.4, 0)    [0..100] %\n" +
                "  DoorOpen    : 16|1@1+  (1, 0)      0=Closed, 1=Open (open 18.0–18.8 s)",
            ActionLabel = "Open DBC Manager",
            ActionHint = "Opens the DBC Manager showing EngineData, VehicleData, and BodyStatus.",
            Tip =
                "Use the DBC Inspector to verify raw-to-physical limits and bit order (Intel vs Motorola). Right-click any message to jump straight to its frames in Trace.",
            Execute = vm =>
            {
                vm.SelectedNavIndex = NavigationProfile.DbcManagerIndex;
                return $"DBC Manager active: {vm.DbcDatabases.Count} database(s), {vm.DbcSignals.Count} signal definition(s) matched against the demo trace.";
            }
        },
        new GuideChapter
        {
            Number = 5,
            Section = "VISUAL ANALYSIS",
            ShortTitle = "Signals & Plot",
            Title = "Signals Plot — Fit-All, Moving Playhead & Event Strip",
            Body =
                "Signals & Plot renders decoded physical timelines with a colorblind-safe 8-hue palette that adapts to Dark, Light, and High Contrast themes (dark ink-on-light canvas in Light mode; dark canvas with bright axes in Dark & High Contrast).\n\n" +
                "Key features:\n" +
                "• Fit-All & Zoom: mouse wheel zooms around the pointer; drag pans; Fit-All (Ctrl+0) snaps back to the full 30 s capture.\n" +
                "• Moving Playhead & Cursors: scrub or press Space to replay while watching exact values at the playhead and reading Δt / Δy between cursors.\n" +
                "• Event Strip: plots diagnostic events, DTC changes, error bursts, and reset silence gaps right beneath the signal traces so cause and effect line up visually.\n" +
                "• Quick Plot (Ctrl+Enter): pop out any single signal with full stats and histogram.",
            ExampleTitle = "SIGNALS TO WATCH IN demo.asc + demo.dbc",
            ExampleBody =
                "EngineSpeed  : ramps 800..3200 rpm triangle wave (period 12 s); 0 when Off (<0.5 s)\n" +
                "Throttle     : 15..75 % triangle wave (period 9 s)\n" +
                "VehicleSpeed : accelerates 0..90 km/h from 2.0 s\n" +
                "Gear         : steps 0 (Neutral) → 1 → 2 → 3 → 4 → 3 → 2\n" +
                "CoolantTemp  : warms 20 °C → 90 °C; DoorOpen pulses 1 at 18.0–18.8 s\n" +
                "Reset Gap    : flat silence on all signals from 21.95 s to 23.50 s",
            ActionLabel = "Plot demo signals & Fit-All",
            ActionHint = "Opens Signals & Plot, plots EngineSpeed, Throttle & VehicleSpeed, and fits all 30 s.",
            Tip =
                "Shortcuts in Signals: Ctrl+0 resets zoom (Fit-All), F3 / Shift+F3 steps to the next/previous value change, Ctrl+Enter opens Quick Plot, and Space starts/pauses replay.",
            Execute = vm =>
            {
                vm.Signals.SearchText = string.Empty;
                var targets = new[] { "EngineSpeed", "Throttle", "VehicleSpeed" };
                var plotted = new List<string>();
                foreach (var series in vm.Signals.AllSeries)
                {
                    if (targets.Contains(series.SignalName, StringComparer.OrdinalIgnoreCase))
                    {
                        series.IsPlotted = true;
                        if (!plotted.Contains(series.SignalName)) plotted.Add(series.SignalName);
                    }
                }
                vm.SelectedNavIndex = NavigationProfile.SignalsIndex;
                vm.Signals.FitAllCommand.Execute(null);
                return plotted.Count > 0
                    ? $"Plotted {string.Join(", ", plotted)} and ran Fit-All across the 30 s demo capture."
                    : "Opened Signals & Plot. Load demo.dbc to plot decoded physical signals.";
            }
        },
        new GuideChapter
        {
            Number = 6,
            Section = "DISCOVERY & HEALTH",
            ShortTitle = "CAN Explorer & Bus Health",
            Title = "CAN Explorer, Byte Matrix & Bus Health Analysis",
            Body =
                "When you don't have a complete DBC — or you want to verify bus timing integrity — three complementary views help:\n\n" +
                "• CAN Explorer (Essential): beginner-friendly entry workspace to browse changing signals, inspect decoded values, and spot activity quickly.\n" +
                "• Byte Matrix (Advanced): heat-map view of raw bytes D0–D7 per CAN ID, making counters, checksums, and bit-flips jump out visually.\n" +
                "• Statistics & Trace Health (Advanced): per-ID frame counts, average/min/max cycle time, jitter, std-dev, bursts, assumed-bitrate bus load, and chronological timing incidents with estimated missing frames.",
            ExampleTitle = "REAL ANOMALIES PLANTED IN demo.asc",
            ExampleBody =
                "1) Bus Error Burst (~14.3 s)\n" +
                "   14.300 s : CAN 1 ErrorFrame\n" +
                "   14.310 s : CAN 1 ErrorFrame\n" +
                "   14.550 s : CAN 1 ErrorFrame\n\n" +
                "2) ECU HardReset & Silence Gap (~21.95–23.50 s)\n" +
                "   21.900 s : 0x7E0  02 11 01  (ECUReset: HardReset)\n" +
                "   21.950 s : 0x7E8  02 51 01  (Positive response)\n" +
                "   21.950 → 23.500 s : 1.55 s total bus silence (~155 missing 0x100 frames!)\n" +
                "   23.500 s : EngineState restarts in Cranking (1) then Running (2)",
            ActionLabel = "Open CAN Explorer",
            ActionHint = "Opens CAN Explorer and summarizes detected error frames in the demo trace.",
            Tip =
                "Toggle 'Show advanced views' in the navigation rail to unlock Byte Matrix, Change Matrix, Statistics, UDS Analysis, Data Studio, and Events & Diagnostics.",
            Execute = vm =>
            {
                var errorFrames = vm.Frames.Count(f => f.IsError);
                vm.SelectedNavIndex = NavigationProfile.InvestigationNavIndex;
                return $"CAN Explorer active ({vm.Frames.Count:N0} frames, {errorFrames} ErrorFrame(s) around 14.3 s). Enable 'Show advanced views' for Byte Matrix & Statistics.";
            }
        },
        new GuideChapter
        {
            Number = 7,
            Section = "DIAGNOSTICS",
            ShortTitle = "UDS, ISO-TP, J1939 & DoIP",
            Title = "UDS Conversations, ISO-TP, OBD-II, J1939 & DoIP",
            Body =
                "The UDS Analysis workspace turns raw CAN frames into structured diagnostics across 13 sub-views: Conversations, Overview, Transactions, DID samples, Fault memory, Routines, UDS↔CAN, Transport, Findings, Sequence, ECU snapshot, Catalog coverage, and Catalog definitions.\n\n" +
                "• ISO-TP Reassembly: automatically joins Single Frame (SF), First Frame (FF), Flow Control (FC), and Consecutive Frames (CF) — flagging timeouts or sequence mismatches.\n" +
                "• Multi-protocol: supports 11-bit & 29-bit UDS, OBD-II, J1939 (DM1/DM2, BAM/RTS-CTS), and DoIP from PCAP/PCAPNG captures.\n" +
                "• Certainty & Query Language: every conversation shows evidence badges and supports structured queries like 'svc=22 did=F190', 'nrc=31|37', or 'dtc=P0123'.\n" +
                "• Raw Frame Jump: click 'Open raw frames' on any transaction to jump to the exact source frame in Trace.",
            ExampleTitle = "7 REAL UDS & J1939 EXCHANGES IN demo.asc",
            ExampleBody =
                " 5.0 s  0x7E0→0x7E8  0x10 0x03          ExtendedDiagnosticSession (OK)\n" +
                " 5.5 s  0x7E0→0x7E8  0x22 0xF190        Multi-frame ISO-TP VIN (FF+FC+CF):\n" +
                "                                        \"DEMOVIN0000000001\"\n" +
                " 6.5 s  0x7E0→0x7E8  0x19 0x02 0xFF     ReadDTCInformation → P0123 (0x2F)\n" +
                " 8.0 s  0x7E0→0x7E8  0x31 0x01 0xFF00   RoutineControl → NRC 0x31 (OutOfRange)\n" +
                " 9.0 s  18DA10F1→F110 0x22 0xF186       29-bit ActiveSession → 0x03\n" +
                "10–15 s 0x18FECA00   J1939 DM1 (1 Hz)   SPN 110 / FMI 3, MIL ON\n" +
                "16.0 s  0x7E0→0x7E8  0x27 0x01          SecurityAccess → NRC 0x37 (TimeDelay)\n" +
                "21.9 s  0x7E0→0x7E8  0x11 0x01          HardReset → 0x51 0x01 + 1.55 s silence",
            ActionLabel = "Open UDS Conversations",
            ActionHint = "Reveals Advanced views and opens UDS Analysis on the Conversations view.",
            Tip =
                "In UDS ↔ CAN correlation view, press F3 / Shift+F3 to jump through evidence pairs. Press Esc inside the UDS search box to clear filters quickly.",
            Execute = vm =>
            {
                vm.ShowAdvancedViews = true;
                vm.Uds.SelectedViewIndex = 0; // Conversations
                vm.Uds.SearchText = string.Empty;
                vm.SelectedNavIndex = NavigationProfile.UdsIndex;
                return $"UDS Analysis (Conversations) active — {vm.Uds.ConversationRows.Count} conversation(s) decoded from demo.asc.";
            }
        },
        new GuideChapter
        {
            Number = 8,
            Section = "CATALOGS & CORRELATION",
            ShortTitle = "CDD/ODX & DID Mapping",
            Title = "CDD/ODX Catalogs, DID Mapping & UDS ↔ CAN Correlation",
            Body =
                "Loading a Vector CANdela (.cdd), ASAM ODX (.odx), or PDX (.pdx) catalog enriches raw UDS bytes with engineering names, scaling formulas, units, text tables, routine parameters, and DTC snapshot/extended-data layouts.\n\n" +
                "In the DID ↔ CAN Mapping workspace, you can:\n" +
                "• Browse every DID definition across all loaded catalogs.\n" +
                "• Auto-correlate DID samples against decoded DBC signals using timestamped evidence — statistical fit alone is never marked as verified without source provenance.\n" +
                "• Review status tags (Suggested, Confirmed, To verify, Rejected, Unmatched), save reviewed snapshots (.rbgmap.json), export CSV, and export full engineering PAR hierarchies to Excel (.xlsx).",
            ExampleTitle = "CATALOG ITEMS DEFINED IN demo.cdd (DemoEngineEcu)",
            ExampleBody =
                "ECU             : DemoEngineEcu\n" +
                "DID 0xF190      : VehicleIdentificationNumber (ASCII 17 B → DEMOVIN0000000001)\n" +
                "DID 0xF186      : ActiveDiagnosticSession (1=default, 2=prog, 3=extended)\n" +
                "Routine 0xFF00  : CheckProgrammingPreconditions (in: Mode, out: Result)\n" +
                "Services        : 0x10 (01/02/03), 0x27 (01/02), 0x11 (01 HardReset)\n" +
                "DTC P0123       : Throttle position sensor circuit high\n" +
                "                  Snapshot #1: EngineSpeed (rpm), CoolantTemp (degC)\n" +
                "                  ExtData  #1: OccurrenceCounter",
            ActionLabel = "Open DID ↔ CAN Mapping",
            ActionHint = "Reveals Advanced views and opens the DID ↔ CAN Mapping workspace with demo.cdd.",
            Tip =
                "Catalog definitions also power 'Check CDD/ODX' (CAT-0xx rules) and ODX 2.2 export. Every decoded UDS field links back to its exact original CAN source frame.",
            Execute = vm =>
            {
                vm.ShowAdvancedViews = true;
                vm.SelectedNavIndex = NavigationProfile.MappingIndex;
                return $"DID ↔ CAN Mapping active: {vm.Mapping.CatalogCount} catalog(s), {vm.Mapping.DidCount} DID row(s) loaded from demo.cdd.";
            }
        },
        new GuideChapter
        {
            Number = 9,
            Section = "INSIGHT & CONFORMANCE",
            ShortTitle = "Events & Diagnostics",
            Title = "Events & Diagnostics — Timeline, DTC Stories, State & Conformance",
            Body =
                "Events & Diagnostics brings five high-level diagnostic lenses into one workspace:\n" +
                "1. Events Timeline: chronological vehicle events with category/severity filters, search, and J1939 freeze-frames filter.\n" +
                "2. DTC Stories: stitches fault appearances, snapshots, cleared states, and active J1939 DM1 warnings into readable narratives.\n" +
                "3. ECU Identity: summarizes discovered VINs/IDs with one-click masking for sharing.\n" +
                "4. Flash, Security & State: tracks transfer sessions, SecurityAccess attempts (no secrets stored!), ECU state lanes, and Auth/ROE rows.\n" +
                "5. Conformance & XLSX: validates traffic against UDS, ISO-TP, and CDD/ODX rules (SPC-0xx), exporting Summary, Findings, and Rules sheets to Excel.",
            ExampleTitle = "HIGHLIGHTS FOUND IN demo.asc + demo.cdd",
            ExampleBody =
                "DTC Story   : P0123 (UDS 0x19 0x02 at 6.5 s, status 0x2F)\n" +
                "              J1939 DM1 active SPN 110 / FMI 3, MIL ON (10–15 s)\n" +
                "Security    : 0x27 0x01 seed denied at 16.0 s (NRC 0x37 TimeDelay)\n" +
                "ECU State   : Extended session (5.0 s) → HardReset (21.9 s) → 1.55 s silence\n" +
                "Bus Errors  : 3 ErrorFrames clustered at 14.30–14.55 s\n" +
                "Settings    : Customize E2E profiles, J1939 UDS PGNs & event thresholds\n" +
                "              directly from the Vehicle Event Settings dialog.",
            ActionLabel = "Open Events & Diagnostics",
            ActionHint = "Reveals Advanced views and opens the Events Timeline for demo.asc.",
            Tip =
                "Double-click any event, DTC step, or conformance finding to jump straight to its raw CAN frame in Trace. Use 'Event settings' to tailor rules without re-reading the trace file.",
            Execute = vm =>
            {
                vm.ShowAdvancedViews = true;
                vm.OpenInsightSection(DiagnosticInsightViewModel.EventsSection);
                return $"Events & Diagnostics active — {vm.Insight.TotalEventCount} event(s), {vm.Insight.DtcStoryCount} DTC stor(ies), {vm.Insight.ConformanceFindingCount} conformance finding(s).";
            }
        },
        new GuideChapter
        {
            Number = 10,
            Section = "COMPARE & STUDIO",
            ShortTitle = "Compare, Studio & Windowed Load",
            Title = "Trace Comparison, Data Studio & Windowed Partial Load",
            Body =
                "When diagnosing regressions across software builds or huge multi-GB captures, use these tools:\n\n" +
                "• Trace Comparison: compare a baseline recording against a test recording with clock alignment, per-ID frame/rate deltas, and signal regression diffs (remembered reference trace for one-click re-runs).\n" +
                "• Data Studio: four guided sections — Recordings, Saved Analyses (trace notebooks), Read-Only Results (aggregate bursts/counts/UDS per logger), and Compare.\n" +
                "• Windowed Partial Load: when opening a giant trace, choose 'Open time window…' to load only the slice you need (e.g. 5.0–25.0 s); the status banner clearly marks the view as partial.",
            ExampleTitle = "SAMPLE REGRESSION & PARTIAL-LOAD WORKFLOWS",
            ExampleBody =
                "Partial load example : Open demo.asc with window 5.0 s → 22.5 s\n" +
                "                       Captures every UDS exchange, error burst, and reset!\n" +
                "Data Studio sections : 1) Recordings  2) Analyses  3) Results  4) Compare\n" +
                "Compare output       : Frame Δ, Rate Δ (Hz), Signal min/max/last Δ,\n" +
                "                       click 'Plot' on any signal to overlay both runs.",
            ActionLabel = "Open Data Studio",
            ActionHint = "Reveals Advanced views and opens Data Studio on the Recordings section.",
            Tip =
                "Trace notebooks save only your query recipe, view mode, time mode, and source identity — never duplicate raw CAN frames — so opening them is instant.",
            Execute = vm =>
            {
                vm.ShowAdvancedViews = true;
                vm.DataStudio.SectionIndex = 0;
                vm.SelectedNavIndex = NavigationProfile.DataStudioNavIndex;
                return "Data Studio active on Recordings. Switch across Analyses, Results, and Compare tabs to build reusable recipes.";
            }
        },
        new GuideChapter
        {
            Number = 11,
            Section = "EXPORT & AUTOMATION",
            ShortTitle = "AI Export, Reports & CLI",
            Title = "Export for AI, Unified HTML/PDF Reports & rbgcan CLI",
            Body =
                "Share accurate, reproducible evidence without risking sensitive vehicle data:\n\n" +
                "• Export for AI (Dashboard): builds a compact, structured context pack with live progress and Cancel support, optional VIN/serial/path redaction, and E2E/event summaries — ready to paste into your offline or approved assistant.\n" +
                "• Unified HTML/PDF Reports: self-contained reports covering summary, ECU identity, conversations, DTC stories, events, conformance, transfers, security, markers, and annotations (byte-identical when no timestamp stamp is requested).\n" +
                "• rbgcan CLI: automate CI checks and batch pipelines — supports CSV/JSON/JSONL output and pass/fail --assert expressions.",
            ExampleTitle = "REAL rbgcan CLI COMMANDS TO TRY",
            ExampleBody =
                "rbgcan info demo.asc --dbc demo.dbc\n" +
                "rbgcan query demo.asc \"svc=22 did=F190|F186\" --catalog demo.cdd\n" +
                "rbgcan diag-check demo.asc --catalog demo.cdd --fail-on warning\n" +
                "rbgcan report html demo.asc out.html --dbc demo.dbc --catalog demo.cdd --redact\n" +
                "rbgcan check-dbc demo.dbc --out dbc-check.csv\n" +
                "rbgcan export-signals demo.asc demo.dbc signals.csv --signals EngineSpeed,Throttle\n" +
                "rbgcan batch pipeline.rbgbatch.json --threads 4",
            ActionLabel = "Open Dashboard (Export for AI)",
            ActionHint = "Navigates to Dashboard where 'Export for AI' and report buttons live.",
            Tip =
                "Always enable VIN redaction (--redact in CLI or checkbox in Export for AI) before sharing captures containing DEMOVIN0000000001 or real vehicle VINs. In CLI, exit code 0 = ok, 1 = findings/errors, 2 = usage.",
            Execute = vm =>
            {
                vm.SelectedNavIndex = NavigationProfile.DashboardIndex;
                return "Dashboard active — click 'Export for AI' to create a structured summary (with progress, cancel, and optional VIN redaction).";
            }
        },
        new GuideChapter
        {
            Number = 12,
            Section = "PRODUCTIVITY & SETUP",
            ShortTitle = "Shortcuts, Themes & Projects",
            Title = "Shortcuts Cheat-Sheet, Themes, Projects & Next Steps",
            Body =
                "Make RBG CAN Insight fit your workflow and monitor setup:\n\n" +
                "• Themes: switch instantly between Dark, Light, and High Contrast in the Utilities expander — every grid, dialog, and plot canvas re-colors live.\n" +
                "• Customization: reorder workspace panels, adjust trace density-strip height, toggle Essential vs Advanced views, and reset window position if a monitor disconnects.\n" +
                "• Projects (.rbgproj) & Configs (.rbgconfig): save linked traces, DBCs, catalogs, markers, annotations, event settings, and filters together. Source files are hash-checked on reload so changes are never silently ignored.\n" +
                "• Next Steps Panel: suggests context-aware actions whenever you open a trace.",
            ExampleTitle = "GLOBAL KEYBOARD SHORTCUT CHEAT-SHEET",
            ExampleBody =
                "F1               Open / focus this Interactive Guide\n" +
                "Ctrl+K           Universal search (signals, DBC, IDs, DIDs)\n" +
                "Ctrl+F           Focus active workspace search (Esc clears it)\n" +
                "Ctrl+S           Save project (.rbgproj)\n" +
                "F3 / Shift+F3    Next / previous match (Trace, Signals, UDS↔CAN)\n" +
                "Ctrl+G           Go To Time (Trace)\n" +
                "Ctrl+0           Fit-All / reset zoom (Signals)\n" +
                "Ctrl+Enter       Open Quick Plot for selected signal (Signals)\n" +
                "M / Space        Toggle marker (Trace) / Play-Pause replay\n" +
                "Alt+← / Alt+→    Previous / next chapter inside this guide",
            ActionLabel = "Open Dashboard & Next steps",
            ActionHint = "Switches to Dashboard and opens the context-aware Next steps panel.",
            Tip =
                "You're ready to go! Click 'Finish ✓' to close the guide, or pick 'Open my file…' on the bottom left to load your own capture. Press F1 whenever you want a refresher.",
            Execute = vm =>
            {
                vm.SelectedNavIndex = NavigationProfile.DashboardIndex;
                vm.NextSteps.ShowOnRequest();
                return "Dashboard and Next steps panel are now active. Press Finish ✓ to close this guide, or jump back to any chapter on the left.";
            }
        }
    ];
}
