using System.Text.Json;

namespace RbgCanInsight.Analysis;

/// <summary>The panel order and panel sizes of one view (Trace, Signals, DBC Manager). Immutable and pure:
/// every operation returns a new layout and every layout is always consistent with the view's default
/// panel list (no unknown, duplicate or missing panel ids, no non-finite sizes).</summary>
public sealed class PanelLayout
{
    public const double MinSize = 20;
    public const double MaxSize = 4000;

    private readonly string[] _defaultOrder;

    private PanelLayout(string[] defaultOrder, string[] order, Dictionary<string, double> sizes)
    {
        _defaultOrder = defaultOrder;
        Order = order;
        Sizes = sizes;
    }

    /// <summary>Panel ids from top to bottom.</summary>
    public IReadOnlyList<string> Order { get; }

    /// <summary>User-chosen sizes (device independent pixels) of the panels that were resized.</summary>
    public IReadOnlyDictionary<string, double> Sizes { get; }

    /// <summary>True when the order and the sizes equal the defaults.</summary>
    public bool IsDefault => Sizes.Count == 0 && Order.SequenceEqual(_defaultOrder);

    public static PanelLayout Default(IReadOnlyList<string> defaultOrder) =>
        Validate(null, null, defaultOrder);

    /// <summary>Merges stored data with the defaults: unknown and duplicate ids are dropped, panels missing from
    /// the stored order are appended in their default order, and invalid sizes are discarded.</summary>
    public static PanelLayout Validate(IEnumerable<string>? storedOrder, IReadOnlyDictionary<string, double>? storedSizes,
        IReadOnlyList<string> defaultOrder)
    {
        var defaults = defaultOrder.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToArray();
        var known = new HashSet<string>(defaults, StringComparer.Ordinal);
        var order = new List<string>();
        if (storedOrder is not null)
            foreach (var id in storedOrder)
                if (id is not null && known.Contains(id) && !order.Contains(id)) order.Add(id);
        foreach (var id in defaults)
            if (!order.Contains(id)) order.Add(id);

        var sizes = new Dictionary<string, double>(StringComparer.Ordinal);
        if (storedSizes is not null)
            foreach (var (id, size) in storedSizes)
                if (known.Contains(id) && double.IsFinite(size) && size > 0)
                    sizes[id] = Math.Clamp(size, MinSize, MaxSize);
        return new PanelLayout(defaults, order.ToArray(), sizes);
    }

    public PanelLayout MoveUp(string id) => MoveBy(id, -1);

    public PanelLayout MoveDown(string id) => MoveBy(id, 1);

    public bool CanMoveUp(string id) => IndexOf(id) > 0;

    public bool CanMoveDown(string id)
    {
        var index = IndexOf(id);
        return index >= 0 && index < Order.Count - 1;
    }

    /// <summary>Moves a panel so that it ends up at <paramref name="targetIndex"/> (clamped); unknown ids are ignored.</summary>
    public PanelLayout MoveTo(string id, int targetIndex)
    {
        var index = IndexOf(id);
        if (index < 0) return this;
        var order = Order.ToList();
        order.RemoveAt(index);
        order.Insert(Math.Clamp(targetIndex, 0, order.Count), id);
        return new PanelLayout(_defaultOrder, order.ToArray(), new Dictionary<string, double>(Sizes, StringComparer.Ordinal));
    }

    public PanelLayout WithSize(string id, double size)
    {
        if (!_defaultOrder.Contains(id) || !double.IsFinite(size) || size <= 0) return this;
        var sizes = new Dictionary<string, double>(Sizes, StringComparer.Ordinal) { [id] = Math.Clamp(size, MinSize, MaxSize) };
        return new PanelLayout(_defaultOrder, Order.ToArray(), sizes);
    }

    public PanelLayout Reset() => Default(_defaultOrder);

    private PanelLayout MoveBy(string id, int delta)
    {
        var index = IndexOf(id);
        return index < 0 ? this : MoveTo(id, index + delta);
    }

    private int IndexOf(string id)
    {
        for (var i = 0; i < Order.Count; i++)
            if (Order[i] == id) return i;
        return -1;
    }
}

/// <summary>The saved layouts of every view, keyed by view id, serialized as JSON in the user's settings.
/// Reading is tolerant: corrupt or unexpected data yields an empty set (defaults) rather than an error.</summary>
public sealed class PanelLayoutSet
{
    private sealed record Stored(List<string> Order, Dictionary<string, double> Sizes);

    private readonly Dictionary<string, Stored> _views = new(StringComparer.Ordinal);

    public int Count => _views.Count;

    /// <summary>The layout of a view validated against its default panel list.</summary>
    public PanelLayout Get(string viewId, IReadOnlyList<string> defaultOrder) =>
        _views.TryGetValue(viewId, out var stored)
            ? PanelLayout.Validate(stored.Order, stored.Sizes, defaultOrder)
            : PanelLayout.Default(defaultOrder);

    public void Set(string viewId, PanelLayout layout)
    {
        if (string.IsNullOrWhiteSpace(viewId)) return;
        if (layout.IsDefault) _views.Remove(viewId);
        else _views[viewId] = new Stored(layout.Order.ToList(), new Dictionary<string, double>(layout.Sizes));
    }

    public void Reset(string viewId) => _views.Remove(viewId);

    public string ToJson()
    {
        var views = _views.ToDictionary(v => v.Key, v => new { order = v.Value.Order, sizes = v.Value.Sizes });
        return JsonSerializer.Serialize(new { version = 1, views });
    }

    public static PanelLayoutSet FromJson(string? json)
    {
        var set = new PanelLayoutSet();
        if (string.IsNullOrWhiteSpace(json)) return set;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("views", out var views)
                || views.ValueKind != JsonValueKind.Object)
                return set;
            foreach (var view in views.EnumerateObject())
            {
                if (view.Value.ValueKind != JsonValueKind.Object) continue;
                var order = new List<string>();
                if (view.Value.TryGetProperty("order", out var orderElement) && orderElement.ValueKind == JsonValueKind.Array)
                    foreach (var item in orderElement.EnumerateArray())
                        if (item.ValueKind == JsonValueKind.String && item.GetString() is { } id) order.Add(id);
                var sizes = new Dictionary<string, double>();
                if (view.Value.TryGetProperty("sizes", out var sizesElement) && sizesElement.ValueKind == JsonValueKind.Object)
                    foreach (var size in sizesElement.EnumerateObject())
                        if (size.Value.ValueKind == JsonValueKind.Number && size.Value.TryGetDouble(out var value)) sizes[size.Name] = value;
                set._views[view.Name] = new Stored(order, sizes);
            }
        }
        catch (JsonException)
        {
            return new PanelLayoutSet();
        }
        return set;
    }
}
