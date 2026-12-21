using System.Text.Json;
using System.Text.Json.Serialization;
using RbgCanInsight.Analysis.E2E;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Gateway;

namespace RbgCanInsight.Analysis.Projects;

/// <summary>Persisted vehicle-event configuration of a project (<see cref="AnalysisProject.VehicleEvents"/>). Absent in
/// old project files; every field has a default, unknown properties are preserved, and invalid stored values fall back
/// to the defaults instead of failing the load.</summary>
public sealed class ProjectVehicleEventSettings
{
    public ProjectNmSettings? NetworkManagement { get; set; }
    public ProjectPowerStateSettings? PowerState { get; set; }
    public List<ProjectSignalRule> SignalRules { get; set; } = new();
    public List<ProjectLevelRule> LevelRules { get; set; } = new();
    /// <summary>Cycle-time options (R2-12); absent in older projects, which then get the defaults.</summary>
    public ProjectCycleTimingSettings? CycleTiming { get; set; }
    /// <summary>E2E check configuration (R2-13); absent in older projects.</summary>
    public ProjectE2eSettings? E2e { get; set; }
    /// <summary>Gateway routes (R2-14); absent in older projects.</summary>
    public ProjectGatewaySettings? Gateway { get; set; }
    /// <summary>Drive-cycle signals (R2-15); absent in older projects.</summary>
    public ProjectDriveCycleSettings? DriveCycle { get; set; }
    /// <summary>Signal plausibility options (R2-16); absent in older projects.</summary>
    public ProjectPlausibilitySettings? Plausibility { get; set; }
    [JsonExtensionData] public SortedDictionary<string, JsonElement>? ExtensionData { get; set; }

    public static ProjectVehicleEventSettings FromSettings(VehicleEventSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var d = new ProjectVehicleEventSettings();
        if (settings.NetworkManagement is { } nm)
            d.NetworkManagement = new ProjectNmSettings
            {
                Flavor = nm.Flavor.ToString(), BaseId = nm.BaseId, NodeCount = nm.NodeCount, IsExtended = nm.IsExtended,
                Channel = nm.Channel, NodeByteIndex = nm.NodeByteIndex, ControlByteIndex = nm.ControlByteIndex,
                RepeatMessageRequestMask = nm.RepeatMessageRequestMask,
                CoordinatorSleepReadyMask = nm.CoordinatorSleepReadyMask, ActiveWakeupMask = nm.ActiveWakeupMask,
                PartialNetworkMask = nm.PartialNetworkMask, NodeTimeoutNanoseconds = nm.NodeTimeoutNanoseconds,
                BusSleepSilenceNanoseconds = nm.BusSleepSilenceNanoseconds
            };
        d.PowerState = new ProjectPowerStateSettings
        {
            BusSilenceNanoseconds = settings.PowerState.BusSilenceNanoseconds,
            IncludeDiagnosticPowerEvents = settings.PowerState.IncludeDiagnosticPowerEvents,
            MaxChangesPerSignal = settings.PowerState.MaxChangesPerSignal,
            StateSignalKeys = settings.PowerStateSignalKeys.ToList()
        };
        d.SignalRules = settings.SignalRules.Select(r => new ProjectSignalRule
        {
            Name = r.Name, SignalKey = r.Rule.SignalKey, Mode = r.Rule.Mode.ToString(), Threshold = r.Rule.Threshold,
            NamedState = r.Rule.NamedState, ChangeTolerance = r.Rule.ChangeTolerance,
            MinimumEventSeparationNanoseconds = r.Rule.MinimumEventSeparationNanoseconds, Severity = r.Severity.ToString()
        }).ToList();
        d.LevelRules = settings.LevelRules.Select(r => new ProjectLevelRule
        {
            Name = r.Name, SignalKey = r.SignalKey, Threshold = r.Threshold, Direction = r.Direction.ToString(),
            Hysteresis = r.Hysteresis, MinDurationNanoseconds = r.MinDurationNanoseconds, Severity = r.Severity.ToString()
        }).ToList();
        d.CycleTiming = ProjectCycleTimingSettings.From(settings.CycleTiming);
        d.E2e = ProjectE2eSettings.From(settings.E2e);
        d.Gateway = ProjectGatewaySettings.From(settings.Gateway);
        d.DriveCycle = ProjectDriveCycleSettings.From(settings.DriveCycle);
        d.Plausibility = ProjectPlausibilitySettings.From(settings.Plausibility);
        return d;
    }

    /// <summary>The runtime settings; null input (an old project) gives the defaults.</summary>
    public static VehicleEventSettings ToSettings(ProjectVehicleEventSettings? stored)
    {
        if (stored is null) return new VehicleEventSettings();
        NmConfiguration? nm = null;
        if (stored.NetworkManagement is { } n)
        {
            var candidate = new NmConfiguration
            {
                Flavor = Enum.TryParse<NmFlavor>(n.Flavor, true, out var flavor) && Enum.IsDefined(flavor) ? flavor : NmFlavor.AutosarCan,
                BaseId = n.BaseId, NodeCount = n.NodeCount, IsExtended = n.IsExtended, Channel = n.Channel,
                NodeByteIndex = n.NodeByteIndex, ControlByteIndex = n.ControlByteIndex,
                RepeatMessageRequestMask = n.RepeatMessageRequestMask,
                CoordinatorSleepReadyMask = n.CoordinatorSleepReadyMask, ActiveWakeupMask = n.ActiveWakeupMask,
                PartialNetworkMask = n.PartialNetworkMask, NodeTimeoutNanoseconds = n.NodeTimeoutNanoseconds,
                BusSleepSilenceNanoseconds = n.BusSleepSilenceNanoseconds
            };
            if (candidate.IsValid) nm = candidate;
        }

        var power = new PowerStateSettings();
        var keys = new List<string>();
        if (stored.PowerState is { } p)
        {
            power = new PowerStateSettings
            {
                BusSilenceNanoseconds = p.BusSilenceNanoseconds,
                IncludeDiagnosticPowerEvents = p.IncludeDiagnosticPowerEvents,
                MaxChangesPerSignal = p.MaxChangesPerSignal > 0 ? p.MaxChangesPerSignal : new PowerStateSettings().MaxChangesPerSignal
            };
            keys = (p.StateSignalKeys ?? []).Where(k => !string.IsNullOrWhiteSpace(k)).ToList();
        }

        var rules = new List<SignalRuleDefinition>();
        foreach (var r in stored.SignalRules ?? [])
        {
            if (string.IsNullOrWhiteSpace(r.Name) || string.IsNullOrWhiteSpace(r.SignalKey) ||
                !Enum.TryParse<SignalTriggerMode>(r.Mode, true, out var mode) || !Enum.IsDefined(mode) ||
                !double.IsFinite(r.Threshold)) continue;
            rules.Add(new SignalRuleDefinition(r.Name,
                new SignalTriggerRule(r.SignalKey, mode, r.Threshold, r.NamedState, r.ChangeTolerance,
                    r.MinimumEventSeparationNanoseconds),
                ParseSeverity(r.Severity)));
        }

        var levels = new List<SignalLevelRule>();
        foreach (var r in stored.LevelRules ?? [])
        {
            var level = new SignalLevelRule(r.Name ?? "", r.SignalKey ?? "", r.Threshold,
                Enum.TryParse<SignalLevelDirection>(r.Direction, true, out var dir) && Enum.IsDefined(dir) ? dir : SignalLevelDirection.Above,
                r.Hysteresis, r.MinDurationNanoseconds, ParseSeverity(r.Severity));
            if (level.IsValid) levels.Add(level);
        }

        return new VehicleEventSettings
        {
            NetworkManagement = nm, PowerState = power, PowerStateSignalKeys = keys, SignalRules = rules, LevelRules = levels,
            CycleTiming = stored.CycleTiming?.ToSettings() ?? new CycleTimingSettings(),
            E2e = stored.E2e?.ToSettings() ?? new E2eEventSettings(),
            Gateway = stored.Gateway?.ToSettings() ?? new GatewayEventSettings(),
            DriveCycle = stored.DriveCycle?.ToSettings() ?? new DriveCycleSettings(),
            Plausibility = stored.Plausibility?.ToSettings() ?? new PlausibilitySettings()
        };
    }

    private static VehicleEventSeverity ParseSeverity(string? text) =>
        Enum.TryParse<VehicleEventSeverity>(text, true, out var s) && Enum.IsDefined(s) ? s : VehicleEventSeverity.Warning;
}

public sealed class ProjectNmSettings
{
    public string Flavor { get; set; } = nameof(NmFlavor.AutosarCan);
    public uint BaseId { get; set; } = 0x400;
    public int NodeCount { get; set; } = 0x100;
    public bool IsExtended { get; set; }
    public int? Channel { get; set; }
    public int? NodeByteIndex { get; set; }
    public int ControlByteIndex { get; set; } = 1;
    public byte RepeatMessageRequestMask { get; set; } = 0x01;
    public byte CoordinatorSleepReadyMask { get; set; } = 0x08;
    public byte ActiveWakeupMask { get; set; } = 0x10;
    public byte PartialNetworkMask { get; set; } = 0x40;
    public long NodeTimeoutNanoseconds { get; set; } = 1_500_000_000L;
    public long BusSleepSilenceNanoseconds { get; set; } = 3_000_000_000L;
    [JsonExtensionData] public SortedDictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class ProjectPowerStateSettings
{
    public long BusSilenceNanoseconds { get; set; } = 5_000_000_000L;
    public bool IncludeDiagnosticPowerEvents { get; set; } = true;
    public int MaxChangesPerSignal { get; set; } = 2000;
    public List<string> StateSignalKeys { get; set; } = new();
    [JsonExtensionData] public SortedDictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class ProjectSignalRule
{
    public string Name { get; set; } = "";
    public string SignalKey { get; set; } = "";
    public string Mode { get; set; } = nameof(SignalTriggerMode.CrossesAbove);
    public double Threshold { get; set; }
    public string? NamedState { get; set; }
    public double ChangeTolerance { get; set; }
    public long MinimumEventSeparationNanoseconds { get; set; }
    public string Severity { get; set; } = nameof(VehicleEventSeverity.Warning);
    [JsonExtensionData] public SortedDictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class ProjectLevelRule
{
    public string Name { get; set; } = "";
    public string SignalKey { get; set; } = "";
    public double Threshold { get; set; }
    public string Direction { get; set; } = nameof(SignalLevelDirection.Above);
    public double Hysteresis { get; set; }
    public long MinDurationNanoseconds { get; set; }
    public string Severity { get; set; } = nameof(VehicleEventSeverity.Warning);
    [JsonExtensionData] public SortedDictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary>Stored cycle-time options. Invalid stored values fall back to the defaults.</summary>
public sealed class ProjectCycleTimingSettings
{
    public bool Enabled { get; set; } = true;
    public bool UseDbcCycleTimes { get; set; } = true;
    public double Tolerance { get; set; } = 0.20;
    public double TimeoutFactor { get; set; } = 3.0;
    public bool ReportEarly { get; set; } = true;
    public int EarlyBurstMinIntervals { get; set; } = 3;
    public bool LearnPeriods { get; set; }
    public int LearnIntervalCount { get; set; } = 8;
    public double LearnMaxCoefficientOfVariation { get; set; } = 0.10;
    public int MaxEventsPerMessage { get; set; } = 100;
    [JsonExtensionData] public SortedDictionary<string, JsonElement>? ExtensionData { get; set; }

    public static ProjectCycleTimingSettings From(CycleTimingSettings s) => new()
    {
        Enabled = s.Enabled, UseDbcCycleTimes = s.UseDbcCycleTimes, Tolerance = s.Tolerance,
        TimeoutFactor = s.TimeoutFactor, ReportEarly = s.ReportEarly, EarlyBurstMinIntervals = s.EarlyBurstMinIntervals,
        LearnPeriods = s.LearnPeriods, LearnIntervalCount = s.LearnIntervalCount,
        LearnMaxCoefficientOfVariation = s.LearnMaxCoefficientOfVariation, MaxEventsPerMessage = s.MaxEventsPerMessage
    };

    public CycleTimingSettings ToSettings()
    {
        var candidate = new CycleTimingSettings
        {
            Enabled = Enabled, UseDbcCycleTimes = UseDbcCycleTimes, Tolerance = Tolerance, TimeoutFactor = TimeoutFactor,
            ReportEarly = ReportEarly, EarlyBurstMinIntervals = EarlyBurstMinIntervals, LearnPeriods = LearnPeriods,
            LearnIntervalCount = LearnIntervalCount, LearnMaxCoefficientOfVariation = LearnMaxCoefficientOfVariation,
            MaxEventsPerMessage = MaxEventsPerMessage
        };
        return candidate.IsValid ? candidate : new CycleTimingSettings();
    }
}

/// <summary>Stored E2E event configuration. Entries with an unknown profile or an invalid layout are dropped on load.</summary>
public sealed class ProjectE2eSettings
{
    public bool Enabled { get; set; } = true;
    public bool AutoDetectFromDbc { get; set; } = true;
    public int MaxEventsPerStream { get; set; } = 100;
    public List<ProjectE2eConfig> Configs { get; set; } = new();
    [JsonExtensionData] public SortedDictionary<string, JsonElement>? ExtensionData { get; set; }

    public static ProjectE2eSettings From(E2eEventSettings s) => new()
    {
        Enabled = s.Enabled, AutoDetectFromDbc = s.AutoDetectFromDbc, MaxEventsPerStream = s.MaxEventsPerStream,
        Configs = s.Configs.Select(c => new ProjectE2eConfig
        {
            Channel = c.Channel, Id = c.Id, Extended = c.Extended, Profile = c.Profile.ToString(), DataId = c.DataId,
            DataId32 = c.DataId32, P1DataIdMode = c.P1DataIdMode.ToString(), P11DataIdMode = c.P11DataIdMode.ToString(),
            P2DataIdList = c.P2DataIdList?.ToArray(), CrcBitOffset = c.CrcBitOffset, CounterBitOffset = c.CounterBitOffset,
            PayloadLength = c.PayloadLength, MaxDeltaCounter = c.MaxDeltaCounter, CycleTimeSeconds = c.CycleTimeSeconds,
            TimeoutFactor = c.TimeoutFactor, HeaderByteOffset = c.HeaderByteOffset
        }).ToList()
    };

    public E2eEventSettings ToSettings()
    {
        var configs = new List<E2eConfig>();
        foreach (var c in Configs ?? [])
        {
            if (!Enum.TryParse<E2eProfile>(c.Profile, true, out var profile) || !Enum.IsDefined(profile)) continue;
            var config = new E2eConfig
            {
                Channel = c.Channel, Id = c.Id, Extended = c.Extended, Profile = profile, DataId = c.DataId,
                DataId32 = c.DataId32,
                P1DataIdMode = Enum.TryParse<E2eP1DataIdMode>(c.P1DataIdMode, true, out var m1) && Enum.IsDefined(m1) ? m1 : E2eP1DataIdMode.Both,
                P11DataIdMode = Enum.TryParse<E2eP11DataIdMode>(c.P11DataIdMode, true, out var m11) && Enum.IsDefined(m11) ? m11 : E2eP11DataIdMode.Both,
                P2DataIdList = c.P2DataIdList, CrcBitOffset = c.CrcBitOffset, CounterBitOffset = c.CounterBitOffset,
                PayloadLength = c.PayloadLength, MaxDeltaCounter = c.MaxDeltaCounter, CycleTimeSeconds = c.CycleTimeSeconds,
                TimeoutFactor = c.TimeoutFactor, HeaderByteOffset = c.HeaderByteOffset
            };
            if (E2eChecker.Validate(config) is null) configs.Add(config);
        }
        var defaults = new E2eEventSettings();
        return new E2eEventSettings
        {
            Enabled = Enabled, AutoDetectFromDbc = AutoDetectFromDbc, Configs = configs,
            MaxEventsPerStream = MaxEventsPerStream >= 1 ? MaxEventsPerStream : defaults.MaxEventsPerStream
        };
    }
}

public sealed class ProjectE2eConfig
{
    public int Channel { get; set; }
    public uint Id { get; set; }
    public bool Extended { get; set; }
    public string Profile { get; set; } = nameof(E2eProfile.P01);
    public ushort DataId { get; set; }
    public uint? DataId32 { get; set; }
    public string P1DataIdMode { get; set; } = nameof(E2eP1DataIdMode.Both);
    public string P11DataIdMode { get; set; } = nameof(E2eP11DataIdMode.Both);
    public byte[]? P2DataIdList { get; set; }
    public int CrcBitOffset { get; set; }
    public int CounterBitOffset { get; set; }
    public int PayloadLength { get; set; } = 8;
    public int MaxDeltaCounter { get; set; } = 1;
    public double? CycleTimeSeconds { get; set; }
    public double TimeoutFactor { get; set; } = 2.0;
    public int HeaderByteOffset { get; set; }
    [JsonExtensionData] public SortedDictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary>Stored gateway routes and limits. Invalid routes or limits fall back to being dropped / the defaults.</summary>
public sealed class ProjectGatewaySettings
{
    public bool Enabled { get; set; } = true;
    public double MaxLatencyMilliseconds { get; set; } = 10;
    public double MatchWindowMilliseconds { get; set; } = 20;
    public int MaxEventsPerRoute { get; set; } = 100;
    public List<ProjectGatewayRoute> Routes { get; set; } = new();
    [JsonExtensionData] public SortedDictionary<string, JsonElement>? ExtensionData { get; set; }

    public static ProjectGatewaySettings From(GatewayEventSettings s) => new()
    {
        Enabled = s.Enabled, MaxLatencyMilliseconds = s.MaxLatencyMilliseconds, MatchWindowMilliseconds = s.MatchWindowMilliseconds,
        MaxEventsPerRoute = s.MaxEventsPerRoute,
        Routes = s.Routes.Select(r => new ProjectGatewayRoute
        {
            Name = r.Name, SourceChannel = r.SourceChannel, SourceId = r.SourceId, SourceExtended = r.SourceExtended,
            DestinationChannel = r.DestinationChannel, DestinationId = r.DestinationId,
            DestinationExtended = r.DestinationExtended, Inferred = r.Inferred, ComparedBytes = r.ComparedBytes?.ToList()
        }).ToList()
    };

    public GatewayEventSettings ToSettings()
    {
        var routes = (Routes ?? []).Select(r => new GatewayRoute(r.SourceChannel, r.SourceId, r.SourceExtended,
            r.DestinationChannel, r.DestinationId, r.DestinationExtended, r.Name ?? "", r.Inferred, r.ComparedBytes)).Where(r => r.IsValid).ToArray();
        var candidate = new GatewayEventSettings
        {
            Enabled = Enabled, Routes = routes, MaxLatencyMilliseconds = MaxLatencyMilliseconds,
            MatchWindowMilliseconds = MatchWindowMilliseconds, MaxEventsPerRoute = MaxEventsPerRoute
        };
        return candidate.IsValid ? candidate : new GatewayEventSettings { Enabled = Enabled, Routes = routes };
    }
}

public sealed class ProjectGatewayRoute
{
    public string Name { get; set; } = "";
    public int SourceChannel { get; set; }
    public uint SourceId { get; set; }
    public bool SourceExtended { get; set; }
    public int DestinationChannel { get; set; }
    public uint DestinationId { get; set; }
    public bool DestinationExtended { get; set; }
    public bool Inferred { get; set; }
    public List<int>? ComparedBytes { get; set; }
    [JsonExtensionData] public SortedDictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary>Stored drive-cycle options; invalid values fall back to the defaults.</summary>
public sealed class ProjectDriveCycleSettings
{
    public List<string> IgnitionSignalKeys { get; set; } = new();
    public double IgnitionOnMinimum { get; set; } = 1;
    public List<string> EngineSignalKeys { get; set; } = new();
    public double EngineRunningThreshold { get; set; } = 300;
    public long EngineMinOffNanoseconds { get; set; } = 2_000_000_000L;
    public long BusSilenceNanoseconds { get; set; } = 5_000_000_000L;
    [JsonExtensionData] public SortedDictionary<string, JsonElement>? ExtensionData { get; set; }

    public static ProjectDriveCycleSettings From(DriveCycleSettings s) => new()
    {
        IgnitionSignalKeys = s.IgnitionSignalKeys.ToList(), IgnitionOnMinimum = s.IgnitionOnMinimum,
        EngineSignalKeys = s.EngineSignalKeys.ToList(), EngineRunningThreshold = s.EngineRunningThreshold,
        EngineMinOffNanoseconds = s.EngineMinOffNanoseconds, BusSilenceNanoseconds = s.BusSilenceNanoseconds
    };

    public DriveCycleSettings ToSettings()
    {
        var candidate = new DriveCycleSettings
        {
            IgnitionSignalKeys = (IgnitionSignalKeys ?? []).Where(k => !string.IsNullOrWhiteSpace(k)).ToList(),
            IgnitionOnMinimum = IgnitionOnMinimum,
            EngineSignalKeys = (EngineSignalKeys ?? []).Where(k => !string.IsNullOrWhiteSpace(k)).ToList(),
            EngineRunningThreshold = EngineRunningThreshold, EngineMinOffNanoseconds = EngineMinOffNanoseconds,
            BusSilenceNanoseconds = BusSilenceNanoseconds
        };
        return candidate.IsValid ? candidate : new DriveCycleSettings
        {
            IgnitionSignalKeys = candidate.IgnitionSignalKeys, EngineSignalKeys = candidate.EngineSignalKeys
        };
    }
}

/// <summary>Stored plausibility options; invalid values fall back to the defaults (the include/exclude lists are kept).</summary>
public sealed class ProjectPlausibilitySettings
{
    public bool Enabled { get; set; } = true;
    public bool CheckDbcRange { get; set; } = true;
    public bool CheckValueTable { get; set; } = true;
    public bool CheckJ1939States { get; set; } = true;
    public bool CheckStuck { get; set; } = true;
    public bool CheckRateOfChange { get; set; } = true;
    public bool CheckDropout { get; set; } = true;
    public bool CheckStaticCounters { get; set; } = true;
    public long StuckNanoseconds { get; set; } = 10_000_000_000L;
    public int StuckMinSiblingChanges { get; set; } = 5;
    public double RateMadFactor { get; set; } = 10;
    public double RateMinStepFraction { get; set; } = 0.05;
    public int RateWarmupSamples { get; set; } = 64;
    public double DropoutMinFraction { get; set; } = 0.10;
    public int StaticCounterMinFrames { get; set; } = 20;
    public int MaxEventsPerSignal { get; set; } = 20;
    public int MaxEventsTotal { get; set; } = 2000;
    public List<string> IncludeSignals { get; set; } = new();
    public List<string> ExcludeSignals { get; set; } = new();
    [JsonExtensionData] public SortedDictionary<string, JsonElement>? ExtensionData { get; set; }

    public static ProjectPlausibilitySettings From(PlausibilitySettings s) => new()
    {
        Enabled = s.Enabled, CheckDbcRange = s.CheckDbcRange, CheckValueTable = s.CheckValueTable,
        CheckJ1939States = s.CheckJ1939States, CheckStuck = s.CheckStuck, CheckRateOfChange = s.CheckRateOfChange,
        CheckDropout = s.CheckDropout, CheckStaticCounters = s.CheckStaticCounters, StuckNanoseconds = s.StuckNanoseconds,
        StuckMinSiblingChanges = s.StuckMinSiblingChanges, RateMadFactor = s.RateMadFactor,
        RateMinStepFraction = s.RateMinStepFraction, RateWarmupSamples = s.RateWarmupSamples,
        DropoutMinFraction = s.DropoutMinFraction, StaticCounterMinFrames = s.StaticCounterMinFrames,
        MaxEventsPerSignal = s.MaxEventsPerSignal, MaxEventsTotal = s.MaxEventsTotal,
        IncludeSignals = s.IncludeSignals.ToList(), ExcludeSignals = s.ExcludeSignals.ToList()
    };

    public PlausibilitySettings ToSettings()
    {
        var include = (IncludeSignals ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        var exclude = (ExcludeSignals ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        var candidate = new PlausibilitySettings
        {
            Enabled = Enabled, CheckDbcRange = CheckDbcRange, CheckValueTable = CheckValueTable,
            CheckJ1939States = CheckJ1939States, CheckStuck = CheckStuck, CheckRateOfChange = CheckRateOfChange,
            CheckDropout = CheckDropout, CheckStaticCounters = CheckStaticCounters, StuckNanoseconds = StuckNanoseconds,
            StuckMinSiblingChanges = StuckMinSiblingChanges, RateMadFactor = RateMadFactor,
            RateMinStepFraction = RateMinStepFraction, RateWarmupSamples = RateWarmupSamples,
            DropoutMinFraction = DropoutMinFraction, StaticCounterMinFrames = StaticCounterMinFrames,
            MaxEventsPerSignal = MaxEventsPerSignal, MaxEventsTotal = MaxEventsTotal,
            IncludeSignals = include, ExcludeSignals = exclude
        };
        return candidate.IsValid ? candidate : new PlausibilitySettings { IncludeSignals = include, ExcludeSignals = exclude };
    }
}
