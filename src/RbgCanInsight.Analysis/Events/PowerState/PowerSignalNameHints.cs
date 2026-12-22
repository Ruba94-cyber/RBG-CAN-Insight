using System.Text.RegularExpressions;

namespace RbgCanInsight.Analysis.Events;

/// <summary>A candidate power/ignition signal found by name. A suggestion proves nothing: the user must confirm it
/// before it feeds <see cref="PowerStateSettings.StateSignals"/>.</summary>
public sealed record PowerSignalSuggestion(SignalTimeline Timeline, string Reason);

/// <summary>Pure name-based discovery aid for ignition / terminal / power-mode style signals (generic words only).</summary>
public static partial class PowerSignalNameHints
{
    private static readonly string[] Phrases =
    [
        "ignition", "kl15", "kl 15", "kl30", "kl 30", "terminal 15", "terminal 30", "terminal15", "powermode",
        "power mode", "powerstate", "power state", "keystate", "key state", "keyposition", "key position",
        "vehiclemode", "vehicle mode", "wakeup", "wake up", "sleepmode", "sleep mode"
    ];

    public static IReadOnlyList<PowerSignalSuggestion> Suggest(IEnumerable<SignalTimeline> timelines)
    {
        ArgumentNullException.ThrowIfNull(timelines);
        var result = new List<PowerSignalSuggestion>();
        foreach (var timeline in timelines)
        {
            var text = Normalize(timeline.Signal.Name + " " + timeline.Message.Name);
            var hit = Phrases.FirstOrDefault(p => text.Contains(p, StringComparison.Ordinal));
            if (hit is not null)
                result.Add(new PowerSignalSuggestion(timeline,
                    $"Name contains \"{hit}\" (unverified hint; confirm before use)"));
        }
        return result.OrderBy(s => s.Timeline.Key, StringComparer.Ordinal).ToArray();
    }

    internal static string Normalize(string text)
    {
        var separated = CamelBoundary().Replace(text, " ");
        separated = NonAlnum().Replace(separated, " ");
        return " " + separated.ToLowerInvariant().Trim() + " ";
    }

    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])")]
    private static partial Regex CamelBoundary();

    [GeneratedRegex("[^A-Za-z0-9]+")]
    private static partial Regex NonAlnum();
}
