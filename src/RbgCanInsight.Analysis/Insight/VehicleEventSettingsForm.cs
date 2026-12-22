using System.Globalization;
using RbgCanInsight.Analysis.Events;

namespace RbgCanInsight.Analysis.Insight;

/// <summary>One editable signal level rule row of the settings dialog (text fields, so invalid input can be reported).</summary>
public sealed class LevelRuleForm
{
    public static readonly IReadOnlyList<string> DirectionChoices = ["Above", "Below"];
    public static readonly IReadOnlyList<string> SeverityChoices = ["Info", "Warning", "Error"];

    public string Name { get; set; } = "";
    public string SignalKey { get; set; } = "";
    public string Threshold { get; set; } = "0";
    public int DirectionIndex { get; set; }
    public string Hysteresis { get; set; } = "0";
    public string MinDurationMilliseconds { get; set; } = "0";
    public int SeverityIndex { get; set; } = 1;
}

/// <summary>Editable, validated view of <see cref="VehicleEventSettings"/> for the settings dialog: bus errors, network
/// management, power state and signal level rules. Fields are text so the dialog can show what is wrong.
/// Settings the dialog does not edit (signal trigger rules and sequences, per-channel bit rates) are carried over unchanged.</summary>
public sealed partial class VehicleEventSettingsForm
{
    public static readonly IReadOnlyList<string> NmFlavorChoices = ["AUTOSAR CAN NM", "OSEK NM"];

    // Bus errors.
    public string BurstMinErrors { get; set; } = "3";
    public string BurstSpacingMilliseconds { get; set; } = "20";
    public string ErrorPassiveMinErrors { get; set; } = "16";
    public string BusOffMinErrors { get; set; } = "16";
    public string BusOffSilenceFallbackMilliseconds { get; set; } = "50";
    public string ErrorRateThreshold { get; set; } = "20";
    public string ErrorRateWindowSeconds { get; set; } = "1";
    /// <summary>Bit rate in kbit/s used to time the bus-off silence; empty = not configured.</summary>
    public string DefaultBitRateKbps { get; set; } = "";

    // Network management.
    public bool NmEnabled { get; set; }
    public int NmFlavorIndex { get; set; }
    /// <summary>Identifier of the first node's NM frame, hexadecimal (optionally prefixed with 0x).</summary>
    public string NmBaseId { get; set; } = "400";
    public string NmNodeCount { get; set; } = "256";
    public bool NmExtended { get; set; }
    /// <summary>CAN channel as numbered in the Trace "Ch" column (1 = first channel); empty = every channel.</summary>
    public string NmChannel { get; set; } = "";
    public string NmControlByteIndex { get; set; } = "1";
    public string NmNodeTimeoutMilliseconds { get; set; } = "1500";
    public string NmBusSleepSilenceSeconds { get; set; } = "3";

    // Power state.
    public string PowerSilenceSeconds { get; set; } = "5";
    public bool PowerIncludeDiagnosticEvents { get; set; } = true;
    /// <summary>Decoded signal keys that carry ignition / wake state, one per line.</summary>
    public string PowerStateSignalKeys { get; set; } = "";

    public List<LevelRuleForm> LevelRules { get; } = [];

    /// <summary>Number of settings the dialog cannot edit but keeps (trigger rules and sequences).</summary>
    public int PreservedRuleCount { get; private set; }

    public static VehicleEventSettingsForm From(VehicleEventSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var form = new VehicleEventSettingsForm();
        var b = settings.BusError;
        form.BurstMinErrors = Num(b.BurstMinErrors);
        form.BurstSpacingMilliseconds = Num(b.BurstMaxSpacingNanoseconds / 1e6);
        form.ErrorPassiveMinErrors = Num(b.ErrorPassiveMinErrors);
        form.BusOffMinErrors = Num(b.BusOffMinErrors);
        form.BusOffSilenceFallbackMilliseconds = Num(b.BusOffSilenceFallbackNanoseconds / 1e6);
        form.ErrorRateThreshold = Num(b.ErrorRateThreshold);
        form.ErrorRateWindowSeconds = Num(b.ErrorRateWindowNanoseconds / 1e9);
        form.DefaultBitRateKbps = b.DefaultBitRate is { } bps ? Num(bps / 1000d) : "";

        if (settings.NetworkManagement is { } nm)
        {
            form.NmEnabled = true;
            form.NmFlavorIndex = nm.Flavor == NmFlavor.Osek ? 1 : 0;
            form.NmBaseId = nm.BaseId.ToString("X", CultureInfo.InvariantCulture);
            form.NmNodeCount = Num(nm.NodeCount);
            form.NmExtended = nm.IsExtended;
            form.NmChannel = nm.Channel is { } ch ? Num(ch + 1) : "";
            form.NmControlByteIndex = Num(nm.ControlByteIndex);
            form.NmNodeTimeoutMilliseconds = Num(nm.NodeTimeoutNanoseconds / 1e6);
            form.NmBusSleepSilenceSeconds = Num(nm.BusSleepSilenceNanoseconds / 1e9);
        }

        form.PowerSilenceSeconds = Num(settings.PowerState.BusSilenceNanoseconds / 1e9);
        form.PowerIncludeDiagnosticEvents = settings.PowerState.IncludeDiagnosticPowerEvents;
        form.PowerStateSignalKeys = string.Join("\n", settings.PowerStateSignalKeys);

        foreach (var r in settings.LevelRules)
            form.LevelRules.Add(new LevelRuleForm
            {
                Name = r.Name, SignalKey = r.SignalKey, Threshold = Num(r.Threshold),
                DirectionIndex = r.Direction == SignalLevelDirection.Below ? 1 : 0, Hysteresis = Num(r.Hysteresis),
                MinDurationMilliseconds = Num(r.MinDurationNanoseconds / 1e6), SeverityIndex = (int)r.Severity
            });
        form.PreservedRuleCount = settings.SignalRules.Count + settings.SignalSequences.Count;
        form.LoadExtras(settings);
        return form;
    }

    /// <summary>Everything wrong with the current input, one readable line each. Empty when the form can be applied.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        Int(BurstMinErrors, "Burst: minimum errors", 1, 1_000_000, errors);
        Dbl(BurstSpacingMilliseconds, "Burst: maximum spacing (ms)", 0.001, 60_000, errors);
        Int(ErrorPassiveMinErrors, "Error-passive: minimum errors", 1, 1_000_000, errors);
        Int(BusOffMinErrors, "Bus-off: minimum errors", 1, 1_000_000, errors);
        Dbl(BusOffSilenceFallbackMilliseconds, "Bus-off: silence fallback (ms)", 0.001, 600_000, errors);
        Int(ErrorRateThreshold, "Error rate: errors per window", 1, 10_000_000, errors);
        Dbl(ErrorRateWindowSeconds, "Error rate: window (s)", 0.001, 3600, errors);
        if (!string.IsNullOrWhiteSpace(DefaultBitRateKbps)) Dbl(DefaultBitRateKbps, "Bit rate (kbit/s)", 1, 12_000, errors);

        if (NmEnabled)
        {
            var hexOk = TryHex(NmBaseId, out var baseId);
            if (!hexOk) errors.Add("Network management: base identifier must be hexadecimal, for example 0x400.");
            Int(NmNodeCount, "Network management: node count", 1, 4096, errors);
            Int(NmControlByteIndex, "Network management: control byte index", 0, 63, errors);
            Dbl(NmNodeTimeoutMilliseconds, "Network management: node timeout (ms)", 1, 3_600_000, errors);
            Dbl(NmBusSleepSilenceSeconds, "Network management: bus-sleep silence (s)", 0.001, 3600, errors);
            if (!string.IsNullOrWhiteSpace(NmChannel)) Int(NmChannel, "Network management: channel", 1, 256, errors);
            if (hexOk && int.TryParse(NmNodeCount, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) && count >= 1)
            {
                var last = (ulong)baseId + (ulong)count - 1;
                if (last > (NmExtended ? 0x1FFF_FFFFUL : 0x7FFUL))
                    errors.Add(NmExtended
                        ? "Network management: the identifier range exceeds 0x1FFFFFFF."
                        : "Network management: the identifier range exceeds 0x7FF (tick Extended for 29-bit identifiers).");
            }
        }

        Dbl(PowerSilenceSeconds, "Power state: bus silence (s)", 0.001, 86_400, errors);

        for (var i = 0; i < LevelRules.Count; i++)
        {
            var rule = LevelRules[i];
            var label = $"Signal rule {i + 1}";
            if (string.IsNullOrWhiteSpace(rule.Name)) errors.Add(label + ": a name is required.");
            if (string.IsNullOrWhiteSpace(rule.SignalKey)) errors.Add(label + ": a signal key is required.");
            Dbl(rule.Threshold, label + ": threshold", -1e12, 1e12, errors);
            Dbl(rule.Hysteresis, label + ": hysteresis", 0, 1e12, errors);
            Dbl(rule.MinDurationMilliseconds, label + ": minimum duration (ms)", 0, 86_400_000, errors);
        }

        var duplicate = LevelRules.Where(r => !string.IsNullOrWhiteSpace(r.Name)).GroupBy(r => r.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null) errors.Add($"Signal rule name \"{duplicate.Key}\" is used more than once.");
        ValidateExtras(errors);
        return errors;
    }

    /// <summary>The settings for the current input. <paramref name="original"/> supplies what the dialog does not edit.</summary>
    public VehicleEventSettings ToSettings(VehicleEventSettings original)
    {
        ArgumentNullException.ThrowIfNull(original);
        var errors = Validate();
        if (errors.Count > 0) throw new InvalidOperationException(errors[0]);

        var bus = original.BusError with
        {
            BurstMinErrors = I(BurstMinErrors),
            BurstMaxSpacingNanoseconds = Ns(BurstSpacingMilliseconds, 1e6),
            ErrorPassiveMinErrors = I(ErrorPassiveMinErrors),
            BusOffMinErrors = I(BusOffMinErrors),
            BusOffSilenceFallbackNanoseconds = Ns(BusOffSilenceFallbackMilliseconds, 1e6),
            ErrorRateThreshold = I(ErrorRateThreshold),
            ErrorRateWindowNanoseconds = Ns(ErrorRateWindowSeconds, 1e9),
            DefaultBitRate = string.IsNullOrWhiteSpace(DefaultBitRateKbps) ? null : (int)Math.Round(D(DefaultBitRateKbps) * 1000)
        };

        NmConfiguration? nm = null;
        if (NmEnabled)
        {
            TryHex(NmBaseId, out var baseId);
            nm = (original.NetworkManagement ?? new NmConfiguration()) with
            {
                Flavor = NmFlavorIndex == 1 ? NmFlavor.Osek : NmFlavor.AutosarCan,
                BaseId = baseId,
                NodeCount = I(NmNodeCount),
                IsExtended = NmExtended,
                Channel = string.IsNullOrWhiteSpace(NmChannel) ? null : I(NmChannel) - 1,
                ControlByteIndex = I(NmControlByteIndex),
                NodeTimeoutNanoseconds = Ns(NmNodeTimeoutMilliseconds, 1e6),
                BusSleepSilenceNanoseconds = Ns(NmBusSleepSilenceSeconds, 1e9)
            };
        }

        var keys = PowerStateSignalKeys.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToArray();
        var levelRules = LevelRules.Select(r => new SignalLevelRule(r.Name.Trim(), r.SignalKey.Trim(), D(r.Threshold),
            r.DirectionIndex == 1 ? SignalLevelDirection.Below : SignalLevelDirection.Above, D(r.Hysteresis),
            Ns(r.MinDurationMilliseconds, 1e6), (VehicleEventSeverity)Math.Clamp(r.SeverityIndex, 0, 2))).ToArray();

        return original with
        {
            BusError = bus,
            NetworkManagement = nm,
            PowerState = original.PowerState with
            {
                BusSilenceNanoseconds = Ns(PowerSilenceSeconds, 1e9),
                IncludeDiagnosticPowerEvents = PowerIncludeDiagnosticEvents
            },
            PowerStateSignalKeys = keys,
            LevelRules = levelRules,
            CycleTiming = BuildCycleTiming(original.CycleTiming),
            E2e = BuildE2e(original.E2e),
            Gateway = BuildGateway(original.Gateway),
            DriveCycle = BuildDriveCycle(original.DriveCycle),
            Plausibility = BuildPlausibility(original.Plausibility)
        };
    }

    internal static string Num(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
    internal static string Num(int value) => value.ToString(CultureInfo.InvariantCulture);
    internal static int I(string text) => int.Parse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture);
    internal static double D(string text) => double.Parse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);
    internal static long Ns(string text, double unit) => (long)Math.Round(D(text) * unit);

    internal static void Int(string text, string label, int min, int max, List<string> errors)
    {
        if (!int.TryParse((text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
            errors.Add($"{label}: enter a whole number.");
        else if (v < min || v > max)
            errors.Add($"{label}: must be between {min.ToString("N0", CultureInfo.InvariantCulture)} and {max.ToString("N0", CultureInfo.InvariantCulture)}.");
    }

    internal static void Dbl(string text, string label, double min, double max, List<string> errors)
    {
        if (!double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v))
            errors.Add($"{label}: enter a number (use a dot as the decimal separator).");
        else if (v < min || v > max)
            errors.Add($"{label}: must be between {Num(min)} and {Num(max)}.");
    }

    internal static bool TryHex(string text, out uint value)
    {
        var t = (text ?? "").Trim();
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t[2..];
        return uint.TryParse(t, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
    }
}
