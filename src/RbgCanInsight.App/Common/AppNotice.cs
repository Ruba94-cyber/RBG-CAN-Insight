using RbgCanInsight.Analysis;

namespace RbgCanInsight.App.Common;

/// <summary>Single non-blocking notice banner (overlay, never a layout row). One notice at a time:
/// showing a new one replaces the current one. The optional action runs once, then the banner closes.
/// An optional <c>onClosed</c> callback fires when the banner is dismissed or replaced by another notice
/// (after the action, if the action was chosen), so a feature can release data it kept for its action.
/// Reusable by any feature that wants to tell the user something without a modal dialog.</summary>
public sealed class AppNotice : ObservableObject
{
    private sealed record Entry(string Text, string? ActionLabel, Action? Action, Action? OnClosed)
    {
        public Action? Action { get; set; } = Action;
    }

    private readonly NoticeQueue<Entry> _queue = new();
    private bool _isVisible;
    private string _text = string.Empty;
    private string? _actionLabel;
    private RelayCommand? _runActionCommand;
    private RelayCommand? _dismissCommand;

    public string Text { get => _text; private set => SetProperty(ref _text, value); }
    public string? ActionLabel { get => _actionLabel; private set { if (SetProperty(ref _actionLabel, value)) OnPropertyChanged(nameof(HasAction)); } }
    public bool HasAction => _queue.Current?.Action is not null && !string.IsNullOrWhiteSpace(_actionLabel);
    public bool IsVisible { get => _isVisible; private set => SetProperty(ref _isVisible, value); }

    /// <summary>Shows a notice. An <paramref name="important"/> one (a warning about the loaded data) is not replaced
    /// by later notices: they wait and appear after it is closed.</summary>
    public void Show(string text, string? actionLabel = null, Action? action = null, Action? onClosed = null,
        bool important = false)
    {
        var entry = new Entry(text, actionLabel, action, onClosed);
        if (!_queue.Offer(entry, important, out var replaced)) return;
        replaced?.OnClosed?.Invoke();
        Present();
    }

    public void Dismiss()
    {
        var closed = _queue.Current;
        if (closed is null) return;
        var next = _queue.CloseCurrent();
        if (next is null)
        {
            IsVisible = false;
            ActionLabel = null;
            Text = string.Empty;
            OnPropertyChanged(nameof(HasAction));
        }
        else Present();
        closed.OnClosed?.Invoke();
    }

    private void Present()
    {
        var current = _queue.Current!;
        Text = current.Text;
        ActionLabel = current.ActionLabel;
        OnPropertyChanged(nameof(HasAction));
        IsVisible = true;
    }

    public RelayCommand RunActionCommand => _runActionCommand ??= new RelayCommand(() =>
    {
        // Run the action first so it can still use what the notice kept for it. A notice the action itself
        // shows replaces this one (or waits behind it when this one is important); the banner is closed
        // afterwards only if this notice is still the one on show.
        var entry = _queue.Current;
        var action = entry?.Action;
        if (entry is not null) entry.Action = null;
        action?.Invoke();
        if (ReferenceEquals(_queue.Current, entry))
            Dismiss();
    });

    public RelayCommand DismissCommand => _dismissCommand ??= new RelayCommand(Dismiss);
}
