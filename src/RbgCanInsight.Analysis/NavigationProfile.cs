namespace RbgCanInsight.Analysis;

/// <summary>Which workspace views belong to the Essential profile and how the persisted
/// "Show advanced views" choice is resolved. Pure rules: the UI only applies the answers.
/// Workspace indices are the stable identities used by saved sessions, presets and layouts.</summary>
public static class NavigationProfile
{
    public const int DashboardIndex = 0;
    public const int TraceIndex = 1;
    public const int DbcManagerIndex = 2;
    public const int SignalsIndex = 3;
    public const int ChangeMatrixIndex = 4;
    public const int ByteMatrixIndex = 5;
    public const int StatisticsIndex = 6;
    public const int MappingIndex = 7;
    public const int UdsIndex = 8;
    /// <summary>CAN Explorer (the "Investigation" workspace).</summary>
    public const int InvestigationNavIndex = 9;
    public const int DataStudioNavIndex = 10;
    /// <summary>Events &amp; Diagnostics: vehicle events, DTC stories, ECU identity, flash/security/state and conformance.</summary>
    public const int EventsNavIndex = 11;

    /// <summary>Version stamped once the Essential profile has been applied to a settings file.</summary>
    public const int CurrentProfileVersion = 1;

    /// <summary>The always-visible workspaces: Dashboard, Trace, Signals, CAN Explorer, DBC Manager.</summary>
    public static bool IsEssential(int navIndex) =>
        navIndex is DashboardIndex or TraceIndex or DbcManagerIndex or SignalsIndex or InvestigationNavIndex;

    /// <summary>True when the workspace is an advanced one and advanced views are switched off.</summary>
    public static bool IsHidden(int navIndex, bool showAdvanced) => !showAdvanced && !IsEssential(navIndex);

    /// <summary>Settings written before the profile existed (version below the current one) get the
    /// Essential profile once; from then on the stored choice is respected.</summary>
    public static bool ResolveShowAdvanced(bool storedShowAdvanced, int storedProfileVersion) =>
        storedProfileVersion >= CurrentProfileVersion && storedShowAdvanced;

    /// <summary>True when an existing install (onboarding already completed) is being moved to Essential
    /// for the first time and should be told once. Fresh installs are not announced.</summary>
    public static bool ShouldAnnounceEssentialUpgrade(int storedProfileVersion, bool onboardingShown) =>
        storedProfileVersion < CurrentProfileVersion && onboardingShown;

    /// <summary>A remembered start view that is hidden falls back to CAN Explorer.</summary>
    public static int CoerceStartIndex(int storedIndex, bool showAdvanced)
    {
        var index = storedIndex is >= DashboardIndex and <= EventsNavIndex ? storedIndex : InvestigationNavIndex;
        return IsHidden(index, showAdvanced) ? InvestigationNavIndex : index;
    }

    public static string ViewName(int navIndex) => navIndex switch
    {
        DashboardIndex => "Dashboard",
        TraceIndex => "Trace",
        DbcManagerIndex => "DBC Manager",
        SignalsIndex => "Signals & Plot",
        ChangeMatrixIndex => "Change Matrix",
        ByteMatrixIndex => "Byte Matrix",
        StatisticsIndex => "Statistics",
        MappingIndex => "DID ↔ CAN Mapping",
        UdsIndex => "UDS Analysis",
        InvestigationNavIndex => "CAN Explorer",
        DataStudioNavIndex => "Data Studio",
        EventsNavIndex => "Events & Diagnostics",
        _ => "View"
    };
}
