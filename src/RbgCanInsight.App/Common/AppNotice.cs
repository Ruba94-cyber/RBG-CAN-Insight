namespace RbgCanInsight.App.Common;

/// <summary>Single non-blocking notice banner (overlay, never a layout row). One notice at a time:
/// showing a new one replaces the current one. The optional action runs once, then the banner closes.
/// An optional <c>onClosed</c> callback fires when the banner is dismissed or replaced by another notice
/// (after the action, if the action was chosen), so a feature can release data it kept for its action.
/// Reusable by any feature that wants to tell the user something without a modal dialog.</summary>
public sealed class AppNotice : ObservableObject
{
    private string _text = string.Empty;
    private string? _actionLabel;
    private Action? _action;
    private Action? _onClosed;
    private int _version;
    private bool _isVisible;
    private RelayCommand? _runActionCommand;
    private RelayCommand? _dismissCommand;

    public string Text { get => _text; private set => SetProperty(ref _text, value); }
    public string? ActionLabel { get => _actionLabel; private set { if (SetProperty(ref _actionLabel, value)) OnPropertyChanged(nameof(HasAction)); } }
    public bool HasAction => _action is not null && !string.IsNullOrWhiteSpace(_actionLabel);
    public bool IsVisible { get => _isVisible; private set => SetProperty(ref _isVisible, value); }

    public void Show(string text, string? actionLabel = null, Action? action = null, Action? onClosed = null)
    {
        var previousClosed = _onClosed;
        _onClosed = null;
        previousClosed?.Invoke();
        _version++;
        _action = action;
        _onClosed = onClosed;
        Text = text;
        ActionLabel = actionLabel;
        OnPropertyChanged(nameof(HasAction));
        IsVisible = true;
    }

    public void Dismiss()
    {
        var closed = _onClosed;
        _action = null;
        _onClosed = null;
        IsVisible = false;
        ActionLabel = null;
        Text = string.Empty;
        closed?.Invoke();
    }

    public RelayCommand RunActionCommand => _runActionCommand ??= new RelayCommand(() =>
    {
        // Run the action first so it can still use what the notice kept for it; a notice the action itself
        // shows (a result message) is left open.
        var action = _action;
        var version = _version;
        _action = null;
        action?.Invoke();
        if (_version == version)
            Dismiss();
    });

    public RelayCommand DismissCommand => _dismissCommand ??= new RelayCommand(Dismiss);
}
