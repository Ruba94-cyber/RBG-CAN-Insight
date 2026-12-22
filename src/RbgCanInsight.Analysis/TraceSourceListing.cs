using System.Globalization;

namespace RbgCanInsight.Analysis;

/// <summary>One loaded source as listed on the Dashboard: everything is already formatted for display.</summary>
public sealed record TraceSourceListItem(string Path, string FileName, string Format, string Frames, string Duration,
    string Channels)
{
    /// <summary>Tooltip text: the full path of a file, or a plain-words location for a log session.</summary>
    public string Location => SourceDisplayName.Location(Path);

    public string Description => FileName + " · " + Format + " · " + Frames + " frames · " + Duration + " · " + Channels;
}

/// <summary>Pure helpers behind the source lists and the "Remove this file" / "Show only this file" context menus:
/// mapping a row, legend entry or list item to the workspace source it belongs to, and formatting source rows.</summary>
public static class TraceSourceListing
{
    /// <summary>Builds a display row. Unknown values (no import summary) are shown as an em dash.</summary>
    public static TraceSourceListItem Format(string path, string fileName, string? format, long? frames,
        double? durationSeconds, int? channels) =>
        new(path, fileName,
            string.IsNullOrWhiteSpace(format) ? "—" : format,
            frames is { } count ? count.ToString("N0", CultureInfo.InvariantCulture) : "—",
            durationSeconds is { } seconds ? seconds.ToString("N3", CultureInfo.InvariantCulture) + " s" : "—",
            channels is { } n ? n.ToString(CultureInfo.InvariantCulture) + (n == 1 ? " channel" : " channels") : "—");

    /// <summary>The workspace path that <paramref name="candidate"/> (a row's source file, a signal's recording)
    /// refers to, or null when it is unknown or no longer part of the workspace. A single-file workspace has no
    /// ambiguity, so an unknown candidate resolves to that one file.</summary>
    public static string? ResolveSource(IReadOnlyList<string> workspace, string? candidate)
    {
        if (workspace.Count == 0) return null;
        if (string.IsNullOrEmpty(candidate))
            return workspace.Count == 1 ? workspace[0] : null;
        foreach (var path in workspace)
            if (TraceSourceRemoval.SamePath(path, candidate)) return path;
        return null;
    }

    /// <summary>"Show only this file" only makes sense when several files are combined.</summary>
    public static bool CanShowOnly(IReadOnlyList<string> workspace, string? source) =>
        workspace.Count > 1 && ResolveSource(workspace, source) is not null;

    public static bool CanRemove(IReadOnlyList<string> workspace, string? source) =>
        ResolveSource(workspace, source) is not null;
}
