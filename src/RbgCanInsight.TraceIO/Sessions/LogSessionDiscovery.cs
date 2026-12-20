using System.Text.RegularExpressions;

namespace RbgCanInsight.TraceIO.Sessions;

/// <summary>Finds the log sessions inside a folder. The CANedge layout <c>&lt;deviceId&gt;/&lt;session&gt;/&lt;split&gt;.MF4</c>
/// is recognised first; everything else is grouped by generic rules (same folder and format, then absolute-time proximity
/// or, without absolute time, a shared name stem in natural numeric order).</summary>
public static partial class LogSessionDiscovery
{
    [GeneratedRegex("^[0-9A-Fa-f]{8}$")]
    private static partial Regex HexId();

    [GeneratedRegex(@"[\s_\-.]*\d+$")]
    private static partial Regex TrailingNumber();

    public static async Task<LogDiscoveryResult> DiscoverAsync(
        string root,
        LogDiscoveryOptions? options = null,
        ILogFileProvider? provider = null,
        CancellationToken cancellationToken = default)
    {
        options ??= LogDiscoveryOptions.Default;
        provider ??= LocalLogFileProvider.Instance;
        var normalizedRoot = provider.NormalizeRoot(root);
        var entries = await provider.ListAsync(normalizedRoot, cancellationToken);
        var skipped = new List<LogSkippedFile>();
        var candidates = new List<LogSessionFile>();

        foreach (var entry in entries.OrderBy(e => e.RelativePath, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var extension = Path.GetExtension(entry.Name);
            if (LogFormats.IsUnsupportedLoggerExtension(extension))
            {
                skipped.Add(new LogSkippedFile(entry.RelativePath,
                    "Compressed or encrypted logger files (.MFC/.MFE/.MFM) are not supported; convert them to MF4 first."));
                continue;
            }

            if (LogFormats.FromExtension(extension, options.IncludeTextFormats) is not { } format) continue;
            if (entry.Length == 0)
            {
                skipped.Add(new LogSkippedFile(entry.RelativePath, "The file is empty."));
                continue;
            }

            var time = await LogTimeProbe.ProbeAsync(provider, entry, format, cancellationToken);
            if (time.IsUnreadable)
            {
                skipped.Add(new LogSkippedFile(entry.RelativePath, "The file header is unreadable: " + time.Error));
                continue;
            }

            candidates.Add(new LogSessionFile(entry, format, time));
        }

        var sessions = new List<LogSession>();
        var generic = new List<LogSessionFile>();
        var canEdge = new Dictionary<string, List<LogSessionFile>>(StringComparer.Ordinal);
        foreach (var file in candidates)
        {
            if (IsCanEdgeSplit(normalizedRoot, file, out var folder))
            {
                if (!canEdge.TryGetValue(folder, out var list)) canEdge[folder] = list = [];
                list.Add(file);
            }
            else
                generic.Add(file);
        }

        foreach (var (folder, files) in canEdge)
            sessions.Add(BuildCanEdge(normalizedRoot, folder, files));
        sessions.AddRange(GroupGeneric(normalizedRoot, generic, options));

        sessions.Sort(CompareSessions);
        return new LogDiscoveryResult(normalizedRoot, sessions, skipped);
    }

    /// <summary>Re-discovers the folder of a key and returns the matching session, or null when it no longer exists.</summary>
    public static async Task<LogSession?> ResolveAsync(
        LogSessionKey key,
        LogDiscoveryOptions? options = null,
        ILogFileProvider? provider = null,
        CancellationToken cancellationToken = default)
    {
        var result = await DiscoverAsync(key.Root, options, provider, cancellationToken);
        return result.Sessions.FirstOrDefault(s => s.Key.Id == key.Id);
    }

    private static int CompareSessions(LogSession a, LogSession b)
    {
        var sa = a.StartUnixNanoseconds ?? long.MaxValue;
        var sb = b.StartUnixNanoseconds ?? long.MaxValue;
        var byStart = sa.CompareTo(sb);
        return byStart != 0 ? byStart : NaturalStringComparer.Instance.Compare(a.Key.Id, b.Key.Id);
    }

    // ---- CANedge ----

    /// <summary>True for <c>.../&lt;8 hex device id&gt;/&lt;session folder&gt;/&lt;8 hex split&gt;.MF4</c>. The path is judged from its
    /// last three segments, so choosing the SD card root, a device folder or one session folder all work.</summary>
    private static bool IsCanEdgeSplit(string root, LogSessionFile file, out string folder)
    {
        folder = string.Empty;
        if (file.Format != LogFormat.Mf4) return false;
        var stem = Path.GetFileNameWithoutExtension(file.Entry.Name);
        if (!HexId().IsMatch(stem)) return false;
        var segments = FullSegments(file.Entry, root);
        if (segments.Count < 3) return false;
        if (!HexId().IsMatch(segments[^3])) return false;
        folder = string.Join('/', segments.Take(segments.Count - 1));
        return true;
    }

    /// <summary>Path segments of the file's full location (root segments + relative segments).</summary>
    private static List<string> FullSegments(LogFileEntry entry, string root)
    {
        var rootSegments = root.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        return [.. rootSegments, .. entry.RelativePath.Split('/', StringSplitOptions.RemoveEmptyEntries)];
    }

    private static LogSession BuildCanEdge(string root, string folder, List<LogSessionFile> files)
    {
        var segments = folder.Split('/');
        var device = segments[^2];
        var sessionName = segments[^1];
        var relativeDir = RelativeDirectory(files[0].Entry);
        var id = relativeDir.Length > 0 ? relativeDir : sessionName;
        var ordered = files.OrderBy(f => Convert.ToUInt32(Path.GetFileNameWithoutExtension(f.Name), 16)).ToList();
        return Assemble(root, id, LogSessionKind.CanEdge, $"{device} / {sessionName}", device, LogFormat.Mf4, ordered);
    }

    // ---- generic ----

    private static IEnumerable<LogSession> GroupGeneric(
        string root, List<LogSessionFile> files, LogDiscoveryOptions options)
    {
        foreach (var bucket in files.GroupBy(f => (Dir: RelativeDirectory(f.Entry), f.Format)))
        {
            var timed = bucket.Where(f => f.Time.HasAbsoluteStart)
                .OrderBy(f => f.Time.StartUnixNanoseconds!.Value)
                .ThenBy(f => f.Name, NaturalStringComparer.Instance).ToList();
            var untimed = bucket.Where(f => !f.Time.HasAbsoluteStart).ToList();

            foreach (var group in ChainTimed(timed, options))
                yield return AssembleGeneric(root, group, bucket.Key.Format);

            foreach (var stemGroup in untimed.GroupBy(f => Stem(f.Name), StringComparer.OrdinalIgnoreCase))
            {
                var ordered = stemGroup.OrderBy(f => f.Name, NaturalStringComparer.Instance).ToList();
                yield return AssembleGeneric(root, ordered, bucket.Key.Format);
            }
        }
    }

    private static List<List<LogSessionFile>> ChainTimed(List<LogSessionFile> timed, LogDiscoveryOptions options)
    {
        var groups = new List<List<LogSessionFile>>();
        long? knownEnd = null;
        foreach (var file in timed)
        {
            var start = file.Time.StartUnixNanoseconds!.Value;
            if (groups.Count > 0)
            {
                var current = groups[^1];
                var previousStart = current[^1].Time.StartUnixNanoseconds!.Value;
                var gapOk = start - previousStart <= options.MaxSplitStartGap.Ticks * 100;
                var overlapOk = knownEnd is { } end && start <= end + options.OverlapTolerance.Ticks * 100;
                if (gapOk || overlapOk)
                {
                    current.Add(file);
                    if (file.Time.EndUnixNanoseconds is { } e && (knownEnd is null || e > knownEnd)) knownEnd = e;
                    continue;
                }
            }

            groups.Add([file]);
            knownEnd = file.Time.EndUnixNanoseconds;
        }

        return groups;
    }

    private static string Stem(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        var stripped = TrailingNumber().Replace(name, string.Empty);
        return stripped.Length > 0 ? stripped : name;
    }

    private static LogSession AssembleGeneric(string root, List<LogSessionFile> ordered, LogFormat format)
    {
        var first = ordered[0];
        var name = Path.GetFileNameWithoutExtension(first.Name);
        var display = ordered.Count == 1 ? first.Name : $"{name} (+{ordered.Count - 1} more)";
        return Assemble(root, first.Entry.RelativePath, LogSessionKind.Generic, display, null, format, ordered);
    }

    // ---- shared ----

    private static LogSession Assemble(string root, string id, LogSessionKind kind, string display, string? device,
        LogFormat format, List<LogSessionFile> ordered)
    {
        var warnings = new List<string>();
        var allTimed = ordered.All(f => f.Time.HasAbsoluteStart);
        LogTimeBasis basis;
        long? start = null, end = null;
        var lower = false;
        if (allTimed)
        {
            basis = LogTimeBasis.Absolute;
            var byTime = ordered.OrderBy(f => f.Time.StartUnixNanoseconds!.Value)
                .ThenBy(f => f.Name, NaturalStringComparer.Instance).ToList();
            if (!byTime.SequenceEqual(ordered))
                warnings.Add("The split file names and their recorded start times are in a different order; " +
                             "the recorded times are used.");
            ordered = byTime;
            start = ordered[0].Time.StartUnixNanoseconds;
            var best = ordered.Select(f => (End: f.Time.EndUnixNanoseconds ?? f.Time.StartUnixNanoseconds!.Value,
                Known: f.Time.EndUnixNanoseconds is not null)).MaxBy(x => x.End);
            end = best.End;
            lower = !best.Known;
        }
        else
        {
            basis = LogTimeBasis.Sequential;
            if (ordered.Any(f => f.Time.HasAbsoluteStart))
                warnings.Add("Some split files have no absolute time. The files are placed one after another in file order.");
            else
                warnings.Add("These files carry no absolute time. They are placed one after another in file order, " +
                             "so gaps between the recordings are not represented.");
        }

        return new LogSession(new LogSessionKey(root, id), kind, display, device, format, ordered, basis,
            start, end, lower, warnings);
    }

    private static string RelativeDirectory(LogFileEntry entry)
    {
        var slash = entry.RelativePath.LastIndexOf('/');
        return slash < 0 ? string.Empty : entry.RelativePath[..slash];
    }
}
