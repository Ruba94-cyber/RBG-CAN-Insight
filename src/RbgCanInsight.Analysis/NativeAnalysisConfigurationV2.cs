using System.Security.Cryptography;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace RbgCanInsight.Analysis;

/// <summary>Portable reference to a source file (trace, DBC, catalog, mapping). The file itself is never embedded:
/// only its name, an optional relative path, its length and (when computed) its SHA-256, so a later load can
/// tell "same file", "file changed" and "file missing" apart.</summary>
public sealed record NativeFileReference(
    [property: JsonRequired] string Kind,
    [property: JsonRequired] string FileName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RelativePath = null,
    [property: JsonRequired] long Length = 0,
    // Lowercase hex SHA-256, or null when the file was too large to hash at save time (length-only check).
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Sha256 = null,
    // Log-session sources (kind "trace" only): FileName/RelativePath then name the session's ROOT FOLDER, SessionId
    // identifies the session below it and SessionFiles lists its split files (relative to the root) with their sizes.
    // Length is the total size. Absent for ordinary files, so configurations without sessions are unchanged.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SessionId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<NativeSessionFile>? SessionFiles = null)
{
    [JsonIgnore] public bool IsSession => SessionId is not null;
}

/// <summary>One split file of a session source: path relative to the session root ('/' separators) and its size in bytes.</summary>
public sealed record NativeSessionFile(
    [property: JsonRequired] string RelativePath,
    [property: JsonRequired] long Length);

/// <summary>Colour of one curve, addressed by the binding name (never by display order).</summary>
public sealed record NativeCurveStyle([property: JsonRequired] string BindingName, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Color = null);

/// <summary>Limits, scale and unit of an axis shared by the listed bindings. Null limits mean "auto".</summary>
public sealed record NativeAxisSetting(
    [property: JsonRequired] string Name,
    [property: JsonRequired] IReadOnlyList<string> BindingNames,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Min = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Max = null,
    string Scale = "linear",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Unit = null);

/// <summary>A plot panel and the bindings drawn in it; <see cref="HeightWeight"/> is its relative height.</summary>
public sealed record NativePanel(
    [property: JsonRequired] string Title,
    [property: JsonRequired] IReadOnlyList<string> BindingNames,
    double HeightWeight = 1.0);

/// <summary>Search/rule text and channel/identifier restrictions of the trace and signal views.</summary>
public sealed record NativeTraceFilters(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TraceSearchText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TraceRuleText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SignalsSearchText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<int>? Channels = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Identifiers = null);

/// <summary>A frame marker by exact timestamp. The category is the application's marker category name.</summary>
public sealed record NativeMarker(
    [property: JsonRequired] long TimestampNanoseconds,
    [property: JsonRequired] string Category,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Label = null);

/// <summary>Analysis cursors on the shared time axis (nanoseconds). Null = not set.</summary>
public sealed record NativeCursors([property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? CursorANanoseconds = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? CursorBNanoseconds = null);

/// <summary>Which view the analyst was on when the configuration was saved.</summary>
public sealed record NativeViewState([property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ActiveView = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? SelectedNavIndex = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? WindowStartSeconds = null);

/// <summary>A named comparison between two source recordings (by <see cref="NativeFileReference.FileName"/>).</summary>
public sealed record NativeComparison(
    [property: JsonRequired] string Name,
    [property: JsonRequired] string LeftSource,
    [property: JsonRequired] string RightSource,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? BindingNames = null);

/// <summary>
/// Sections added in schema 2. Every section is optional and a missing section means "keep the current behaviour",
/// so a schema 1 file read into this shape loses nothing and a schema 2 file with empty sections behaves like schema 1.
/// </summary>
public sealed record NativeAnalysisExtras(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<NativeFileReference>? Sources = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<NativeCurveStyle>? Curves = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<NativeAxisSetting>? Axes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<NativePanel>? Panels = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] NativeTraceFilters? Filters = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<NativeMarker>? Markers = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] NativeCursors? Cursors = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] NativeViewState? View = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<NativeComparison>? Comparisons = null)
{
    public static NativeAnalysisExtras Empty { get; } = new();

    [JsonIgnore] public IReadOnlyList<NativeFileReference> SourceList => Sources ?? [];
    [JsonIgnore] public IReadOnlyList<NativeCurveStyle> CurveList => Curves ?? [];
    [JsonIgnore] public IReadOnlyList<NativeAxisSetting> AxisList => Axes ?? [];
    [JsonIgnore] public IReadOnlyList<NativePanel> PanelList => Panels ?? [];
    [JsonIgnore] public IReadOnlyList<NativeMarker> MarkerList => Markers ?? [];
    [JsonIgnore] public IReadOnlyList<NativeComparison> ComparisonList => Comparisons ?? [];
}

/// <summary><see cref="SessionIncomplete"/>: the session folder was found but at least one of its recorded files is gone.</summary>
public enum NativeFileState { Ok, Missing, LengthMismatch, HashMismatch, SessionIncomplete }

public sealed record NativeFileCheck(NativeFileReference Reference, NativeFileState State, string? ResolvedPath)
{
    /// <summary>The session key to open when a session reference was located (root folder found), else null.</summary>
    public string? SessionKey => Reference.IsSession && ResolvedPath is not null && State is NativeFileState.Ok
        ? SessionReferenceKey.Format(ResolvedPath, Reference.SessionId!) : null;

    public string Describe() => Reference.IsSession ? DescribeSession() : State switch
    {
        NativeFileState.Ok => $"{Reference.FileName}: same file",
        NativeFileState.Missing => $"{Reference.FileName}: not found (looked for the saved name)",
        NativeFileState.LengthMismatch => $"{Reference.FileName}: found but its size differs from the saved one — it was modified",
        _ => $"{Reference.FileName}: found but its content (SHA-256) differs from the saved one — it was modified",
    };

    private string DescribeSession() => State switch
    {
        NativeFileState.Ok => $"{Reference.FileName} (session {Reference.SessionId}): same files",
        NativeFileState.Missing => $"{Reference.FileName} (session {Reference.SessionId}): folder not found (looked for the saved name)",
        NativeFileState.SessionIncomplete => $"{Reference.FileName} (session {Reference.SessionId}): folder found but a recorded file is missing",
        _ => $"{Reference.FileName} (session {Reference.SessionId}): folder found but a file's size differs from the saved one — it was modified",
    };
}

/// <summary>Describes and re-checks source files referenced by a configuration. Hashing is streamed; files above
/// <see cref="MaxHashedBytes"/> are length-checked only and reported as such (null SHA-256), never silently skipped.</summary>
public static class NativeSourceReferenceChecker
{
    public const long MaxHashedBytes = 512L * 1024 * 1024;
    public const string KindTrace = "trace";
    public const string KindDbc = "dbc";
    public const string KindCatalog = "catalog";
    public const string KindMapping = "mapping";

    public static NativeFileReference Describe(string kind, string path, string? baseDirectory = null)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("Source file was not found.", path);
        string? hash = null;
        if (info.Length <= MaxHashedBytes)
        {
            using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
            hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        string? relative = null;
        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            var candidate = Path.GetRelativePath(baseDirectory, info.FullName);
            if (!candidate.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(candidate)) relative = candidate;
        }
        return new NativeFileReference(kind, info.Name, relative, info.Length, hash);
    }

    /// <summary>Describes a log-session source: its root folder, id and split files (paths relative to the root).
    /// The reference keeps the folder name and, when the folder is inside <paramref name="baseDirectory"/>, its relative path.</summary>
    public static NativeFileReference DescribeSession(string rootFolder, string sessionId, IEnumerable<string> relativeFiles, string? baseDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        var root = Path.GetFullPath(rootFolder);
        if (root.Length > Path.GetPathRoot(root)!.Length) root = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("The session folder was not found.");
        var files = new List<NativeSessionFile>();
        foreach (var file in relativeFiles)
        {
            if (!SessionRelativePath.TryNormalize(file, out var rel))
                throw new ArgumentException("A session file path is not a safe relative path.", nameof(relativeFiles));
            var info = new FileInfo(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!info.Exists) throw new FileNotFoundException("A session file was not found.", info.FullName);
            files.Add(new NativeSessionFile(rel, info.Length));
        }
        if (files.Count == 0) throw new ArgumentException("A session needs at least one file.", nameof(relativeFiles));
        string? relative = null;
        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            var candidate = Path.GetRelativePath(baseDirectory, root);
            if (!candidate.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(candidate)) relative = candidate.Replace('\\', '/');
        }
        var name = Path.GetFileName(root);
        if (name.Length == 0) name = "root";
        return new NativeFileReference(KindTrace, name, relative, files.Sum(f => f.Length), null, sessionId, files);
    }

    /// <summary>Looks each reference up in <paramref name="searchDirectories"/> (relative path first, then file name) and in
    /// <paramref name="knownPaths"/> (files already open, matched by file name). Never guesses by similarity.</summary>
    public static IReadOnlyList<NativeFileCheck> Check(IReadOnlyList<NativeFileReference> references,
        IEnumerable<string> searchDirectories, IEnumerable<string>? knownPaths = null)
    {
        var directories = searchDirectories.Where(d => !string.IsNullOrWhiteSpace(d)).ToArray();
        var known = (knownPaths ?? []).Where(File.Exists).ToArray();
        var results = new List<NativeFileCheck>(references.Count);
        foreach (var reference in references)
        {
            if (reference.IsSession) { results.Add(CheckSession(reference, directories, knownPaths ?? [])); continue; }
            var path = Locate(reference, directories, known);
            if (path is null) { results.Add(new NativeFileCheck(reference, NativeFileState.Missing, null)); continue; }
            var info = new FileInfo(path);
            if (info.Length != reference.Length) { results.Add(new NativeFileCheck(reference, NativeFileState.LengthMismatch, path)); continue; }
            if (reference.Sha256 is null) { results.Add(new NativeFileCheck(reference, NativeFileState.Ok, path)); continue; }
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
            var actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            results.Add(new NativeFileCheck(reference, string.Equals(actual, reference.Sha256, StringComparison.Ordinal)
                ? NativeFileState.Ok : NativeFileState.HashMismatch, path));
        }
        return results;
    }

    private static NativeFileCheck CheckSession(NativeFileReference reference, string[] directories, IEnumerable<string> knownPaths)
    {
        var root = LocateSessionRoot(reference, directories, knownPaths);
        if (root is null) return new NativeFileCheck(reference, NativeFileState.Missing, null);
        var changed = false;
        foreach (var file in reference.SessionFiles ?? [])
        {
            if (!SessionRelativePath.TryNormalize(file.RelativePath, out var rel))
                return new NativeFileCheck(reference, NativeFileState.SessionIncomplete, root);
            var info = new FileInfo(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!info.Exists) return new NativeFileCheck(reference, NativeFileState.SessionIncomplete, root);
            if (info.Length != file.Length) changed = true;
        }
        return new NativeFileCheck(reference, changed ? NativeFileState.LengthMismatch : NativeFileState.Ok, root);
    }

    private static string? LocateSessionRoot(NativeFileReference reference, string[] directories, IEnumerable<string> knownPaths)
    {
        foreach (var directory in directories)
        {
            // Both parts are untrusted file content: only a simple folder name and a safe relative path are accepted,
            // and the folder must resolve inside the search directory (same rules as the project file).
            var full = Path.GetFullPath(directory);
            if (SessionRelativePath.TryNormalize(reference.RelativePath, out var rel))
            {
                var viaRelative = Path.GetFullPath(Path.Combine(full, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (IsInside(full, viaRelative) && Directory.Exists(viaRelative)) return viaRelative.TrimEnd(Path.DirectorySeparatorChar);
            }
            if (IsSimpleFolderName(reference.FileName))
            {
                var byName = Path.GetFullPath(Path.Combine(full, reference.FileName));
                if (IsInside(full, byName) && Directory.Exists(byName)) return byName;
            }
        }
        // An already open session of the same id whose folder has the saved name.
        foreach (var known in knownPaths)
            if (SessionReferenceKey.TryParse(known, out var knownRoot, out var knownId) &&
                string.Equals(knownId, reference.SessionId, StringComparison.Ordinal) &&
                string.Equals(Path.GetFileName(knownRoot), reference.FileName, StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(knownRoot))
                return knownRoot;
        return null;
    }

    private static bool IsInside(string directory, string candidate)
    {
        var rel = Path.GetRelativePath(directory, candidate);
        return rel != ".." && !rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
               !rel.StartsWith("../", StringComparison.Ordinal) && !Path.IsPathRooted(rel);
    }

    /// <summary>True for a single folder name: no separators, not "." or "..", not drive-qualified.</summary>
    internal static bool IsSimpleFolderName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name is not ("." or "..") &&
        name.IndexOfAny(['/', '\\', ':', '\0']) < 0 && !name.Any(char.IsControl);

    private static string? Locate(NativeFileReference reference, string[] directories, string[] known)
    {
        foreach (var directory in directories)
        {
            if (!string.IsNullOrWhiteSpace(reference.RelativePath))
            {
                var viaRelative = Path.GetFullPath(Path.Combine(directory, reference.RelativePath));
                if (File.Exists(viaRelative)) return viaRelative;
            }
            var byName = Path.Combine(directory, reference.FileName);
            if (File.Exists(byName)) return byName;
        }
        return known.FirstOrDefault(p => string.Equals(Path.GetFileName(p), reference.FileName, StringComparison.OrdinalIgnoreCase));
    }
}

internal static class NativeAnalysisExtrasValidator
{
    public const int MaxSources = 64, MaxCurves = 4096, MaxAxes = 64, MaxPanels = 64, MaxMarkers = 5000, MaxComparisons = 64,
        MaxListItems = 256, MaxText = 512;
    private static readonly Regex Color = new("^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly string[] Kinds = [NativeSourceReferenceChecker.KindTrace, NativeSourceReferenceChecker.KindDbc,
        NativeSourceReferenceChecker.KindCatalog, NativeSourceReferenceChecker.KindMapping];

    public static void Validate(NativeAnalysisExtras extras, IReadOnlySet<string> bindingNames)
    {
        if (extras.SourceList.Count > MaxSources || extras.CurveList.Count > MaxCurves || extras.AxisList.Count > MaxAxes ||
            extras.PanelList.Count > MaxPanels || extras.MarkerList.Count > MaxMarkers || extras.ComparisonList.Count > MaxComparisons)
            throw new InvalidDataException("Configuration extras exceed the allowed number of entries.");

        foreach (var source in extras.SourceList)
        {
            if (source is not null && (source.SessionId is not null || source.SessionFiles is not null))
            {
                if (!ValidSession(source))
                    throw new InvalidDataException("A session source reference is invalid (kind, id, file list or sizes).");
                continue;
            }
            if (source is null || !Kinds.Contains(source.Kind) || !Text(source.FileName) || source.Length < 0 ||
                (source.RelativePath is not null && !Text(source.RelativePath)) ||
                (source.Sha256 is not null && !Regex.IsMatch(source.Sha256, "^[0-9a-f]{64}$", RegexOptions.CultureInvariant)))
                throw new InvalidDataException("A source file reference is invalid (kind, name, size or SHA-256).");
        }
        var curveNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var curve in extras.CurveList)
        {
            if (curve is null || !bindingNames.Contains(curve.BindingName) || !curveNames.Add(curve.BindingName) ||
                (curve.Color is not null && !Color.IsMatch(curve.Color)))
                throw new InvalidDataException("A curve style refers to an unknown or repeated binding, or has an invalid #RRGGBB colour.");
        }
        foreach (var axis in extras.AxisList)
        {
            if (axis is null || !Text(axis.Name) || axis.BindingNames is null || axis.BindingNames.Count > MaxListItems ||
                axis.BindingNames.Any(n => !bindingNames.Contains(n)) ||
                (axis.Min is { } min && !double.IsFinite(min)) || (axis.Max is { } max && !double.IsFinite(max)) ||
                (axis.Min is { } lo && axis.Max is { } hi && lo >= hi) ||
                axis.Scale is not ("linear" or "log") ||
                (axis.Scale == "log" && (axis.Min is <= 0 || axis.Max is <= 0)) ||
                (axis.Unit is not null && axis.Unit.Length > 128))
                throw new InvalidDataException("An axis setting is invalid (unknown binding, limits, scale or unit).");
        }
        foreach (var panel in extras.PanelList)
        {
            if (panel is null || !Text(panel.Title) || panel.BindingNames is null || panel.BindingNames.Count > MaxListItems ||
                panel.BindingNames.Any(n => !bindingNames.Contains(n)) || !double.IsFinite(panel.HeightWeight) || panel.HeightWeight is <= 0 or > 100)
                throw new InvalidDataException("A plot panel is invalid (unknown binding or height weight).");
        }
        if (extras.Filters is { } f)
        {
            if ((f.TraceSearchText?.Length ?? 0) > MaxText || (f.TraceRuleText?.Length ?? 0) > 4096 || (f.SignalsSearchText?.Length ?? 0) > MaxText ||
                (f.Channels?.Count ?? 0) > MaxListItems || (f.Channels?.Any(c => c < 0) ?? false) ||
                (f.Identifiers?.Count ?? 0) > MaxListItems || (f.Identifiers?.Any(i => !Text(i)) ?? false))
                throw new InvalidDataException("Trace filters are invalid or too long.");
        }
        foreach (var marker in extras.MarkerList)
        {
            if (marker is null || marker.TimestampNanoseconds < 0 || !Text(marker.Category) || (marker.Label is not null && marker.Label.Length > 120))
                throw new InvalidDataException("A marker has an invalid timestamp, category or label.");
        }
        if (extras.Cursors is { } c && ((c.CursorANanoseconds ?? 0) < 0 || (c.CursorBNanoseconds ?? 0) < 0))
            throw new InvalidDataException("A cursor position cannot be negative.");
        if (extras.View is { } v && ((v.ActiveView?.Length ?? 0) > 120 || (v.SelectedNavIndex ?? 0) < 0 ||
            (v.WindowStartSeconds is { } w && (!double.IsFinite(w) || w < 0))))
            throw new InvalidDataException("The saved view state is invalid.");
        foreach (var cmp in extras.ComparisonList)
        {
            if (cmp is null || !Text(cmp.Name) || !Text(cmp.LeftSource) || !Text(cmp.RightSource) ||
                (cmp.BindingNames?.Count ?? 0) > MaxListItems || (cmp.BindingNames?.Any(n => !bindingNames.Contains(n)) ?? false))
                throw new InvalidDataException("A saved comparison is invalid.");
        }
    }

    public const int MaxSessionFiles = 4096;

    private static bool ValidSession(NativeFileReference source)
    {
        if (source.Kind != NativeSourceReferenceChecker.KindTrace || !Text(source.FileName) || source.Length < 0 ||
            source.Sha256 is not null || !Text(source.SessionId) ||
            !NativeSourceReferenceChecker.IsSimpleFolderName(source.FileName) ||
            (source.RelativePath is not null && (!Text(source.RelativePath) || !SessionRelativePath.TryNormalize(source.RelativePath, out _))) ||
            source.SessionFiles is not { Count: > 0 and <= MaxSessionFiles } files)
            return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (file is null || file.Length < 0 || !SessionRelativePath.TryNormalize(file.RelativePath, out var rel) ||
                !Text(rel) || !seen.Add(rel))
                return false;
        }
        return true;
    }

    private static bool Text(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= MaxText && !value.Any(char.IsControl);
}
