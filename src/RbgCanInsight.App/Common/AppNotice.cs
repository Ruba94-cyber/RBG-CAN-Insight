namespace RbgCanInsight.App.Common;

/// <summary>Single non-blocking notice banner (overlay, never a layout row). One notice at a time:
/// showing a new one replaces the current one. The optional action runs once, then the banner closes.
/// Reusable by any feature that wants to tell the user something without a modal dialog.</summary>
public sealed class AppNotice : ObservableObject
{
    private string _text = string.Empty;
    private string? _actionLabel;
    private Action? _action;
    private bool _isVisible;
    private RelayCommand? _runActionCommand;
    private RelayCommand? _dismissCommand;

    public string Text { get => _text; private set => SetProperty(ref _text, value); }
    public string? ActionLabel { get => _actionLabel; private set { if (SetProperty(ref _actionLabel, value)) OnPropertyChanged(nameof(HasAction)); } }
    public bool HasAction => _action is not null && !string.IsNullOrWhiteSpace(_actionLabel);
    public bool IsVisible { get => _isVisible; private set => SetProperty(ref _isVisible, value); }

    public void Show(string text, string? actionLabel = null, Action? action = null)
    {
        _action = action;
        Text = text;
        ActionLabel = actionLabel;
        OnPropertyChanged(nameof(HasAction));
        IsVisible = true;
    }

    public void Dismiss()
    {
        _action = null;
        IsVisible = false;
        ActionLabel = null;
        Text = string.Empty;
    }

    public RelayCommand RunActionCommand => _runActionCommand ??= new RelayCommand(() =>
    {
        var action = _action;
        Dismiss();
        action?.Invoke();
    });

    public RelayCommand DismissCommand => _dismissCommand ??= new RelayCommand(Dismiss);
}
