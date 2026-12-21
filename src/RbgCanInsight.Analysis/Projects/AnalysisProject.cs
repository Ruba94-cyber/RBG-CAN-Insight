using System.Text.Json;
using System.Text.Json.Serialization;
using RbgCanInsight.Analysis;

namespace RbgCanInsight.Analysis.Projects;

/// <summary>
/// Portable analysis project (JSON). Unknown properties at any level that carries
/// <c>ExtensionData</c> are preserved on load and written back on save.
/// </summary>
public sealed class AnalysisProject
{
    public const int CurrentSchemaVersion = 1;

    [JsonPropertyOrder(0)] public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    [JsonPropertyOrder(1)] public string Name { get; set; } = "";
    [JsonPropertyOrder(2)] public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    [JsonPropertyOrder(3)] public DateTimeOffset ModifiedUtc { get; set; } = DateTimeOffset.UtcNow;
    [JsonPropertyOrder(4)] public List<TraceFileRef> TraceFiles { get; set; } = new();
    [JsonPropertyOrder(5)] public List<DbcFileRef> DbcFiles { get; set; } = new();
    [JsonPropertyOrder(6)] public List<CatalogFileRef> CatalogFiles { get; set; } = new();
    [JsonPropertyOrder(7)] public List<SavedFilter> Filters { get; set; } = new();
    [JsonPropertyOrder(8)] public List<ProjectMarker> Markers { get; set; } = new();
    [JsonPropertyOrder(9)] public List<ProjectAnnotation> Annotations { get; set; } = new();
    [JsonPropertyOrder(10)] public List<PlottedSignal> PlottedSignals { get; set; } = new();
    [JsonPropertyOrder(11)] public string? TraceColumnLayout { get; set; }
    // Explicitly persist how multiple traces were aligned. Old projects default to ByTime.
    [JsonPropertyOrder(12)] public string TraceMergeMode { get; set; } = "ByTime";
    // Vehicle-event detector configuration (NM mapping, power-state options, signal rules). Absent in old projects.
    [JsonPropertyOrder(13)] public ProjectVehicleEventSettings? VehicleEvents { get; set; }

    [JsonExtensionData] public SortedDictionary<string, JsonElement>? ExtensionData { get; set; }

    /// <summary>Updates <see cref="ModifiedUtc"/>; Save never does this implicitly (deterministic output).</summary>
    public void Touch() => ModifiedUtc = DateTimeOffset.UtcNow;

    internal void Normalize()
    {
        Name ??= "";
        TraceMergeMode = string.IsNullOrWhiteSpace(TraceMergeMode) ? "ByTime" : TraceMergeMode;
        TraceFiles ??= new(); DbcFiles ??= new(); CatalogFiles ??= new(); Filters ??= new();
        Markers ??= new(); Annotations ??= new(); PlottedSignals ??= new();
        foreach (var a in Annotations) a.Tags ??= new();
        foreach (var t in TraceFiles)
        {
            if (!t.IsSession) { t.SessionFiles = null; continue; }
            t.SessionFiles ??= new();
            // Stored paths may come from another OS: normalise separators; unsafe entries are kept verbatim so that
            // validation reports them instead of silently dropping them.
            foreach (var f in t.SessionFiles)
                if (SessionRelativePath.TryNormalize(f.Path, out var n)) f.Path = n;
        }
    }
}

/// <summary>Reference to an external file with integrity data.</summary>
public class ProjectFileRef
{
    /// <summary>Relative (forward slashes, inside the project directory) or absolute when <see cref="External"/>.</summary>
    [JsonPropertyOrder(0)] public string Path { get; set; } = "";
    /// <summary>True when the file lives outside the project directory (absolute path; never read on load).</summary>
    [JsonPropertyOrder(1)] public bool External { get; set; }
    [JsonPropertyOrder(2)] public string? Sha256 { get; set; }
    [JsonPropertyOrder(3)] public long? Length { get; set; }

    [JsonExtensionData] public SortedDictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary>A trace source of the project. For an ordinary file <see cref="ProjectFileRef.Path"/> is the file. For a log
/// session (<see cref="SessionId"/> set) <see cref="ProjectFileRef.Path"/> is the session's ROOT FOLDER (relative inside the
/// project directory, or absolute with <see cref="ProjectFileRef.External"/>), <see cref="SessionId"/> identifies the session
/// below it and <see cref="SessionFiles"/> lists its split files relative to the root. Old projects have none of these.</summary>
public sealed class TraceFileRef : ProjectFileRef
{
    [JsonPropertyOrder(10)] public string? SessionId { get; set; }
    [JsonPropertyOrder(11)] public List<ProjectSessionFile>? SessionFiles { get; set; }

    /// <summary>R2-21: time shift (nanoseconds, added to this trace's timestamps) that aligns it to the project baseline
    /// trace. Additive: absent in older projects (null means unaligned); older readers keep it in ExtensionData.</summary>
    [JsonPropertyOrder(12)] public long? AlignmentOffsetNanoseconds { get; set; }
    /// <summary>R2-21: residual clock drift in parts per million relative to the baseline, when estimated.</summary>
    [JsonPropertyOrder(13)] public double? AlignmentDriftPpm { get; set; }

    [JsonIgnore] public bool IsSession => !string.IsNullOrEmpty(SessionId);
}

/// <summary>One split file of a session reference: path relative to the session root ('/' separators) and its size.
/// Sizes (not hashes) are recorded: sessions can hold many gigabytes.</summary>
public sealed class ProjectSessionFile
{
    public string Path { get; set; } = "";
    public long Length { get; set; }
    [JsonExtensionData] public SortedDictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class DbcFileRef : ProjectFileRef
{
    [JsonPropertyOrder(10)] public int? BusChannel { get; set; }
    [JsonPropertyOrder(11)] public bool J1939Pgn { get; set; }
}

public sealed class CatalogFileRef : ProjectFileRef
{
    /// <summary>"CDD" or "ODX".</summary>
    [JsonPropertyOrder(10)] public string Kind { get; set; } = "";
}

public static class SavedFilterKinds
{
    public const string Frame = "Frame";
    public const string Diagnostic = "Diagnostic";
}

public sealed class SavedFilter
{
    public string Name { get; set; } = "";
    public string? SearchText { get; set; }
    public string? FilterExpression { get; set; }
    /// <summary>Which language <see cref="SearchText"/> / <see cref="FilterExpression"/> is written in: null or
    /// "Frame" (the Trace filter, all projects written before this field existed) or "Diagnostic" (see
    /// <see cref="SavedFilterKinds"/>). Unknown values are preserved.</summary>
    public string? Kind { get; set; }
    [JsonExtensionData] public SortedDictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class ProjectMarker
{
    public long FrameIndex { get; set; }
    public double TimestampSeconds { get; set; }
    public string Text { get; set; } = "";
    public string? Category { get; set; }
    [JsonExtensionData] public SortedDictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary>Analyst note over a time range or a frame range. All text is author-supplied; nothing is generated.</summary>
public sealed class ProjectAnnotation
{
    public string Id { get; set; } = "";
    public double? StartSeconds { get; set; }
    public double? EndSeconds { get; set; }
    public long? StartFrame { get; set; }
    public long? EndFrame { get; set; }
    public string Title { get; set; } = "";
    public string? Note { get; set; }
    public List<string> Tags { get; set; } = new();
    public string? Author { get; set; }
    [JsonExtensionData] public SortedDictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class PlottedSignal
{
    public string Message { get; set; } = "";
    public string Signal { get; set; } = "";
    public int? Channel { get; set; }
    public string? DbcName { get; set; }
    public uint Identifier { get; set; }
    public bool Extended { get; set; }
    [JsonExtensionData] public SortedDictionary<string, JsonElement>? ExtensionData { get; set; }
}
