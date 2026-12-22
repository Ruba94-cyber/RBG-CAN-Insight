namespace RbgCanInsight.TraceIO.Sessions;

/// <summary>One log file offered by a <see cref="ILogFileProvider"/>.</summary>
/// <param name="FullPath">Provider-specific absolute location (a local path for the local provider).</param>
/// <param name="RelativePath">Path below the provider root, always with '/' separators.</param>
/// <param name="Length">Size in bytes.</param>
/// <param name="LastWriteTimeUtc">Last modification time reported by the provider.</param>
public sealed record LogFileEntry(string FullPath, string RelativePath, long Length, DateTime LastWriteTimeUtc)
{
    public string Name => RelativePath[(RelativePath.LastIndexOf('/') + 1)..];
}

/// <summary>Abstraction over where log files live. Only a local-disk implementation exists; the contract is
/// asynchronous and stream/path based so a remote object store can be added without touching discovery or merging.</summary>
public interface ILogFileProvider
{
    /// <summary>Lists every file below <paramref name="root"/> (recursive, bounded depth), in no particular order.</summary>
    Task<IReadOnlyList<LogFileEntry>> ListAsync(string root, CancellationToken cancellationToken = default);

    /// <summary>Opens a seekable read stream. Used for cheap header probes.</summary>
    Task<Stream> OpenReadAsync(LogFileEntry entry, CancellationToken cancellationToken = default);

    /// <summary>A local file path the existing importers can read. A remote provider downloads to a cache first.</summary>
    Task<string> GetLocalPathAsync(LogFileEntry entry, CancellationToken cancellationToken = default);

    /// <summary>Canonical form of a root, used inside session keys so the same folder always yields the same key.</summary>
    string NormalizeRoot(string root);
}

/// <summary>Reads log files from the local disk.</summary>
public sealed class LocalLogFileProvider : ILogFileProvider
{
    public const int MaxDepth = 8;

    public static LocalLogFileProvider Instance { get; } = new();

    public string NormalizeRoot(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var full = Path.GetFullPath(root);
        var rootOfPath = Path.GetPathRoot(full);
        while (full.Length > (rootOfPath?.Length ?? 1) &&
               (full[^1] == Path.DirectorySeparatorChar || full[^1] == Path.AltDirectorySeparatorChar))
            full = full[..^1];
        return full;
    }

    public Task<IReadOnlyList<LogFileEntry>> ListAsync(string root, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeRoot(root);
        if (!Directory.Exists(normalized))
            throw new DirectoryNotFoundException("The log folder does not exist.");
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = MaxDepth,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System,
            ReturnSpecialDirectories = false
        };
        var result = new List<LogFileEntry>();
        foreach (var path in Directory.EnumerateFiles(normalized, "*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(path);
            if (name.StartsWith("._", StringComparison.Ordinal)) continue; // resource-fork droppings
            FileInfo info;
            try { info = new FileInfo(path); if (!info.Exists) continue; }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            var relative = Path.GetRelativePath(normalized, path)
                .Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');
            result.Add(new LogFileEntry(path, relative, info.Length, info.LastWriteTimeUtc));
        }

        return Task.FromResult<IReadOnlyList<LogFileEntry>>(result);
    }

    public Task<Stream> OpenReadAsync(LogFileEntry entry, CancellationToken cancellationToken = default)
    {
        Stream stream = new FileStream(entry.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
            bufferSize: 4096, FileOptions.RandomAccess);
        return Task.FromResult(stream);
    }

    public Task<string> GetLocalPathAsync(LogFileEntry entry, CancellationToken cancellationToken = default) =>
        Task.FromResult(entry.FullPath);
}
