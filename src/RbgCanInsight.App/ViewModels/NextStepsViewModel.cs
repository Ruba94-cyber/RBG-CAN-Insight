using RbgCanInsight.Analysis;
using RbgCanInsight.App.Common;

namespace RbgCanInsight.App.ViewModels;

/// <summary>One clickable suggestion in the panel.</summary>
public sealed record NextStepItem(string Text, string ActionId, RelayCommand Invoke)
{
    public string AutomationId => "nextSteps.step." + ActionId;
}

/// <summary>WPF-facing wrapper of <see cref="NextStepsPanelState"/>: the rules and the visibility logic are pure and unit
/// tested; this class only raises change notifications and runs the chosen action through the main view model.</summary>
public sealed class NextStepsViewModel : ObservableObject
{
    private sealed class StoreSettings : INextStepsSettings
    {
        public bool Dismissed
        {
            get => AppSettingsStore.LoadNextStepsDismissed();
            set => AppSettingsStore.SaveNextStepsDismissed(value);
        }
    }

    private readonly NextStepsPanelState _state;
    private readonly Action<string> _runAction;
    private readonly AppNotice _notice;
    private readonly Func<NextStepsContext> _context;
    private IReadOnlyList<NextStepItem> _steps = [];
    private RelayCommand? _hideCommand;
    private RelayCommand? _dismissForGoodCommand;

    public NextStepsViewModel(Action<string> runAction, AppNotice notice, Func<NextStepsContext> context,
        INextStepsSettings? settings = null)
    {
        _runAction = runAction;
        _notice = notice;
        _context = context;
        _state = new NextStepsPanelState(settings ?? new StoreSettings());
    }

    public bool IsVisible => _state.IsVisible;

    private bool _isCollapsed;
    /// <summary>Only the title is shown: the card gets out of the way as soon as the user moves to another page.</summary>
    public bool IsCollapsed
    {
        get => _isCollapsed;
        set => SetProperty(ref _isCollapsed, value);
    }

    private RelayCommand? _toggleCommand;
    public RelayCommand ToggleCommand => _toggleCommand ??= new RelayCommand(() => IsCollapsed = !IsCollapsed);
    public IReadOnlyList<NextStepItem> Steps => _steps;

    public RelayCommand HideCommand => _hideCommand ??= new RelayCommand(() =>
    {
        _state.Hide();
        Refresh();
    });

    public RelayCommand DismissForGoodCommand => _dismissForGoodCommand ??= new RelayCommand(() =>
    {
        _state.DismissForGood();
        Refresh();
        _notice.Show("Next steps are turned off. You can bring them back with Show next steps in the left rail.",
            "Show next steps", ShowOnRequest);
    });

    /// <summary>A new trace finished loading and analysing.</summary>
    public void OnTraceOpened()
    {
        _state.OnTraceOpened(_context());
        IsCollapsed = false;
        Refresh();
    }

    /// <summary>The open trace was re-analysed (for example a DBC was loaded).</summary>
    public void OnContextChanged()
    {
        _state.OnContextChanged(_context());
        Refresh();
    }

    public void OnTraceClosed()
    {
        _state.OnTraceClosed();
        Refresh();
    }

    public void ShowOnRequest()
    {
        _state.ShowOnRequest(_context());
        IsCollapsed = false;
        Refresh();
    }

    private void Refresh()
    {
        _steps = _state.Steps
            .Select(step => new NextStepItem(step.Text, step.ActionId, new RelayCommand(() => _runAction(step.ActionId))))
            .ToArray();
        OnPropertyChanged(nameof(Steps));
        OnPropertyChanged(nameof(IsVisible));
    }
}
