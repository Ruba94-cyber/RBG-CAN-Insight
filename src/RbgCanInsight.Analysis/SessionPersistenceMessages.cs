namespace RbgCanInsight.Analysis;

/// <summary>Texts and checks for the places that cannot store a log session (yet): saved sessions (.rbgsession) and saved
/// Data Studio analyses. A session is stored only in analysis projects (.rbgproj) and analysis configurations.</summary>
public static class SessionPersistenceMessages
{
    public const string SavedSessionFile =
        "This workspace contains log sessions, which saved sessions (.rbgsession) cannot store yet, so nothing was saved. " +
        "Save an analysis project (.rbgproj) instead: it records the session folder and its files.";

    public const string SavedStudioAnalysis =
        "This analysis uses a log session, which saved Data Studio analyses cannot store yet, so nothing was saved. " +
        "Save an analysis project (.rbgproj) to keep the session.";

    public static bool ContainsSession(IEnumerable<string?> sourcePaths) =>
        sourcePaths.Any(SessionReferenceKey.IsSessionKey);

    /// <summary>Sources of a configuration check that need the user's attention, one line each, English.</summary>
    public static IReadOnlyList<string> ConfigurationProblems(IEnumerable<NativeFileCheck> checks) =>
        [.. checks.Where(check => check.State != NativeFileState.Ok).Select(check => check.Describe())];
}
