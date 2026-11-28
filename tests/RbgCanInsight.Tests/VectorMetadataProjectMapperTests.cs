using System.Text.Json;
using RbgCanInsight.Analysis.Projects;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class VectorMetadataProjectMapperTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vector-metadata-map-" + Guid.NewGuid().ToString("N"));
    private readonly string _projectPath;
    private readonly string _trace;
    private readonly string _dbc;
    private readonly string _cdd;

    public VectorMetadataProjectMapperTests()
    {
        Directory.CreateDirectory(_root);
        _projectPath = Path.Combine(_root, "offline-demo.rbgproj");
        _trace = Write("sources/replay.asc", "synthetic ASC only\n");
        _dbc = Write("sources/network.dbc", "synthetic DBC only\n");
        _cdd = Write("sources/ecu.cdd", "synthetic CDD only\n");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void MapsStagedSourcesToPortablePartialProjectAndPreservesVectorMetadata()
    {
        var project = VectorMetadataProjectMapper.CreateProject(_projectPath, Snapshot());

        Assert.Equal("UDS-Offline-Demo", project.Name);
        Assert.Equal("sources/replay.asc", Assert.Single(project.TraceFiles).Path);
        var dbc = Assert.Single(project.DbcFiles);
        Assert.Equal("sources/network.dbc", dbc.Path);
        Assert.Equal(0, dbc.BusChannel);
        var catalog = Assert.Single(project.CatalogFiles);
        Assert.Equal("sources/ecu.cdd", catalog.Path);
        Assert.Equal("CDD", catalog.Kind);
        Assert.All(project.TraceFiles.Cast<ProjectFileRef>()
            .Concat(project.DbcFiles).Concat(project.CatalogFiles), f => Assert.False(f.External));

        var extension = project.ExtensionData!["vectorMetadata"];
        Assert.Equal("ECU", extension.GetProperty("diagnosticDescriptions")[0].GetProperty("qualifier").GetString());
        Assert.Equal("CAN1", extension.GetProperty("diagnosticDescriptions")[0].GetProperty("networkName").GetString());
        Assert.Equal("0", extension.GetProperty("databases")[0].GetProperty("busChannelZeroBased").GetRawText());

        ProjectStore.Save(_projectPath, project);
        var loaded = ProjectStore.Load(_projectPath);
        Assert.True(loaded.IsClean, string.Join("; ", loaded.Issues.Select(x => x.Message)));
        var plan = ProjectAssembler.Plan(_projectPath, loaded, openChangedFiles: false);
        Assert.Equal(Path.GetFullPath(_trace), Assert.Single(plan.TracePaths));
        Assert.Equal(Path.GetFullPath(_dbc), Assert.Single(plan.Dbcs).Path);
        Assert.Equal(Path.GetFullPath(_cdd), Assert.Single(plan.CatalogPaths));
        Assert.Contains("vectorMetadata", File.ReadAllText(_projectPath));
        Assert.DoesNotContain(_root, File.ReadAllText(_projectPath), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ResolvesRelativeSnapshotPathsAgainstProjectDirectoryNotCurrentDirectory()
    {
        Assert.NotEqual(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.CurrentDirectory)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(_root)),
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var snapshot = new VectorMetadataSnapshot(
            "relative-demo.cfg",
            new[] { new VectorOfflineSourceMetadata("sources/replay.asc") },
            new[] { new VectorDatabaseMetadata("sources/network.dbc", 0, NetworkName: "CAN1") },
            new[] { new VectorDiagnosticMetadata("sources/ecu.cdd", "ECU", "CAN1") });
        var project = VectorMetadataProjectMapper.CreateProject(_projectPath, snapshot);
        Assert.Equal("sources/replay.asc", Assert.Single(project.TraceFiles).Path);
        Assert.Equal("sources/network.dbc", Assert.Single(project.DbcFiles).Path);
        Assert.Equal("sources/ecu.cdd", Assert.Single(project.CatalogFiles).Path);
    }

    [Fact]
    public void RemovesExactMetadataDuplicatesButKeepsDistinctChannelsAndQualifiers()
    {
        var dbc = new VectorDatabaseMetadata(_dbc, 0, NetworkName: "CAN1");
        var ecu = new VectorDiagnosticMetadata(_cdd, "ECU", "CAN1");
        var snapshot = Snapshot() with
        {
            Databases = new[] { dbc, dbc, new VectorDatabaseMetadata(_dbc, 1, NetworkName: "CAN2") },
            DiagnosticDescriptions = new[] { ecu, ecu, new VectorDiagnosticMetadata(_cdd, "TCU", "CAN1") }
        };

        var project = VectorMetadataProjectMapper.CreateProject(_projectPath, snapshot);
        Assert.Equal(2, project.DbcFiles.Count);
        Assert.Single(project.CatalogFiles);
        var metadata = project.ExtensionData!["vectorMetadata"];
        Assert.Equal(2, metadata.GetProperty("databases").GetArrayLength());
        Assert.Equal(2, metadata.GetProperty("diagnosticDescriptions").GetArrayLength());
        Assert.Contains(metadata.GetProperty("diagnosticDescriptions").EnumerateArray(), x =>
            x.GetProperty("qualifier").GetString() == "TCU");
    }

    [Fact]
    public void RejectsConflictingNetworkMetadataForSameDbcChannelIdentity()
    {
        var snapshot = Snapshot() with
        {
            Databases = new[]
            {
                new VectorDatabaseMetadata(_dbc, 0, NetworkName: "CAN1"),
                new VectorDatabaseMetadata(_dbc, 0, NetworkName: "PowertrainCAN")
            }
        };

        var error = Assert.Throws<ArgumentException>(() =>
            VectorMetadataProjectMapper.CreateProject(_projectPath, snapshot));
        Assert.Contains("Conflicting Vector network metadata", error.Message);
        Assert.False(File.Exists(_projectPath));
    }

    [Fact]
    public void RejectsSourcesOutsideProjectDirectoryBeforeCreatingAnyProject()
    {
        var outside = Path.Combine(Path.GetTempPath(), "outside-" + Guid.NewGuid().ToString("N") + ".asc");
        File.WriteAllText(outside, "synthetic external trace");
        try
        {
            var snapshot = Snapshot() with { OfflineSources = new[] { new VectorOfflineSourceMetadata(outside) } };
            var error = Assert.Throws<ArgumentException>(() => VectorMetadataProjectMapper.CreateProject(_projectPath, snapshot));
            Assert.Contains("inside the project directory", error.Message);
            Assert.False(File.Exists(_projectPath));
        }
        finally { File.Delete(outside); }
    }

    [Fact]
    public void RejectsUnsupportedExtensionsMissingSourcesAndInvalidChannels()
    {
        var unsupported = Snapshot() with
        {
            OfflineSources = new[] { new VectorOfflineSourceMetadata(Write("sources/not-a-trace.bin", "synthetic")) }
        };
        Assert.Contains("Unsupported trace", Assert.Throws<ArgumentException>(() =>
            VectorMetadataProjectMapper.CreateProject(_projectPath, unsupported)).Message);

        var missing = Snapshot() with
        {
            DiagnosticDescriptions = new[] { new VectorDiagnosticMetadata(Path.Combine(_root, "sources/missing.cdd"), "ECU") }
        };
        Assert.Throws<FileNotFoundException>(() => VectorMetadataProjectMapper.CreateProject(_projectPath, missing));

        var invalidChannel = Snapshot() with
        {
            Databases = new[] { new VectorDatabaseMetadata(_dbc, -1) }
        };
        Assert.Contains("zero-based", Assert.Throws<ArgumentException>(() =>
            VectorMetadataProjectMapper.CreateProject(_projectPath, invalidChannel)).Message);
    }

    private VectorMetadataSnapshot Snapshot() => new(
        "UDS-Offline-Demo.cfg",
        new[] { new VectorOfflineSourceMetadata(_trace) },
        new[] { new VectorDatabaseMetadata(_dbc, 0, NetworkName: "CAN1") },
        new[] { new VectorDiagnosticMetadata(_cdd, "ECU", "CAN1", "CAN", "CAN1") });

    private string Write(string relativePath, string content)
    {
        var path = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }
}
