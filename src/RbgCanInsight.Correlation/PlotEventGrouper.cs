namespace RbgCanInsight.Correlation;

/// <summary>Events that fall within a few pixels of each other, drawn as one mark.</summary>
/// <param name="X">Horizontal pixel of the first event, 0 at the start of the window.</param>
/// <param name="DominantKind">The most important kind in the group (see <see cref="PlotEventStyle.Priority"/>).</param>
/// <param name="First">Earliest event of the group.</param>
/// <param name="Last">Latest event of the group.</param>
/// <param name="Members">Every event of the group, in time order.</param>
public sealed record PlotEventGroup(
    double X,
    PlotEventKind DominantKind,
    int Count,
    PlotEvent First,
    PlotEvent Last,
    IReadOnlyList<PlotEvent> Members);

public static class PlotEventGrouper
{
    public const double DefaultMinGapPixels = 10;

    /// <summary>Groups time-sorted events into pixel clusters for a window of <paramref name="widthPixels"/>.
    /// Only events inside [minTime, maxTime] take part; a group spans less than <paramref name="minGapPixels"/>
    /// from its first event, so the result never holds more than width / gap + 1 groups however many events
    /// exist. Empty for no events, an empty or inverted window, or a width that is not positive.</summary>
    public static IReadOnlyList<PlotEventGroup> Group(
        IReadOnlyList<PlotEvent> events,
        long minTime,
        long maxTime,
        double widthPixels,
        double minGapPixels = DefaultMinGapPixels,
        Func<PlotEventKind, bool>? isVisible = null)
    {
        ArgumentNullException.ThrowIfNull(events);
        if (events.Count == 0 || maxTime <= minTime || !double.IsFinite(widthPixels) || widthPixels <= 0)
            return [];
        if (!double.IsFinite(minGapPixels) || minGapPixels < 0) minGapPixels = DefaultMinGapPixels;

        var range = (double)maxTime - minTime;
        var groups = new List<PlotEventGroup>();
        List<PlotEvent>? members = null;
        var groupX = 0d;

        void Flush()
        {
            if (members is null) return;
            var dominant = members[0].Kind;
            foreach (var member in members)
                if (PlotEventStyle.Priority(member.Kind) > PlotEventStyle.Priority(dominant))
                    dominant = member.Kind;
            groups.Add(new PlotEventGroup(groupX, dominant, members.Count, members[0], members[^1], members));
            members = null;
        }

        for (var i = FirstAtOrAfter(events, minTime); i < events.Count; i++)
        {
            var e = events[i];
            if (e.TimestampNanoseconds > maxTime) break;
            if (isVisible is not null && !isVisible(e.Kind)) continue;
            var x = (e.TimestampNanoseconds - minTime) / range * widthPixels;
            if (members is not null && x - groupX >= minGapPixels)
                Flush();
            if (members is null)
            {
                members = [];
                groupX = x;
            }
            members.Add(e);
        }
        Flush();
        return groups;
    }

    /// <summary>Index of the first event with a timestamp of at least <paramref name="time"/> (binary search;
    /// events are sorted by time).</summary>
    public static int FirstAtOrAfter(IReadOnlyList<PlotEvent> events, long time)
    {
        int lo = 0, hi = events.Count;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (events[mid].TimestampNanoseconds < time) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>The time span to zoom to for a multi-event group: its events plus a margin, never an
    /// empty range.</summary>
    public static (long Start, long End) ZoomRangeFor(PlotEventGroup group, double marginFraction = 0.25)
    {
        ArgumentNullException.ThrowIfNull(group);
        var start = group.First.TimestampNanoseconds;
        var end = group.Last.TimestampNanoseconds;
        var span = Math.Max(1L, end - start);
        var margin = (long)Math.Max(1d, span * Math.Max(0, marginFraction));
        // A single instant still gets a readable window.
        if (end - start < 1_000) margin = Math.Max(margin, 500_000L);
        return (start - margin, end + margin);
    }

    /// <summary>Group nearest to a pixel (within <paramref name="tolerance"/>), or null.</summary>
    public static PlotEventGroup? HitTest(IReadOnlyList<PlotEventGroup> groups, double x, double tolerance)
    {
        PlotEventGroup? best = null;
        var bestDistance = double.MaxValue;
        foreach (var group in groups)
        {
            var distance = Math.Abs(group.X - x);
            if (distance <= tolerance && distance < bestDistance)
            {
                best = group;
                bestDistance = distance;
            }
        }
        return best;
    }

    /// <summary>Tooltip text: up to <paramref name="maxLabels"/> labels, then "and N more".</summary>
    public static string TooltipText(PlotEventGroup group, int maxLabels = 6)
    {
        ArgumentNullException.ThrowIfNull(group);
        var lines = group.Members.Take(Math.Max(1, maxLabels)).Select(m => m.Label).ToList();
        if (group.Count > lines.Count)
            lines.Add($"and {group.Count - lines.Count} more");
        return string.Join(Environment.NewLine, lines);
    }
}
