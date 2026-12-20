namespace RbgCanInsight.Analysis;

/// <summary>Ordering rules of the single-slot notice banner (pure, no UI). An informational notice replaces another
/// informational one; an important notice (for example a warning that the loaded data is incomplete) is never
/// replaced by anything: whatever arrives while it is shown waits and appears once it is closed.</summary>
public sealed class NoticeQueue<T> where T : class
{
    /// <summary>Most notices kept waiting; the oldest informational one is dropped beyond this.</summary>
    public const int MaxPending = 6;

    private readonly List<(T Item, bool Important)> _pending = [];

    public T? Current { get; private set; }
    public bool CurrentIsImportant { get; private set; }
    public int PendingCount => _pending.Count;

    /// <summary>Offers a notice. Returns true when it is now the current one. <paramref name="replaced"/> is the
    /// notice that was taken off the banner without being closed by the user, if any.</summary>
    public bool Offer(T item, bool important, out T? replaced)
    {
        replaced = null;
        if (Current is null)
        {
            Current = item;
            CurrentIsImportant = important;
            return true;
        }

        if (CurrentIsImportant)
        {
            _pending.Add((item, important));
            Trim();
            return false;
        }

        replaced = Current;
        Current = item;
        CurrentIsImportant = important;
        return true;
    }

    /// <summary>Closes the current notice and makes the next waiting one current. Returns it (null when none).</summary>
    public T? CloseCurrent()
    {
        if (_pending.Count == 0)
        {
            Current = null;
            CurrentIsImportant = false;
            return null;
        }

        (Current, CurrentIsImportant) = _pending[0];
        _pending.RemoveAt(0);
        return Current;
    }

    private void Trim()
    {
        while (_pending.Count > MaxPending)
        {
            var drop = _pending.FindIndex(p => !p.Important);
            _pending.RemoveAt(drop >= 0 ? drop : 0);
        }
    }
}
