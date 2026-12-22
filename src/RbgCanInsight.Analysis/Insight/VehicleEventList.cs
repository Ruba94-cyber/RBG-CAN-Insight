using System.Globalization;
using RbgCanInsight.Analysis.Events;

namespace RbgCanInsight.Analysis.Insight;

/// <summary>One line of the Events timeline grid. <see cref="Index"/> is the position in the full, time-ordered event list,
/// which is also the position of the event's mark on the plot strip.</summary>
public sealed record VehicleEventRow(int Index, VehicleEvent Event)
{
    public string TimeText => (Event.TimestampNanoseconds / 1_000_000_000d).ToString("F6", CultureInfo.InvariantCulture);
    public string CategoryText => VehicleEventList.CategoryName(Event.Category);
    public string DetectorText => string.IsNullOrEmpty(Event.DetectorId) ? "Core" : VehicleEventSlots.Find(Event.DetectorId)?.Title ?? Event.DetectorId;
    public string SeverityText => Event.Severity.ToString();
    public string Source => Event.Source;
    /// <summary>The stable event kind (for example "dtc.j1939.freeze-frame"); the events search matches it.</summary>
    public string KindText => Event.KindId;
    public string Description => Event.Description;
    public int FirstFrameIndex => Event.PrimaryFrameIndex;
    public bool IsInferred => Event.IsInferred;
    public string ConfidenceText => Event.Confidence.ToString();

    public string FrameText => Event.PrimaryFrameIndex >= 0
        ? (Event.PrimaryFrameIndex + 1).ToString("N0", CultureInfo.InvariantCulture) : "";

    /// <summary>Catalog-sourced reading (names, decoded values, NRC meaning) of the UDS conversation behind the
    /// event, with "[source: ...]" tags; empty without a loaded CDD/ODX or for events without such a conversation.</summary>
    public string CatalogText { get; init; } = "";

    public string DetailText =>
        $"{TimeText} s \u00B7 {CategoryText} \u00B7 {SeverityText} \u00B7 {ConfidenceText}" +
        (Source.Length > 0 ? " \u00B7 " + Source : "") + "\n" + Description +
        (CatalogText.Length > 0 ? "\nCatalog: " + CatalogText : "") +
        (Event.FrameIndices.Count > 0 ? "\nFrames: " + InsightText.FrameNumbers(Event.FrameIndices) : "");
}

/// <summary>Filter state and result of the Events timeline: category and severity choices plus a free-text search.
/// Pure and WPF-free; the view model forwards the combo indices.</summary>
public sealed class VehicleEventList
{
    public static readonly IReadOnlyList<VehicleEventCategory> Categories = Enum.GetValues<VehicleEventCategory>();

    /// <summary>"All categories" followed by every category in enum order.</summary>
    public static readonly IReadOnlyList<string> CategoryChoices =
        ["All categories", .. Categories.Select(CategoryName)];

    public static readonly IReadOnlyList<string> SeverityChoices = ["All severities", "Warnings and errors", "Errors only"];

    private IReadOnlyList<VehicleEventRow> _all = [];
    private IReadOnlyList<VehicleEventRow> _visible = [];

    public IReadOnlyList<VehicleEventRow> All => _all;
    public IReadOnlyList<VehicleEventRow> Visible => _visible;
    public int CategoryIndex { get; private set; }
    public int SeverityIndex { get; private set; }
    public string SearchText { get; private set; } = "";
    public bool FreezeFramesOnly { get; private set; }

    /// <summary>Kind of a J1939 freeze-frame event, offered as a one-click filter.</summary>
    public const string FreezeFrameKindId = "dtc.j1939.freeze-frame";

    public static string CategoryName(VehicleEventCategory category) => category switch
    {
        VehicleEventCategory.UdsRequest => "UDS request",
        VehicleEventCategory.UdsResponse => "UDS response",
        VehicleEventCategory.Nrc => "Negative response",
        VehicleEventCategory.Dtc => "DTC",
        VehicleEventCategory.ErrorFrame => "Error frame",
        VehicleEventCategory.Gap => "Traffic gap",
        VehicleEventCategory.Marker => "Bookmark",
        VehicleEventCategory.BusState => "Bus state",
        VehicleEventCategory.NetworkManagement => "Network management",
        VehicleEventCategory.PowerState => "Power state",
        VehicleEventCategory.SignalRule => "Signal rule",
        VehicleEventCategory.DiagnosticState => "ECU state",
        VehicleEventCategory.Transfer => "Flash transfer",
        VehicleEventCategory.Conformance => "Conformance",
        VehicleEventCategory.Timing => "Timing",
        VehicleEventCategory.Gateway => "Gateway",
        VehicleEventCategory.E2E => "E2E",
        VehicleEventCategory.Plausibility => "Plausibility",
        _ => category.ToString()
    };

    public void SetEvents(IReadOnlyList<VehicleEvent> events, InsightCatalogContext? catalog = null)
    {
        _all = events.Select((e, i) => new VehicleEventRow(i, e)
        {
            CatalogText = catalog is { IsEmpty: false } ? catalog.ForFrames(e.FrameIndices) : ""
        }).ToArray();
        Refresh();
    }

    public void SetFilter(int categoryIndex, int severityIndex, string? search, bool freezeFramesOnly = false)
    {
        FreezeFramesOnly = freezeFramesOnly;
        CategoryIndex = Math.Clamp(categoryIndex, 0, CategoryChoices.Count - 1);
        SeverityIndex = Math.Clamp(severityIndex, 0, SeverityChoices.Count - 1);
        SearchText = search ?? "";
        Refresh();
    }

    private void Refresh() => _visible = Apply(_all, CategoryIndex, SeverityIndex, SearchText, FreezeFramesOnly);

    public static IReadOnlyList<VehicleEventRow> Apply(IEnumerable<VehicleEventRow> rows, int categoryIndex, int severityIndex, string? search,
        bool freezeFramesOnly = false)
    {
        var query = rows;
        if (freezeFramesOnly)
            query = query.Where(r => r.Event.KindId == FreezeFrameKindId);
        if (categoryIndex > 0 && categoryIndex <= Categories.Count)
        {
            var category = Categories[categoryIndex - 1];
            query = query.Where(r => r.Event.Category == category);
        }
        query = severityIndex switch
        {
            1 => query.Where(r => r.Event.Severity >= VehicleEventSeverity.Warning),
            2 => query.Where(r => r.Event.Severity == VehicleEventSeverity.Error),
            _ => query
        };
        var terms = (search ?? "").Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length > 0)
            query = query.Where(r => terms.All(t =>
                r.Description.Contains(t, StringComparison.OrdinalIgnoreCase) || r.CatalogText.Contains(t, StringComparison.OrdinalIgnoreCase) || r.Source.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                r.CategoryText.Contains(t, StringComparison.OrdinalIgnoreCase) || r.DetectorText.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                r.Event.KindId.Contains(t, StringComparison.OrdinalIgnoreCase)));
        return query.ToArray();
    }

    public string SummaryText
    {
        get
        {
            if (_all.Count == 0) return "No vehicle events were detected.";
            var errors = _all.Count(r => r.Event.Severity == VehicleEventSeverity.Error);
            var warnings = _all.Count(r => r.Event.Severity == VehicleEventSeverity.Warning);
            return string.Create(CultureInfo.InvariantCulture,
                $"{_visible.Count:N0} of {_all.Count:N0} event(s) shown \u00B7 {errors:N0} error(s) \u00B7 {warnings:N0} warning(s)");
        }
    }

    /// <summary>The row of a full-list position (the index of a strip mark), or null when out of range.</summary>
    public VehicleEventRow? RowAt(int fullListIndex) =>
        fullListIndex >= 0 && fullListIndex < _all.Count ? _all[fullListIndex] : null;

    /// <summary>Selection for an activated strip mark: the visible row with that position. Filters that hide the event
    /// are reset first by the caller (<see cref="SetFilter"/> with zeros) when this returns null but the row exists.</summary>
    public VehicleEventRow? VisibleRowAt(int fullListIndex) => _visible.FirstOrDefault(r => r.Index == fullListIndex);

    /// <summary>Position of a strip mark in the full list: the first event with the same time, first frame and description.</summary>
    public static int IndexOfMark(IReadOnlyList<VehicleEvent> events, long timestampNanoseconds, int frameIndex, string label)
    {
        for (var i = 0; i < events.Count; i++)
            if (events[i].TimestampNanoseconds == timestampNanoseconds && events[i].PrimaryFrameIndex == frameIndex &&
                string.Equals(events[i].Description, label, StringComparison.Ordinal))
                return i;
        return -1;
    }
}
