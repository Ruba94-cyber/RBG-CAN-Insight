using RbgCanInsight.Analysis.FaultTests;

namespace RbgCanInsight.App.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>Raised when a fault test report was dropped or passed on the command line; the window owns the panel.</summary>
    public event EventHandler<string>? FaultTestReportRequested;

    public void RequestFaultTestReport(string path) => FaultTestReportRequested?.Invoke(this, path);

    /// <summary>Checks the tests of a report against the open recording. Null when a newer trace replaced it meanwhile.</summary>
    public async Task<IReadOnlyList<FaultReactionResult>?> VerifyFaultTestsAsync(FaultTestReport report, double offsetMs)
    {
        var frames = _framesSnapshot;
        var timelines = _timelines;
        var transactions = _insightTransactions;
        try
        {
            // The registry is drained before the frame storage is released.
            var results = await _sourceStatisticsJobs.Run(token =>
                new FaultReactionVerifier(frames, timelines, () => transactions, token).Verify(report, offsetMs, token));
            return ReferenceEquals(frames, _framesSnapshot) ? results : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }
}
