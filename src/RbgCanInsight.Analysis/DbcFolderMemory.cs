using System.Text.Json;

namespace RbgCanInsight.Analysis;

/// <summary>One remembered DBC assignment: the file and how it was assigned (bus channel index as shown in
/// the DBC manager, 0 = any channel, and whether J1939 PGN matching was on).</summary>
public sealed record RememberedDbc(string Path, int ChannelIndex = 0, bool MatchByPgn = false);

/// <summary>Outcome of looking a folder up: DBC files that still exist, and paths that are gone.</summary>
public sealed record DbcMemoryResolution(IReadOnlyList<RememberedDbc> Existing, IReadOnlyList<string> Missing);

/// <summary>Remembers, per trace folder, which DBC files were assigned, so reopening a trace from the same
/// folder can restore them. Pure and bounded: at most <see cref="MaxFolders"/> folders are kept (least
/// recently used are dropped first). The data holds file paths and lives only in the user's local settings;
/// it is never written to exported files.</summary>
public sealed class DbcFolderMemory
{
    public const int MaxFolders = 200;
    public const int MaxDbcsPerFolder = 32;

    private readonly int _maxFolders;
    // Oldest first; the last entry is the most recently used.
    private readonly List<(string Key, List<RememberedDbc> Dbcs)> _entries = [];

    public DbcFolderMemory(int maxFolders = MaxFolders) => _maxFolders = Math.Max(1, maxFolders);

    public int Count => _entries.Count;

    /// <summary>Case-insensitive, separator-agnostic key for a folder; blank when the folder is empty.</summary>
    public static string NormalizeKey(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return string.Empty;
        var key = folder.Trim().Replace('\\', '/');
        while (key.Length > 1 && key.EndsWith('/')) key = key[..^1];
        return key.ToLowerInvariant();
    }

    /// <summary>Replaces the folder's remembered list with <paramref name="dbcs"/> (an empty list forgets the
    /// folder) and marks it most recently used.</summary>
    public void Record(string? folder, IEnumerable<RememberedDbc> dbcs)
    {
        var key = NormalizeKey(folder);
        if (key.Length == 0) return;
        var list = new List<RememberedDbc>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dbc in dbcs)
        {
            if (string.IsNullOrWhiteSpace(dbc.Path) || !seen.Add(dbc.Path)) continue;
            list.Add(dbc with { ChannelIndex = Math.Max(0, dbc.ChannelIndex) });
            if (list.Count >= MaxDbcsPerFolder) break;
        }

        _entries.RemoveAll(e => e.Key == key);
        if (list.Count == 0) return;
        _entries.Add((key, list));
        while (_entries.Count > _maxFolders) _entries.RemoveAt(0);
    }

    /// <summary>The remembered DBCs of a folder in their original order (empty when unknown). Reading does not
    /// change the eviction order.</summary>
    public IReadOnlyList<RememberedDbc> Lookup(string? folder)
    {
        var key = NormalizeKey(folder);
        foreach (var entry in _entries)
            if (entry.Key == key) return entry.Dbcs.ToArray();
        return [];
    }

    /// <summary>Lookup split by whether each file still exists; missing files are reported, not applied.</summary>
    public DbcMemoryResolution Resolve(string? folder, Func<string, bool> fileExists)
    {
        var existing = new List<RememberedDbc>();
        var missing = new List<string>();
        foreach (var dbc in Lookup(folder))
        {
            if (fileExists(dbc.Path)) existing.Add(dbc);
            else missing.Add(dbc.Path);
        }
        return new DbcMemoryResolution(existing, missing);
    }

    public string ToJson()
    {
        var folders = _entries.Select(e => new
        {
            key = e.Key,
            dbcs = e.Dbcs.Select(d => new { path = d.Path, channel = d.ChannelIndex, pgn = d.MatchByPgn })
        });
        return JsonSerializer.Serialize(new { version = 1, folders });
    }

    /// <summary>Tolerant loader: null, empty, corrupt or partly malformed data yields whatever entries could
    /// be read (possibly none) and never throws.</summary>
    public static DbcFolderMemory FromJson(string? json, int maxFolders = MaxFolders)
    {
        var memory = new DbcFolderMemory(maxFolders);
        if (string.IsNullOrWhiteSpace(json)) return memory;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("folders", out var folders) ||
                folders.ValueKind != JsonValueKind.Array)
                return memory;
            foreach (var folder in folders.EnumerateArray())
            {
                try
                {
                    if (folder.ValueKind != JsonValueKind.Object ||
                        !folder.TryGetProperty("key", out var key) || key.ValueKind != JsonValueKind.String ||
                        !folder.TryGetProperty("dbcs", out var dbcs) || dbcs.ValueKind != JsonValueKind.Array)
                        continue;
                    var list = new List<RememberedDbc>();
                    foreach (var dbc in dbcs.EnumerateArray())
                    {
                        if (dbc.ValueKind != JsonValueKind.Object ||
                            !dbc.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String)
                            continue;
                        var channel = dbc.TryGetProperty("channel", out var c) && c.ValueKind == JsonValueKind.Number &&
                                      c.TryGetInt32(out var ci) ? ci : 0;
                        var pgn = dbc.TryGetProperty("pgn", out var p) && p.ValueKind == JsonValueKind.True;
                        list.Add(new RememberedDbc(path.GetString()!, channel, pgn));
                    }
                    memory.Record(key.GetString(), list);
                }
                catch (Exception)
                {
                    // Skip a malformed entry, keep the rest.
                }
            }
        }
        catch (Exception)
        {
            // Corrupt data: start empty.
        }
        return memory;
    }
}
