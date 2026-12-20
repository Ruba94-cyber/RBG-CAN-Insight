using System.Globalization;

namespace RbgCanInsight.Analysis.Analytics;

/// <summary>Static facts about the hovered curve (everything that does not depend on the cursor time).</summary>
/// <param name="ChannelText">Bus channel as shown in the plot legend, for example "CAN 1".</param>
/// <param name="SourcePath">Path (or session key) of the original recording, or empty for a single recording.
/// Shown only through <see cref="SourceDisplayName"/>, so a session key never reaches the UI.</param>
/// <param name="ValueIsFullScale">True when the shown sample is the raw all-ones pattern.</param>
public sealed record PlotHoverHeader(
    string MessageName,
    string SignalName,
    string Unit,
    string ChannelText,
    bool IsExtended,
    string IdentifierHex,
    string? SourcePath = null,
    bool ValueIsFullScale = false);

/// <summary>Builds the label/value rows of the plot hover card from an inspection result. Pure, so the
/// wording and ordering are unit-tested; the plot only lays the rows out. Numbers use the invariant culture.</summary>
public static class PlotHoverText
{
    public const string NoValueText = "No recorded value yet";

    public static IReadOnlyList<(string Label, string Value)> Build(PlotHoverHeader header, PlotSampleInspection readout)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(readout);
        var inv = CultureInfo.InvariantCulture;
        var unit = string.IsNullOrWhiteSpace(header.Unit) ? "" : " " + header.Unit;
        var rows = new List<(string, string)>
        {
            ("Signal", $"{header.MessageName}.{header.SignalName}")
        };

        if (readout.LastObserved is not { } last)
        {
            rows.Add(("Value", NoValueText));
            rows.Add(("Time", readout.CursorTimeText));
            rows.Add(("Frame", "No original CAN observation at or before this time"));
        }
        else
        {
            var value = string.Create(inv, $"{last.Value:G8}{unit}");
            if (!string.IsNullOrWhiteSpace(readout.DbcState))
                value += " · " + readout.DbcState;
            rows.Add(("Value", value));
            rows.Add(("Time", $"{readout.CursorTimeText} · {AgeText(readout.ObservationAgeNanoseconds ?? 0)}"));
            rows.Add(("Frame", $"{readout.FrameText} · observed at {readout.ObservedTimeText}"));
        }

        rows.Add(("Source", SourceText(header)));
        var recording = string.IsNullOrWhiteSpace(header.SourcePath) ? "" : SourceDisplayName.Label(header.SourcePath);
        if (recording.Length > 0)
            rows.Add(("Recording", recording));

        if (readout.LastObserved is not null)
        {
            var raw = readout.RawValue is { } rawValue
                ? "raw " + rawValue.ToString("0", inv) : "raw unavailable";
            if (!string.IsNullOrWhiteSpace(readout.DbcState))
                raw += " · DBC: " + readout.DbcState;
            if (header.ValueIsFullScale)
                raw += " · full-scale raw (all bits set)";
            rows.Add(("Raw/DBC", raw));
        }

        if (readout.ChangeBefore is { } before && readout.ChangeAfter is { } after)
        {
            var delta = after.Value - before.Value;
            var orientation = readout.CandidateChangeIsAfterCursor ? "Next change" : "Change";
            rows.Add((orientation, string.Create(inv,
                $"{before.Value:G7} → {after.Value:G7}{unit} · Δ {delta:+0.#######;-0.#######;0}")));
            rows.Add(("Change frames", string.Create(inv,
                $"#{before.FrameIndex + 1:N0} at {readout.ChangeBeforeTimeText} → #{after.FrameIndex + 1:N0} at {readout.ChangeAfterTimeText} · Ctrl+click: Trace")));
        }
        else
        {
            rows.Add(("Change", readout.LastObserved is null
                ? "None; no value before the cursor"
                : "No changed frame pair near pointer; zoom in to inspect · Ctrl+click: Trace"));
        }
        return rows;
    }

    /// <summary>"actual frame time" at an exact sample, else how long the last value has been held.</summary>
    public static string AgeText(long ageNanoseconds) => ageNanoseconds switch
    {
        <= 0 => "actual frame time",
        < 1_000_000 => string.Create(CultureInfo.InvariantCulture, $"held {ageNanoseconds / 1_000d:F0} µs"),
        < 1_000_000_000L => string.Create(CultureInfo.InvariantCulture, $"held {ageNanoseconds / 1e6:F1} ms"),
        _ => string.Create(CultureInfo.InvariantCulture, $"held {ageNanoseconds / 1e9:F2} s")
    };

    public static string SourceText(PlotHoverHeader header) =>
        $"{header.ChannelText} · {(header.IsExtended ? "29-bit extended" : "11-bit standard")} · 0x{header.IdentifierHex}";
}
