using System.Text.Json;

namespace RbgCanInsight.Analysis.Projects;

/// <summary>
/// Detached, read-only metadata supplied by a caller. This type deliberately has no Vector COM dependency:
/// callers must obtain and review the snapshot separately.
/// </summary>
public sealed record VectorMetadataSnapshot(
    string ConfigurationName,
    IReadOnlyList<VectorOfflineSourceMetadata> OfflineSources,
    IReadOnlyList<VectorDatabaseMetadata> Databases,
    IReadOnlyList<VectorDiagnosticMetadata> DiagnosticDescriptions);

/// <param name="FilePath">Absolute path inside the project directory, or a relative path resolved from that directory.</param>
public sealed record VectorOfflineSourceMetadata(string FilePath);

/// <param name="FilePath">Absolute path inside the project directory, or a relative path resolved from that directory.</param>
public sealed record VectorDatabaseMetadata(
    string FilePath,
    int? BusChannelZeroBased,
    bool J1939Pgn = false,
    string? NetworkName = null);

/// <param name="FilePath">Absolute path inside the project directory, or a relative path resolved from that directory.</param>
public sealed record VectorDiagnosticMetadata(
    string FilePath,
    string Qualifier,
    string? NetworkName = null,
    string? InterfaceName = null,
    string? PortName = null);

/// <summary>
/// Converts an already-normalized Vector metadata snapshot into a partial RBG analysis project.
/// It never starts Vector, reads COM, copies files, or imports a complete Vector configuration.
/// Every source must already be staged beneath the project directory.
/// </summary>
public static class VectorMetadataProjectMapper
{
    private static readonly HashSet<string> DbcExtensions = new(StringComparer.OrdinalIgnoreCase) { ".dbc", ".arxml" };
    private static readonly HashSet<string> CatalogExtensions = new(StringComparer.OrdinalIgnoreCase) { ".cdd", ".odx", ".odx-d", ".pdx" };

    /// <summary>Builds an in-memory project. Caller remains responsible for an explicit save.</summary>
    public static AnalysisProject CreateProject(string projectFilePath, VectorMetadataSnapshot snapshot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectFilePath);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!string.Equals(Path.GetExtension(projectFilePath), ".rbgproj", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Output path must use the .rbgproj extension.", nameof(projectFilePath));
        if (snapshot.OfflineSources is null || snapshot.Databases is null || snapshot.DiagnosticDescriptions is null)
            throw new ArgumentException("Metadata collections cannot be null.", nameof(snapshot));

        var projectPath = Path.GetFullPath(projectFilePath);
        var projectRoot = Path.GetDirectoryName(projectPath)
            ?? throw new ArgumentException("Project path must have a parent directory.", nameof(projectFilePath));
        if (!Directory.Exists(projectRoot))
            throw new DirectoryNotFoundException("The project directory must exist; stage approved sources there before mapping.");
        EnsureNoReparsePoints(projectRoot, projectRoot);

        var traces = snapshot.OfflineSources.Select(x => ValidateSource(projectRoot, x.FilePath, ext => IsTraceExtension(ext), "trace")).Distinct(PathComparer()).ToArray();
        var dbcs = snapshot.Databases.Select(x =>
        {
            if (x.BusChannelZeroBased is < 0)
                throw new ArgumentException($"DBC channel must be zero-based and non-negative: {SafeRelative(projectRoot, x.FilePath)}.", nameof(snapshot));
            var path = ValidateSource(projectRoot, x.FilePath, DbcExtensions.Contains, "DBC");
            return (Path: path, x.BusChannelZeroBased, x.J1939Pgn, x.NetworkName);
        }).ToArray();
        if (dbcs.GroupBy(x => (x.Path, x.BusChannelZeroBased, x.J1939Pgn), DbcIdentityComparer.Instance)
            .Any(group => group.Select(x => x.NetworkName).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any()))
            throw new ArgumentException("Conflicting Vector network metadata for the same DBC path and channel; resolve the mapping before import.", nameof(snapshot));
        dbcs = dbcs.DistinctBy(x => (x.Path, x.BusChannelZeroBased, x.J1939Pgn, x.NetworkName), DbcSourceComparer.Instance).ToArray();

        var diagnosticMetadata = snapshot.DiagnosticDescriptions.Select(x =>
        {
            if (string.IsNullOrWhiteSpace(x.Qualifier))
                throw new ArgumentException("Each diagnostic description must have a non-empty ECU qualifier.", nameof(snapshot));
            var path = ValidateSource(projectRoot, x.FilePath, CatalogExtensions.Contains, "diagnostic catalog");
            return (Path: path, x.Qualifier, x.NetworkName, x.InterfaceName, x.PortName);
        }).DistinctBy(x => (x.Path, x.Qualifier, x.NetworkName, x.InterfaceName, x.PortName), DiagnosticSourceComparer.Instance).ToArray();
        var catalogs = diagnosticMetadata.Select(x => x.Path).Distinct(PathComparer()).ToArray();

        var capture = ProjectAssembler.Capture(
            projectPath, null, traces,
            dbcs.Select(x => new ProjectDbcSource(x.Path, x.BusChannelZeroBased, x.J1939Pgn)),
            catalogs, Array.Empty<ProjectMarker>());
        if (capture.SkippedFiles.Count != 0)
            throw new IOException("A staged source disappeared while mapping; project was not returned.");

        var project = capture.Project;
        project.Name = string.IsNullOrWhiteSpace(snapshot.ConfigurationName)
            ? Path.GetFileNameWithoutExtension(projectPath)
            : Path.GetFileNameWithoutExtension(snapshot.ConfigurationName.Trim());
        project.ExtensionData ??= new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        project.ExtensionData["vectorMetadata"] = JsonSerializer.SerializeToElement(new
        {
            schemaVersion = 1,
            source = "Vector metadata snapshot; not a native Vector configuration import",
            configurationName = project.Name,
            databases = dbcs.Select(x => new
            {
                path = Relative(projectRoot, x.Path),
                busChannelZeroBased = x.BusChannelZeroBased,
                j1939Pgn = x.J1939Pgn,
                networkName = x.NetworkName
            }),
            diagnosticDescriptions = diagnosticMetadata.Select(x => new
            {
                path = Relative(projectRoot, x.Path),
                qualifier = x.Qualifier,
                networkName = x.NetworkName,
                interfaceName = x.InterfaceName,
                portName = x.PortName
            })
        });
        return project;
    }

    private static string ValidateSource(string root, string path, Func<string, bool> extensionAllowed, string kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = ResolveSourcePath(root, path);
        if (!IsInside(root, full))
            throw new ArgumentException($"{kind} source must already be inside the project directory: {Path.GetFileName(path)}.");
        EnsureNoReparsePoints(root, full);
        if (!File.Exists(full)) throw new FileNotFoundException($"Staged {kind} source was not found.", full);
        if (!extensionAllowed(Path.GetExtension(full)))
            throw new ArgumentException($"Unsupported {kind} extension '{Path.GetExtension(full)}'.");
        return full;
    }

    private static bool IsTraceExtension(string ext) =>
        new[] { ".asc", ".blf", ".trc", ".csv", ".log", ".txt", ".mf4", ".mdf", ".pcap", ".pcapng" }
            .Contains(ext, StringComparer.OrdinalIgnoreCase);

    private static bool IsInside(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative != "." && !Path.IsPathRooted(relative) &&
            relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static void EnsureNoReparsePoints(string root, string fullPath)
    {
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new ArgumentException("The project directory cannot be a reparse point.");
        var current = root;
        var relative = Path.GetRelativePath(root, fullPath);
        if (relative == ".") return;
        foreach (var segment in relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (!Directory.Exists(current) && !File.Exists(current)) break;
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException($"Reparse point in staged source path is not accepted: {Path.GetFileName(current)}.");
        }
    }

    private static string Relative(string root, string full) => Path.GetRelativePath(root, full).Replace('\\', '/');
    private static string ResolveSourcePath(string root, string path) =>
        Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(root, path));

    private static string SafeRelative(string root, string path) =>
        ResolveSourcePath(root, path) is var normalized && IsInside(root, normalized) ? Relative(root, normalized) : Path.GetFileName(path);
    private static StringComparer PathComparer() => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private sealed class DbcSourceComparer : IEqualityComparer<(string Path, int? BusChannelZeroBased, bool J1939Pgn, string? NetworkName)>
    {
        public static readonly DbcSourceComparer Instance = new();
        public bool Equals((string Path, int? BusChannelZeroBased, bool J1939Pgn, string? NetworkName) x,
            (string Path, int? BusChannelZeroBased, bool J1939Pgn, string? NetworkName) y) =>
            PathComparer().Equals(x.Path, y.Path) && x.BusChannelZeroBased == y.BusChannelZeroBased && x.J1939Pgn == y.J1939Pgn &&
            StringComparer.OrdinalIgnoreCase.Equals(x.NetworkName, y.NetworkName);
        public int GetHashCode((string Path, int? BusChannelZeroBased, bool J1939Pgn, string? NetworkName) obj) =>
            HashCode.Combine(PathComparer().GetHashCode(obj.Path), obj.BusChannelZeroBased, obj.J1939Pgn,
                obj.NetworkName is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(obj.NetworkName));
    }

    private sealed class DbcIdentityComparer : IEqualityComparer<(string Path, int? BusChannelZeroBased, bool J1939Pgn)>
    {
        public static readonly DbcIdentityComparer Instance = new();
        public bool Equals((string Path, int? BusChannelZeroBased, bool J1939Pgn) x,
            (string Path, int? BusChannelZeroBased, bool J1939Pgn) y) =>
            PathComparer().Equals(x.Path, y.Path) && x.BusChannelZeroBased == y.BusChannelZeroBased && x.J1939Pgn == y.J1939Pgn;
        public int GetHashCode((string Path, int? BusChannelZeroBased, bool J1939Pgn) obj) =>
            HashCode.Combine(PathComparer().GetHashCode(obj.Path), obj.BusChannelZeroBased, obj.J1939Pgn);
    }

    private sealed class DiagnosticSourceComparer : IEqualityComparer<(string Path, string Qualifier, string? NetworkName, string? InterfaceName, string? PortName)>
    {
        public static readonly DiagnosticSourceComparer Instance = new();
        public bool Equals((string Path, string Qualifier, string? NetworkName, string? InterfaceName, string? PortName) x,
            (string Path, string Qualifier, string? NetworkName, string? InterfaceName, string? PortName) y) =>
            PathComparer().Equals(x.Path, y.Path) &&
            StringComparer.OrdinalIgnoreCase.Equals(x.Qualifier, y.Qualifier) &&
            StringComparer.OrdinalIgnoreCase.Equals(x.NetworkName, y.NetworkName) &&
            StringComparer.OrdinalIgnoreCase.Equals(x.InterfaceName, y.InterfaceName) &&
            StringComparer.OrdinalIgnoreCase.Equals(x.PortName, y.PortName);
        public int GetHashCode((string Path, string Qualifier, string? NetworkName, string? InterfaceName, string? PortName) obj) =>
            HashCode.Combine(PathComparer().GetHashCode(obj.Path),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Qualifier),
                GetHashCode(obj.NetworkName), GetHashCode(obj.InterfaceName), GetHashCode(obj.PortName));
        private static int GetHashCode(string? value) => value is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(value);
    }
}
