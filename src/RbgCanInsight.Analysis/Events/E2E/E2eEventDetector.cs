using System.Globalization;
using System.Text.RegularExpressions;
using RbgCanInsight.Analysis.E2E;
using RbgCanInsight.Dbc;
using RbgCanInsight.Domain;

namespace RbgCanInsight.Analysis.Events;

/// <summary>
/// T2: AUTOSAR E2E protection failures as vehicle events: CRC error, counter jump, repeated counter, lost frames
/// (accepted counter step), invalid counter, data-ID error, header-length error and timeout, per configured stream
/// (<see cref="E2eEventSettings.Configs"/>) and for DBC messages that declare <c>E2EProfile</c> and <c>E2EDataID</c>.
/// A run of identical failures on one stream is a single event with a count. No configuration gives no events.
/// </summary>
[VehicleEventDetector(VehicleEventSlots.E2e)]
public sealed partial class E2eEventDetector : IVehicleEventDetector
{
    public const string CrcKind = "e2e.crc-error";
    public const string CounterJumpKind = "e2e.counter-jump";
    public const string CounterRepeatKind = "e2e.counter-repeat";
    public const string FramesLostKind = "e2e.frames-lost";
    public const string InvalidCounterKind = "e2e.invalid-counter";
    public const string DataIdKind = "e2e.data-id-error";
    public const string LengthKind = "e2e.length-error";
    public const string TimeoutKind = "e2e.timeout";

    [GeneratedRegex(@"crc|checksum|chksum|chk$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CrcName();

    [GeneratedRegex(@"counter|alive|rolling|msgcnt|_cnt$|cnt$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CounterName();

    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var settings = context.Services.Get<E2eEventSettings>() ?? new E2eEventSettings();
        if (!settings.Enabled || !settings.IsValid || context.Frames.Count == 0) return [];
        var databases = context.Services.Get<VehicleEventDatabases>()?.Databases ?? [];
        if (settings.Configs.Count == 0 && (!settings.AutoDetectFromDbc || databases.Count == 0)) return [];

        var streams = ResolveStreams(context.Frames, settings, databases, cancellationToken);
        var events = new List<VehicleEvent>();
        foreach (var (config, name) in streams)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CheckStream(context.Frames, config, name, settings.MaxEventsPerStream, events, cancellationToken);
        }
        return events;
    }

    /// <summary>The streams to check: user configurations first, then DBC-declared ones for identifiers that are
    /// present in the trace and not already configured. Deterministic order.</summary>
    internal static IReadOnlyList<(E2eConfig Config, string Name)> ResolveStreams(IReadOnlyList<CanFrame> frames,
        E2eEventSettings settings, IReadOnlyList<DbcDatabase> databases, CancellationToken cancellationToken)
    {
        var result = new List<(E2eConfig, string)>();
        var configured = new HashSet<(int, uint, bool)>();
        foreach (var c in settings.Configs.OrderBy(c => c.Channel).ThenBy(c => c.Id).ThenBy(c => c.Extended))
        {
            if (!configured.Add((c.Channel, c.Id, c.Extended))) continue; // the first configuration of a stream wins
            result.Add((c, ""));
        }
        if (!settings.AutoDetectFromDbc || databases.Count == 0) return result;

        var decoders = databases.Select(d => new DbcDecoder(d)).ToArray();
        var seen = new HashSet<(int, uint, bool)>();
        for (var i = 0; i < frames.Count; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            var f = frames[i];
            if (f.IsError || f.Flags.HasFlag(CanFrameFlags.Remote)) continue;
            seen.Add((f.Channel, f.Identifier, f.IsExtended));
        }
        foreach (var key in seen.OrderBy(k => k.Item1).ThenBy(k => k.Item2).ThenBy(k => k.Item3))
        {
            if (configured.Contains(key)) continue;
            var matches = decoders.Select(d => d.TryGetMessage(key.Item1, key.Item2, key.Item3, out var m) ? m : null)
                .Where(m => m is not null).Take(2).ToArray();
            if (matches.Length != 1) continue;
            if (FromDbcMessage(key.Item1, key.Item2, key.Item3, matches[0]!) is { } config)
                result.Add((config, matches[0]!.Name));
        }
        return result;
    }

    /// <summary>The E2E configuration declared by a DBC message, or null when it declares none (or not enough to verify).</summary>
    public static E2eConfig? FromDbcMessage(int channel, uint id, bool extended, DbcMessage message)
    {
        var attributes = message.SourceAttributes;
        var profileText = attributes.FirstOrDefault(a => a.Name.Equals("E2EProfile", StringComparison.OrdinalIgnoreCase))?.RawValue;
        var dataIdText = attributes.FirstOrDefault(a => a.Name.Equals("E2EDataID", StringComparison.OrdinalIgnoreCase))?.RawValue;
        if (profileText is null || dataIdText is null) return null;
        if (!TryParseProfile(profileText, out var profile) || !TryParseUInt(dataIdText, out var dataId)) return null;

        var length = Math.Clamp(message.Length, 1, 64);
        E2eConfig? config;
        switch (profile)
        {
            case E2eProfile.P04: config = E2eConfig.P04(channel, id, extended, dataId, length); break;
            case E2eProfile.P06: config = E2eConfig.P06(channel, id, extended, (ushort)dataId, length); break;
            case E2eProfile.P07: config = E2eConfig.P07(channel, id, extended, dataId, length); break;
            default:
            {
                if (dataId > ushort.MaxValue) return null;
                var (crcByte, counterBit) = LayoutFromSignals(message, profile);
                config = new E2eConfig
                {
                    Channel = channel, Id = id, Extended = extended, Profile = profile, DataId = (ushort)dataId,
                    CrcBitOffset = crcByte * 8, CounterBitOffset = counterBit, PayloadLength = length
                };
                break;
            }
        }
        return E2eChecker.Validate(config) is null ? config : null;
    }

    private static (int CrcByte, int CounterBit) LayoutFromSignals(DbcMessage message, E2eProfile profile)
    {
        var (crcByte, counterBit) = E2eCheckLogic.DefaultLayout(profile);
        var crcLength = profile == E2eProfile.P05 ? 16 : 8;
        var counterLength = profile == E2eProfile.P05 ? 8 : 4;
        var crc = message.Signals.FirstOrDefault(s => s.ByteOrder == DbcByteOrder.Intel && s.BitLength == crcLength &&
                                                      s.StartBit % 8 == 0 && CrcName().IsMatch(s.Name));
        var counter = message.Signals.FirstOrDefault(s => s.ByteOrder == DbcByteOrder.Intel && s.BitLength == counterLength &&
                                                          s.StartBit % (profile == E2eProfile.P05 ? 8 : 4) == 0 &&
                                                          CounterName().IsMatch(s.Name));
        if (crc is not null) crcByte = crc.StartBit / 8;
        if (counter is not null) counterBit = counter.StartBit;
        return (crcByte, counterBit);
    }

    internal static bool TryParseProfile(string raw, out E2eProfile profile)
    {
        profile = default;
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        if (digits.Length == 0 || !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return false;
        switch (n)
        {
            case 1: profile = E2eProfile.P01; return true;
            case 2: profile = E2eProfile.P02; return true;
            case 4: profile = E2eProfile.P04; return true;
            case 5: profile = E2eProfile.P05; return true;
            case 6: profile = E2eProfile.P06; return true;
            case 7: profile = E2eProfile.P07; return true;
            case 11: profile = E2eProfile.P11; return true;
            default: return false;
        }
    }

    private static bool TryParseUInt(string raw, out uint value)
    {
        var t = raw.Trim().Trim('"').Trim();
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(t[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        return uint.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static string Source(E2eConfig c) => string.Create(CultureInfo.InvariantCulture, $"CAN {c.Channel + 1} ID 0x{c.Id:X}");

    private static void CheckStream(IReadOnlyList<CanFrame> frames, E2eConfig config, string name, int budget,
        List<VehicleEvent> events, CancellationToken cancellationToken)
    {
        var stream = new List<E2eFrame>();
        var original = new List<int>();
        for (var i = 0; i < frames.Count; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            var f = frames[i];
            if (f.IsError || f.Flags.HasFlag(CanFrameFlags.Remote)) continue;
            if (f.Channel != config.Channel || f.Identifier != config.Id || f.IsExtended != config.Extended) continue;
            stream.Add(new E2eFrame(f.Channel, f.Identifier, f.IsExtended, f.TimestampNanoseconds / 1e9, f.GetPayload()));
            original.Add(i);
        }
        if (stream.Count == 0) return;
        var report = E2eChecker.Check(stream, [config]);
        if (report.ConfigError is not null || report.Summaries.Count == 0) return;
        var results = report.Summaries[0].Results;

        var label = string.IsNullOrEmpty(name)
            ? string.Create(CultureInfo.InvariantCulture, $"0x{config.Id:X} on CAN {config.Channel + 1}")
            : string.Create(CultureInfo.InvariantCulture, $"{name} (0x{config.Id:X}) on CAN {config.Channel + 1}");
        var emitted = 0;
        void Add(VehicleEvent e)
        {
            if (emitted++ < budget) events.Add(e);
        }

        var k = 0;
        while (k < results.Count)
        {
            if ((k & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            var r = results[k];
            if (r.TimeoutBefore)
                Add(new VehicleEvent(frames[original[r.FrameIndex]].TimestampNanoseconds, TimeoutKind,
                    VehicleEventCategory.Conformance, VehicleEventSeverity.Error,
                    string.Create(CultureInfo.InvariantCulture,
                        $"E2E timeout on {label} ({config.Profile}): {(r.GapSeconds ?? 0) * 1000:0.###} ms since the previous frame, limit {config.CycleTimeSeconds!.Value * config.TimeoutFactor * 1000:0.###} ms"),
                    [original[r.FrameIndex]], Source(config)));
            if (r.Status == E2eStatus.Ok) { k++; continue; }

            var end = k;
            while (end + 1 < results.Count && results[end + 1].Status == r.Status) end++;
            var count = end - k + 1;
            if (ExplainedByCorruptedFrames(config, results, k))
            {
                k = end + 1;
                continue;
            }
            var first = original[r.FrameIndex];
            var last = original[results[end].FrameIndex];
            var previous = k > 0 ? results[k - 1] : null;
            var (kind, severity, text) = Describe(config, r, previous, count);
            Add(new VehicleEvent(frames[first].TimestampNanoseconds, kind, VehicleEventCategory.Conformance, severity,
                $"E2E {text} on {label} ({config.Profile})" + (count > 1 ? $"; {count} consecutive frames" : ""),
                first == last ? [first] : [first, last], Source(config)));
            k = end + 1;
        }
    }

    /// <summary>A counter anomaly right after a run of CRC errors that is exactly the number of corrupted frames is
    /// no second finding: the checker (like the AUTOSAR state machine) does not advance on a frame with a bad CRC.</summary>
    private static bool ExplainedByCorruptedFrames(E2eConfig config, IReadOnlyList<E2eFrameResult> results, int k)
    {
        var r = results[k];
        if (k == 0 || r.Status is not (E2eStatus.WrongSequence or E2eStatus.OkSomeLost) ||
            results[k - 1].Status != E2eStatus.WrongCrc) return false;
        var start = k - 1;
        while (start > 0 && results[start - 1].Status == E2eStatus.WrongCrc) start--;
        if (start == 0) return false;
        var good = results[start - 1];
        if (good.Status is not (E2eStatus.Ok or E2eStatus.OkSomeLost or E2eStatus.WrongSequence)) return false;
        var wrap = E2eChecker.CounterWrap(config.Profile);
        var delta = ((r.CounterWide - good.CounterWide) % wrap + wrap) % wrap;
        return delta == k - start + 1;
    }

    private static (string Kind, VehicleEventSeverity Severity, string Text) Describe(E2eConfig c, E2eFrameResult r,
        E2eFrameResult? previous, int count)
    {
        string Hex(ulong v) => "0x" + v.ToString("X", CultureInfo.InvariantCulture);
        var counterNow = r.CounterWide.ToString(CultureInfo.InvariantCulture);
        var counterBefore = previous is { CounterWide: >= 0 } p ? p.CounterWide.ToString(CultureInfo.InvariantCulture) : "?";
        return r.Status switch
        {
            E2eStatus.WrongCrc => (CrcKind, VehicleEventSeverity.Error,
                $"CRC error: received {Hex(r.ReceivedCrcWide)}, expected {Hex(r.ExpectedCrcWide)}"),
            E2eStatus.WrongSequence => (CounterJumpKind, VehicleEventSeverity.Error,
                $"counter jump: {counterNow} after {counterBefore} (more than {c.MaxDeltaCounter} step allowed)"),
            E2eStatus.Repeated => (CounterRepeatKind, VehicleEventSeverity.Warning, $"repeated counter {counterNow}"),
            E2eStatus.OkSomeLost => (FramesLostKind, VehicleEventSeverity.Warning,
                $"counter {counterNow} after {counterBefore}: {r.LostFrames} frame(s) lost, accepted by the profile"),
            E2eStatus.InvalidCounter => (InvalidCounterKind, VehicleEventSeverity.Warning, "invalid counter value 15"),
            E2eStatus.WrongDataId => (DataIdKind, VehicleEventSeverity.Error, "data ID error"),
            E2eStatus.WrongHeaderLength => (LengthKind, VehicleEventSeverity.Warning, "length in the E2E header differs from the configured length"),
            _ => (LengthKind, VehicleEventSeverity.Warning, $"frame shorter than the configured {c.PayloadLength} bytes")
        };
    }
}
