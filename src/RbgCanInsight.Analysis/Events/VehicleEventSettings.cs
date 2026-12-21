using RbgCanInsight.Dbc;
using RbgCanInsight.DiagData;

namespace RbgCanInsight.Analysis.Events;

/// <summary>The loaded DBC databases as a detector input (<see cref="VehicleEventServices"/> bag item).</summary>
public sealed class VehicleEventDatabases(IReadOnlyList<DbcDatabase> databases)
{
    public IReadOnlyList<DbcDatabase> Databases { get; } = databases ?? throw new ArgumentNullException(nameof(databases));
}

/// <summary>The loaded DID/CDD/ODX catalogs as a detector input.</summary>
public sealed class VehicleEventDidCatalogs(IReadOnlyList<DidCatalog> catalogs)
{
    public IReadOnlyList<DidCatalog> Catalogs { get; } = catalogs ?? throw new ArgumentNullException(nameof(catalogs));
}

/// <summary>User configuration of the vehicle event detectors. Everything is optional: a default instance means
/// "nothing configured" (default bus-error and power-state behaviour, no NM mapping, no signal rules).
/// <see cref="PowerStateSignalKeys"/> are <see cref="SignalTimeline.Key"/> values the user confirmed as state signals;
/// they are resolved against the decoded timelines when the services are composed.</summary>
public sealed record VehicleEventSettings
{
    public BusErrorSettings BusError { get; init; } = new();
    /// <summary>Network management mapping; null leaves the NM detector silent.</summary>
    public NmConfiguration? NetworkManagement { get; init; }
    /// <summary>Power-state options; its <see cref="PowerStateSettings.StateSignals"/> are ignored (use the keys).</summary>
    public PowerStateSettings PowerState { get; init; } = new();
    public IReadOnlyList<string> PowerStateSignalKeys { get; init; } = [];
    public IReadOnlyList<SignalRuleDefinition> SignalRules { get; init; } = [];
    public IReadOnlyList<SignalLevelRule> LevelRules { get; init; } = [];
    public IReadOnlyList<SignalSequenceDefinition> SignalSequences { get; init; } = [];
    /// <summary>Cycle-time / timeout detector options (R2-12).</summary>
    public CycleTimingSettings CycleTiming { get; init; } = new();
    /// <summary>E2E check configuration (R2-13).</summary>
    public E2eEventSettings E2e { get; init; } = new();
    /// <summary>Gateway routes and limits (R2-14).</summary>
    public GatewayEventSettings Gateway { get; init; } = new();
    /// <summary>Ignition / engine signals and thresholds of the drive-cycle segmentation (R2-15).</summary>
    public DriveCycleSettings DriveCycle { get; init; } = new();
    /// <summary>Signal plausibility checks (R2-16).</summary>
    public PlausibilitySettings Plausibility { get; init; } = new();
}

/// <summary>Builds the <see cref="VehicleEventServices"/> bag for a trace session from the user settings and the loaded
/// data. Pure and deterministic; the caller (the app) only supplies what it has loaded.</summary>
public static class VehicleEventServicesComposer
{
    public static VehicleEventServices Compose(
        VehicleEventSettings? settings,
        IReadOnlyList<DbcDatabase>? databases,
        IReadOnlyList<DidCatalog>? catalogs,
        IReadOnlyList<SignalTimeline>? timelines)
    {
        settings ??= new VehicleEventSettings();
        databases ??= [];
        catalogs ??= [];
        timelines ??= [];

        var services = VehicleEventServices.Empty
            .With(settings.BusError is { IsValid: true } ? settings.BusError : new BusErrorSettings())
            .With(new IsoTpConformanceSettings(new Diagnostics.IsoTpConformanceOptions()))
            .With(new VehicleEventDatabases(databases))
            .With(new VehicleEventDidCatalogs(catalogs));

        if (settings.NetworkManagement is { IsValid: true } nm) services = services.With(nm);

        var keys = new HashSet<string>(settings.PowerStateSignalKeys, StringComparer.Ordinal);
        var stateSignals = keys.Count == 0
            ? []
            : timelines.Where(t => keys.Contains(t.Key)).DistinctBy(t => t.Key).OrderBy(t => t.Key, StringComparer.Ordinal).ToArray();
        services = services.With(settings.PowerState with { StateSignals = stateSignals });

        if (timelines.Count > 0 &&
            (settings.SignalRules.Count > 0 || settings.LevelRules.Count > 0 || settings.SignalSequences.Count > 0))
        {
            services = services.With(new SignalRuleEventInputs(timelines, settings.SignalRules,
                settings.LevelRules, settings.SignalSequences));
        }

        services = services.With(settings.CycleTiming is { IsValid: true } ? settings.CycleTiming : new CycleTimingSettings());

        services = services.With(settings.E2e is { IsValid: true } ? settings.E2e : new E2eEventSettings());

        services = services.With(settings.Gateway is { IsValid: true } ? settings.Gateway : new GatewayEventSettings());

        services = services.With(settings.Plausibility is { IsValid: true } ? settings.Plausibility : new PlausibilitySettings());

        var cycleSettings = settings.DriveCycle is { IsValid: true } ? settings.DriveCycle : new DriveCycleSettings();
        services = services.With(cycleSettings);
        if (cycleSettings.IgnitionSignalKeys.Count > 0 || cycleSettings.EngineSignalKeys.Count > 0)
        {
            IReadOnlyList<SignalTimeline> Resolve(IReadOnlyList<string> wanted) => wanted.Count == 0 ? [] :
                timelines.Where(t => wanted.Contains(t.Key, StringComparer.Ordinal)).DistinctBy(t => t.Key)
                    .OrderBy(t => t.Key, StringComparer.Ordinal).ToArray();
            services = services.With(new DriveCycleInputs(Resolve(cycleSettings.IgnitionSignalKeys), Resolve(cycleSettings.EngineSignalKeys)));
        }

        if (catalogs.Count > 0) services = services.With(new SpecConformanceCatalogs(catalogs));
        return services;
    }
}
