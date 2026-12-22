using System.Globalization;
using RbgCanInsight.Analysis.E2E;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Gateway;

namespace RbgCanInsight.Analysis.Insight;

/// <summary>One editable E2E stream row (text fields). The original configuration, when there was one, supplies what the
/// row does not edit (profile 2 data-ID list, profile 1 / 11 data-ID modes, timeout factor).</summary>
public sealed class E2eConfigForm
{
    public static readonly IReadOnlyList<E2eProfile> Profiles =
        [E2eProfile.P01, E2eProfile.P02, E2eProfile.P04, E2eProfile.P05, E2eProfile.P06, E2eProfile.P07, E2eProfile.P11];
    public static readonly IReadOnlyList<string> ProfileChoices = ["Profile 1", "Profile 2", "Profile 4", "Profile 5", "Profile 6", "Profile 7", "Profile 11"];

    public string Channel { get; set; } = "1";
    public string IdHex { get; set; } = "";
    public bool Extended { get; set; }
    public int ProfileIndex { get; set; }
    public string DataIdHex { get; set; } = "";
    public string CycleMilliseconds { get; set; } = "";
    /// <summary>CRC byte (profiles 1, 2, 5, 11) or first header byte (profiles 4, 6, 7).</summary>
    public string FirstByte { get; set; } = "0";
    /// <summary>Counter start bit; unused by the fixed-header profiles 4, 6 and 7.</summary>
    public string CounterBit { get; set; } = "8";
    public string PayloadLength { get; set; } = "8";
    public string MaxDeltaCounter { get; set; } = "1";
    public E2eConfig? Original { get; set; }

    public E2eProfile Profile => Profiles[Math.Clamp(ProfileIndex, 0, Profiles.Count - 1)];

    public static E2eConfigForm From(E2eConfig c)
    {
        var wide = E2eCheckLogic.IsWide(c.Profile);
        return new E2eConfigForm
        {
            Channel = VehicleEventSettingsForm.Num(c.Channel + 1), IdHex = c.Id.ToString("X", CultureInfo.InvariantCulture),
            Extended = c.Extended, ProfileIndex = Math.Max(0, Profiles.ToList().IndexOf(c.Profile)),
            DataIdHex = (E2eCheckLogic.DataIdHexDigits(c.Profile) == 8 ? c.EffectiveDataId : c.DataId).ToString("X", CultureInfo.InvariantCulture),
            CycleMilliseconds = c.CycleTimeSeconds is { } s ? VehicleEventSettingsForm.Num(s * 1000) : "",
            FirstByte = VehicleEventSettingsForm.Num(wide ? c.HeaderByteOffset : c.CrcBitOffset / 8),
            CounterBit = VehicleEventSettingsForm.Num(c.CounterBitOffset),
            PayloadLength = VehicleEventSettingsForm.Num(c.PayloadLength),
            MaxDeltaCounter = VehicleEventSettingsForm.Num(c.MaxDeltaCounter), Original = c
        };
    }

    /// <summary>Applies the default layout of the chosen profile (used when the profile selection changes).</summary>
    public void ApplyDefaultLayout()
    {
        var d = E2eCheckLogic.DefaultLayout(Profile);
        FirstByte = d.CrcByte.ToString(CultureInfo.InvariantCulture);
        CounterBit = d.CounterBit.ToString(CultureInfo.InvariantCulture);
    }

    public (E2eConfig? Config, string? Error) Build()
    {
        if (!int.TryParse(Channel.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var ch) || ch < 1)
            return (null, "the channel must be a whole number from 1.");
        if (!VehicleEventSettingsForm.TryHex(IdHex, out var id)) return (null, "the CAN identifier must be hexadecimal.");
        if (id > (Extended ? 0x1FFF_FFFFu : 0x7FFu))
            return (null, Extended ? "the identifier exceeds 0x1FFFFFFF." : "the identifier exceeds 0x7FF (tick Extended for 29-bit identifiers).");
        var profile = Profile;
        if (!E2eCheckLogic.TryParseDataId(profile, DataIdHex, out var dataId))
            return (null, $"the data ID needs 1 to {E2eCheckLogic.DataIdHexDigits(profile)} hex digits.");
        double? cycle = null;
        if (!string.IsNullOrWhiteSpace(CycleMilliseconds))
        {
            if (!double.TryParse(CycleMilliseconds.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) || !double.IsFinite(ms) || ms <= 0)
                return (null, "the cycle time must be a positive number of milliseconds, or empty.");
            cycle = ms / 1000.0;
        }
        if (!int.TryParse(FirstByte.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var first)) return (null, "the CRC / header byte must be a whole number.");
        var wide = E2eCheckLogic.IsWide(profile);
        var counter = 0;
        if (!wide && !int.TryParse(CounterBit.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out counter)) return (null, "the counter bit must be a whole number.");
        if (!int.TryParse(PayloadLength.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var length)) return (null, "the payload length must be a whole number.");
        if (!int.TryParse(MaxDeltaCounter.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var delta)) return (null, "the maximum counter step must be a whole number.");
        var cfg = (Original is { } o && o.Profile == profile ? o : new E2eConfig()) with
        {
            Channel = ch - 1, Id = id, Extended = Extended, Profile = profile, DataId = (ushort)(dataId & 0xFFFF),
            DataId32 = profile is E2eProfile.P04 or E2eProfile.P07 ? dataId : null,
            CrcBitOffset = wide ? 0 : first * 8, CounterBitOffset = wide ? 0 : counter, HeaderByteOffset = wide ? first : 0,
            PayloadLength = length, MaxDeltaCounter = delta, CycleTimeSeconds = cycle
        };
        var error = E2eChecker.Validate(cfg);
        return error is null ? (cfg, null) : (null, error);
    }
}

/// <summary>One editable gateway route row. Channels are numbered from 1 as in the Trace "Ch" column.</summary>
public sealed class GatewayRouteForm
{
    public string Name { get; set; } = "";
    public string SourceChannel { get; set; } = "1";
    public string SourceIdHex { get; set; } = "";
    public bool SourceExtended { get; set; }
    public string DestinationChannel { get; set; } = "2";
    public string DestinationIdHex { get; set; } = "";
    public bool DestinationExtended { get; set; }
    /// <summary>Byte positions to compare, comma separated; empty compares the whole payload.</summary>
    public string ComparedBytes { get; set; } = "";
    public bool Inferred { get; set; }

    public static GatewayRouteForm From(GatewayRoute r) => new()
    {
        Name = r.Name, SourceChannel = VehicleEventSettingsForm.Num(r.SourceChannel + 1), SourceIdHex = r.SourceId.ToString("X", CultureInfo.InvariantCulture),
        SourceExtended = r.SourceExtended, DestinationChannel = VehicleEventSettingsForm.Num(r.DestinationChannel + 1),
        DestinationIdHex = r.DestinationId.ToString("X", CultureInfo.InvariantCulture), DestinationExtended = r.DestinationExtended,
        ComparedBytes = r.ComparedBytes is { Count: > 0 } b ? string.Join(",", b) : "", Inferred = r.Inferred
    };

    public (GatewayRoute? Route, string? Error) Build()
    {
        if (!int.TryParse(SourceChannel.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var sc) || sc < 1)
            return (null, "the source channel must be a whole number from 1.");
        if (!int.TryParse(DestinationChannel.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var dc) || dc < 1)
            return (null, "the destination channel must be a whole number from 1.");
        if (!VehicleEventSettingsForm.TryHex(SourceIdHex, out var sid)) return (null, "the source identifier must be hexadecimal.");
        if (!VehicleEventSettingsForm.TryHex(DestinationIdHex, out var did)) return (null, "the destination identifier must be hexadecimal.");
        List<int>? bytes = null;
        if (!string.IsNullOrWhiteSpace(ComparedBytes))
        {
            bytes = [];
            foreach (var part in ComparedBytes.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var b) || b > 63)
                    return (null, "compared bytes are whole numbers from 0 to 63, comma separated.");
                bytes.Add(b);
            }
        }
        var route = new GatewayRoute(sc - 1, sid, SourceExtended, dc - 1, did, DestinationExtended, Name.Trim(), Inferred, bytes);
        return route.IsValid ? (route, null) : (null, "source and destination must differ.");
    }
}

public sealed partial class VehicleEventSettingsForm
{
    // Cycle timing (R2-12).
    public bool CycleEnabled { get; set; } = true;
    public bool CycleUseDbc { get; set; } = true;
    public string CycleTolerancePercent { get; set; } = "20";
    public string CycleTimeoutFactor { get; set; } = "3";
    public bool CycleReportEarly { get; set; } = true;
    public string CycleEarlyBurst { get; set; } = "3";
    public bool CycleLearn { get; set; }
    public string CycleLearnIntervals { get; set; } = "8";
    public string CycleLearnMaxVariation { get; set; } = "0.1";
    public string CycleMaxEvents { get; set; } = "100";

    // E2E (R2-13).
    public bool E2eEnabled { get; set; } = true;
    public bool E2eAutoDetect { get; set; } = true;
    public string E2eMaxEvents { get; set; } = "100";
    public List<E2eConfigForm> E2eConfigs { get; } = [];

    // Gateway (R2-14).
    public bool GatewayEnabled { get; set; } = true;
    public string GatewayMaxLatencyMilliseconds { get; set; } = "10";
    public string GatewayWindowMilliseconds { get; set; } = "20";
    public string GatewayMaxEvents { get; set; } = "100";
    public List<GatewayRouteForm> GatewayRoutes { get; } = [];

    // Drive cycles (R2-15).
    public string DriveIgnitionKeys { get; set; } = "";
    public string DriveIgnitionOnMinimum { get; set; } = "1";
    public string DriveEngineKeys { get; set; } = "";
    public string DriveEngineRunningThreshold { get; set; } = "300";
    public string DriveEngineMinOffSeconds { get; set; } = "2";
    public string DriveBusSilenceSeconds { get; set; } = "5";

    // Plausibility (R2-16).
    public bool PlausEnabled { get; set; } = true;
    public bool PlausDbcRange { get; set; } = true;
    public bool PlausValueTable { get; set; } = true;
    public bool PlausJ1939States { get; set; } = true;
    public bool PlausStuck { get; set; } = true;
    public bool PlausRate { get; set; } = true;
    public bool PlausDropout { get; set; } = true;
    public bool PlausStaticCounters { get; set; } = true;
    public string PlausStuckSeconds { get; set; } = "10";
    public string PlausStuckSiblingChanges { get; set; } = "5";
    public string PlausRateMadFactor { get; set; } = "10";
    public string PlausRateMinStepFraction { get; set; } = "0.05";
    public string PlausRateWarmup { get; set; } = "64";
    public string PlausDropoutMinFraction { get; set; } = "0.1";
    public string PlausStaticCounterFrames { get; set; } = "20";
    public string PlausMaxEventsPerSignal { get; set; } = "20";
    public string PlausMaxEventsTotal { get; set; } = "2000";
    public string PlausIncludeSignals { get; set; } = "";
    public string PlausExcludeSignals { get; set; } = "";

    private void LoadExtras(VehicleEventSettings settings)
    {
        var c = settings.CycleTiming;
        CycleEnabled = c.Enabled; CycleUseDbc = c.UseDbcCycleTimes; CycleTolerancePercent = Num(c.Tolerance * 100);
        CycleTimeoutFactor = Num(c.TimeoutFactor); CycleReportEarly = c.ReportEarly; CycleEarlyBurst = Num(c.EarlyBurstMinIntervals);
        CycleLearn = c.LearnPeriods; CycleLearnIntervals = Num(c.LearnIntervalCount);
        CycleLearnMaxVariation = Num(c.LearnMaxCoefficientOfVariation); CycleMaxEvents = Num(c.MaxEventsPerMessage);

        E2eEnabled = settings.E2e.Enabled; E2eAutoDetect = settings.E2e.AutoDetectFromDbc; E2eMaxEvents = Num(settings.E2e.MaxEventsPerStream);
        E2eConfigs.Clear();
        E2eConfigs.AddRange(settings.E2e.Configs.Select(E2eConfigForm.From));

        var g = settings.Gateway;
        GatewayEnabled = g.Enabled; GatewayMaxLatencyMilliseconds = Num(g.MaxLatencyMilliseconds);
        GatewayWindowMilliseconds = Num(g.MatchWindowMilliseconds); GatewayMaxEvents = Num(g.MaxEventsPerRoute);
        GatewayRoutes.Clear();
        GatewayRoutes.AddRange(g.Routes.Select(GatewayRouteForm.From));

        var d = settings.DriveCycle;
        DriveIgnitionKeys = string.Join("\n", d.IgnitionSignalKeys); DriveIgnitionOnMinimum = Num(d.IgnitionOnMinimum);
        DriveEngineKeys = string.Join("\n", d.EngineSignalKeys); DriveEngineRunningThreshold = Num(d.EngineRunningThreshold);
        DriveEngineMinOffSeconds = Num(d.EngineMinOffNanoseconds / 1e9); DriveBusSilenceSeconds = Num(d.BusSilenceNanoseconds / 1e9);

        var p = settings.Plausibility;
        PlausEnabled = p.Enabled; PlausDbcRange = p.CheckDbcRange; PlausValueTable = p.CheckValueTable; PlausJ1939States = p.CheckJ1939States;
        PlausStuck = p.CheckStuck; PlausRate = p.CheckRateOfChange; PlausDropout = p.CheckDropout; PlausStaticCounters = p.CheckStaticCounters;
        PlausStuckSeconds = Num(p.StuckNanoseconds / 1e9); PlausStuckSiblingChanges = Num(p.StuckMinSiblingChanges);
        PlausRateMadFactor = Num(p.RateMadFactor); PlausRateMinStepFraction = Num(p.RateMinStepFraction); PlausRateWarmup = Num(p.RateWarmupSamples);
        PlausDropoutMinFraction = Num(p.DropoutMinFraction); PlausStaticCounterFrames = Num(p.StaticCounterMinFrames);
        PlausMaxEventsPerSignal = Num(p.MaxEventsPerSignal); PlausMaxEventsTotal = Num(p.MaxEventsTotal);
        PlausIncludeSignals = string.Join("\n", p.IncludeSignals); PlausExcludeSignals = string.Join("\n", p.ExcludeSignals);
    }

    /// <summary>Adds the suggested routes that are not already configured (same source and destination stream).
    /// Suggested routes are marked inferred and keep that mark in the events they produce. Returns how many were added.</summary>
    public int AddSuggestedRoutes(IEnumerable<GatewayRouteSuggestion> suggestions)
    {
        ArgumentNullException.ThrowIfNull(suggestions);
        var added = 0;
        foreach (var s in suggestions)
        {
            var r = s.Route;
            var exists = GatewayRoutes.Any(x => x.Build().Route is { } e && e.SourceChannel == r.SourceChannel && e.SourceId == r.SourceId &&
                e.SourceExtended == r.SourceExtended && e.DestinationChannel == r.DestinationChannel && e.DestinationId == r.DestinationId &&
                e.DestinationExtended == r.DestinationExtended);
            if (exists) continue;
            var row = GatewayRouteForm.From(r with { Inferred = true });
            if (string.IsNullOrWhiteSpace(row.Name))
                row.Name = (r.Label + (s.Ambiguous ? " (ambiguous)" : "")).Trim();
            GatewayRoutes.Add(row);
            added++;
        }
        return added;
    }

    private static string[] Lines(string text) =>
        text.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToArray();

    private void ValidateExtras(List<string> errors)
    {
        if (CycleEnabled)
        {
            Dbl(CycleTolerancePercent, "Cycle timing: tolerance (%)", 0, 99, errors);
            Dbl(CycleTimeoutFactor, "Cycle timing: timeout factor", 1.01, 1000, errors);
            Int(CycleEarlyBurst, "Cycle timing: early burst length", 1, 1000, errors);
            Int(CycleLearnIntervals, "Cycle timing: learning intervals", 3, 10_000, errors);
            Dbl(CycleLearnMaxVariation, "Cycle timing: learning variation", 0, 10, errors);
            Int(CycleMaxEvents, "Cycle timing: events per message", 1, 1_000_000, errors);
        }

        Int(E2eMaxEvents, "E2E: events per stream", 1, 1_000_000, errors);
        for (var i = 0; i < E2eConfigs.Count; i++)
            if (E2eConfigs[i].Build().Error is { } e) errors.Add($"E2E stream {i + 1}: {e}");

        Dbl(GatewayMaxLatencyMilliseconds, "Gateway: maximum latency (ms)", 0.001, 60_000, errors);
        Dbl(GatewayWindowMilliseconds, "Gateway: match window (ms)", 0.001, 60_000, errors);
        Int(GatewayMaxEvents, "Gateway: events per route", 1, 1_000_000, errors);
        if (double.TryParse(GatewayMaxLatencyMilliseconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) &&
            double.TryParse(GatewayWindowMilliseconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var win) && win < lat)
            errors.Add("Gateway: the match window must be at least as long as the maximum latency.");
        for (var i = 0; i < GatewayRoutes.Count; i++)
            if (GatewayRoutes[i].Build().Error is { } e) errors.Add($"Gateway route {i + 1}: {e}");

        Dbl(DriveIgnitionOnMinimum, "Drive cycle: ignition-on minimum", -1e12, 1e12, errors);
        Dbl(DriveEngineRunningThreshold, "Drive cycle: engine-running threshold", -1e12, 1e12, errors);
        Dbl(DriveEngineMinOffSeconds, "Drive cycle: minimum engine-off time (s)", 0, 86_400, errors);
        Dbl(DriveBusSilenceSeconds, "Drive cycle: bus silence between cycles (s)", 0.001, 86_400, errors);

        if (PlausEnabled)
        {
            Dbl(PlausStuckSeconds, "Plausibility: frozen signal time (s)", 0.001, 86_400, errors);
            Int(PlausStuckSiblingChanges, "Plausibility: sibling changes", 1, 1_000_000, errors);
            Dbl(PlausRateMadFactor, "Plausibility: rate factor", 0.001, 1000, errors);
            Dbl(PlausRateMinStepFraction, "Plausibility: minimum step fraction", 0, 1, errors);
            Int(PlausRateWarmup, "Plausibility: rate warm-up samples", 8, 1_000_000, errors);
            Dbl(PlausDropoutMinFraction, "Plausibility: dropout fraction", 0.0001, 1, errors);
            Int(PlausStaticCounterFrames, "Plausibility: static counter frames", 2, 10_000_000, errors);
            Int(PlausMaxEventsPerSignal, "Plausibility: events per signal", 1, 1_000_000, errors);
            Int(PlausMaxEventsTotal, "Plausibility: events in total", 1, 10_000_000, errors);
        }
    }

    private CycleTimingSettings BuildCycleTiming(CycleTimingSettings original) => !CycleEnabled
        ? original with { Enabled = false }
        : original with
        {
            Enabled = true, UseDbcCycleTimes = CycleUseDbc, Tolerance = D(CycleTolerancePercent) / 100, TimeoutFactor = D(CycleTimeoutFactor),
            ReportEarly = CycleReportEarly, EarlyBurstMinIntervals = I(CycleEarlyBurst), LearnPeriods = CycleLearn,
            LearnIntervalCount = I(CycleLearnIntervals), LearnMaxCoefficientOfVariation = D(CycleLearnMaxVariation),
            MaxEventsPerMessage = I(CycleMaxEvents)
        };

    private E2eEventSettings BuildE2e(E2eEventSettings original) => original with
    {
        Enabled = E2eEnabled, AutoDetectFromDbc = E2eAutoDetect, MaxEventsPerStream = I(E2eMaxEvents),
        Configs = E2eConfigs.Select(c => c.Build().Config!).ToArray()
    };

    private GatewayEventSettings BuildGateway(GatewayEventSettings original) => original with
    {
        Enabled = GatewayEnabled, MaxLatencyMilliseconds = D(GatewayMaxLatencyMilliseconds),
        MatchWindowMilliseconds = D(GatewayWindowMilliseconds), MaxEventsPerRoute = I(GatewayMaxEvents),
        Routes = GatewayRoutes.Select(r => r.Build().Route!).ToArray()
    };

    private DriveCycleSettings BuildDriveCycle(DriveCycleSettings original) => original with
    {
        IgnitionSignalKeys = Lines(DriveIgnitionKeys), IgnitionOnMinimum = D(DriveIgnitionOnMinimum),
        EngineSignalKeys = Lines(DriveEngineKeys), EngineRunningThreshold = D(DriveEngineRunningThreshold),
        EngineMinOffNanoseconds = Ns(DriveEngineMinOffSeconds, 1e9), BusSilenceNanoseconds = Ns(DriveBusSilenceSeconds, 1e9)
    };

    private PlausibilitySettings BuildPlausibility(PlausibilitySettings original) => !PlausEnabled
        ? original with { Enabled = false }
        : original with
        {
            Enabled = true, CheckDbcRange = PlausDbcRange, CheckValueTable = PlausValueTable, CheckJ1939States = PlausJ1939States,
            CheckStuck = PlausStuck, CheckRateOfChange = PlausRate, CheckDropout = PlausDropout, CheckStaticCounters = PlausStaticCounters,
            StuckNanoseconds = Ns(PlausStuckSeconds, 1e9), StuckMinSiblingChanges = I(PlausStuckSiblingChanges),
            RateMadFactor = D(PlausRateMadFactor), RateMinStepFraction = D(PlausRateMinStepFraction), RateWarmupSamples = I(PlausRateWarmup),
            DropoutMinFraction = D(PlausDropoutMinFraction), StaticCounterMinFrames = I(PlausStaticCounterFrames),
            MaxEventsPerSignal = I(PlausMaxEventsPerSignal), MaxEventsTotal = I(PlausMaxEventsTotal),
            IncludeSignals = Lines(PlausIncludeSignals), ExcludeSignals = Lines(PlausExcludeSignals)
        };
}
