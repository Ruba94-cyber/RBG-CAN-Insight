using System.Collections.Concurrent;

namespace RbgCanInsight.Analysis;

/// <summary>Text shown to the user for a trace source. An ordinary source is a file path; a log-session source is an opaque
/// key (<c>rbgsession:...</c>) that must never reach the UI. Every place that used to take the file name of a source path
/// goes through this helper, so a session is shown by its display name (for example "device / session") and its location
/// is described in words.</summary>
public static class SourceDisplayName
{
    private static readonly ConcurrentDictionary<string, string> Registered = new(StringComparer.Ordinal);

    /// <summary>Remembers the display name the session catalog produced for a session key. Later calls to
    /// <see cref="Label"/> return it instead of the name derived from the key.</summary>
    public static void Register(string sessionKey, string displayName)
    {
        if (!SessionReferenceKey.IsSessionKey(sessionKey) || string.IsNullOrWhiteSpace(displayName)) return;
        Registered[sessionKey] = displayName.Trim();
    }

    /// <summary>Forgets every registered name (tests).</summary>
    public static void ClearRegistered() => Registered.Clear();

    public static bool IsSession(string? path) => SessionReferenceKey.IsSessionKey(path);

    /// <summary>Short name: the file name of an ordinary path, the display name of a session. Never the raw key.</summary>
    public static string Label(string? path)
    {
        if (string.IsNullOrEmpty(path)) return string.Empty;
        if (!IsSession(path)) return Path.GetFileName(path);
        if (Registered.TryGetValue(path, out var name)) return name;
        return SessionReferenceKey.TryParse(path, out var root, out var id) ? FromKeyParts(root, id) : "Log session";
    }

    /// <summary>Like <see cref="Label"/> with the containing folder appended when two sources share a name.</summary>
    public static string LabelWithFolder(string path)
    {
        var label = Label(path);
        var folder = Path.GetFileName(Folder(path));
        return string.IsNullOrEmpty(folder) ? label : $"{label} — {folder}";
    }

    /// <summary>Name without extension (export file names). A session has no extension.</summary>
    public static string LabelWithoutExtension(string? path) =>
        IsSession(path) ? Label(path) : Path.GetFileNameWithoutExtension(path ?? string.Empty);

    /// <summary>Name for a suggested export file: <see cref="LabelWithoutExtension"/> with characters that are invalid in a file
    /// name replaced by '_' and no leading/trailing blanks. Empty when the source has no usable name.</summary>
    public static string SafeFileStem(string? path)
    {
        var stem = LabelWithoutExtension(path);
        foreach (var invalid in Path.GetInvalidFileNameChars())
            stem = stem.Replace(invalid, '_');
        return stem.Trim();
    }

    /// <summary>Folder that identifies the source: the directory of a file, the root folder of a session.
    /// Used as the key of the per-folder DBC memory and for "same folder" comparisons.</summary>
    public static string Folder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        if (IsSession(path))
            return SessionReferenceKey.TryParse(path, out var root, out _) ? root : string.Empty;
        try { return Path.GetDirectoryName(Path.GetFullPath(path)) ?? string.Empty; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return string.Empty; }
    }

    /// <summary>Human description for tooltips and evidence text: the full path of a file, or "Log session X in folder Y".</summary>
    public static string Location(string? path)
    {
        if (string.IsNullOrEmpty(path)) return string.Empty;
        if (!IsSession(path)) return path;
        var folder = Folder(path);
        return folder.Length == 0 ? Label(path) : $"{Label(path)} (log session in folder {folder})";
    }

    /// <summary>Display name derived from the key alone: the last two segments of a folder-like id ("device/session"),
    /// the file name of a file-like id.</summary>
    internal static string FromKeyParts(string root, string id)
    {
        var segments = id.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return Path.GetFileName(root);
        if (Path.HasExtension(segments[^1]) || segments.Length == 1) return segments[^1];
        return segments[^2] + " / " + segments[^1];
    }
}
