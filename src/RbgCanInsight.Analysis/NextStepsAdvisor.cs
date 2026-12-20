using System.Globalization;

namespace RbgCanInsight.Analysis;

/// <summary>One suggestion in the "Next steps" panel. <see cref="ActionId"/> is one of <see cref="NextStepActions"/>.</summary>
public sealed record NextStep(string Text, string ActionId);

public static class NextStepActions
{
    public const string LoadDbc = "load-dbc";
    public const string Plot = "plot";
    public const string OpenUds = "open-uds";
    public const string OpenErrors = "open-errors";
    public const string ExploreTrace = "explore-trace";
    public const string ExportForAi = "export-ai";
}

/// <summary>What the advisor knows about the open trace. Counts only, no frame data.</summary>
public sealed record NextStepsContext(
    int DecodedSignalCount,
    bool HasDbc,
    int DiagnosticConversationCount,
    int ErrorFrameCount,
    int PlottedSignalCount);

/// <summary>Pure rules that turn the content of the opened file into at most <see cref="MaxSteps"/> next steps.
/// The list is never empty: a trace always offers "Explore the Trace view" and "Export for AI".</summary>
public static class NextStepsAdvisor
{
    public const int MaxSteps = 5;

    public static IReadOnlyList<NextStep> Suggest(NextStepsContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var steps = new List<NextStep>(MaxSteps);

        if (!context.HasDbc)
            steps.Add(new NextStep("Load a DBC to decode signals", NextStepActions.LoadDbc));
        if (context.DecodedSignalCount > 0 && context.PlottedSignalCount <= 0)
            steps.Add(new NextStep("Plot a signal", NextStepActions.Plot));
        if (context.DiagnosticConversationCount > 0)
            steps.Add(new NextStep(
                Format("Review {0} diagnostic conversation{1}", context.DiagnosticConversationCount),
                NextStepActions.OpenUds));
        if (context.ErrorFrameCount > 0)
            steps.Add(new NextStep(
                Format("Check {0} bus error frame{1}", context.ErrorFrameCount),
                NextStepActions.OpenErrors));
        if (steps.Count < 2)
            steps.Add(new NextStep("Explore the Trace view", NextStepActions.ExploreTrace));
        steps.Add(new NextStep("Export for AI to ask questions about this trace", NextStepActions.ExportForAi));

        return steps.Take(MaxSteps).ToArray();
    }

    private static string Format(string template, int count) =>
        string.Format(CultureInfo.InvariantCulture, template, count.ToString("N0", CultureInfo.InvariantCulture),
            count == 1 ? "" : "s");
}

/// <summary>Where the "don't show again" choice lives (the app settings file; an in-memory fake in tests).</summary>
public interface INextStepsSettings
{
    bool Dismissed { get; set; }
}

/// <summary>Visibility and content of the panel, independent of WPF. The panel appears after a trace is opened,
/// can be hidden for this trace, or dismissed for good; it can always be shown again on request.</summary>
public sealed class NextStepsPanelState(INextStepsSettings settings)
{
    private IReadOnlyList<NextStep> _steps = [];

    public bool IsVisible { get; private set; }
    public IReadOnlyList<NextStep> Steps => _steps;
    public bool IsDismissedForGood => settings.Dismissed;

    /// <summary>A new trace was opened: show the panel unless the user turned it off.</summary>
    public void OnTraceOpened(NextStepsContext context)
    {
        if (settings.Dismissed)
        {
            Hide();
            return;
        }

        _steps = NextStepsAdvisor.Suggest(context);
        IsVisible = true;
    }

    /// <summary>The same trace was re-analysed (DBC loaded, signal plotted): refresh the list only while it is showing.</summary>
    public void OnContextChanged(NextStepsContext context)
    {
        if (IsVisible) _steps = NextStepsAdvisor.Suggest(context);
    }

    public void OnTraceClosed() => Hide();

    /// <summary>Hide for now; the panel comes back with the next trace.</summary>
    public void Hide()
    {
        IsVisible = false;
        _steps = [];
    }

    /// <summary>Hide and remember the choice.</summary>
    public void DismissForGood()
    {
        settings.Dismissed = true;
        Hide();
    }

    /// <summary>"Show next steps": clears the saved choice and shows the panel now.</summary>
    public void ShowOnRequest(NextStepsContext context)
    {
        settings.Dismissed = false;
        _steps = NextStepsAdvisor.Suggest(context);
        IsVisible = true;
    }
}
