using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.FaultTests;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Analysis.Reports;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.App.Common;
using RbgCanInsight.Correlation;
using RbgCanInsight.Dbc;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using RbgCanInsight.TraceIO.Demo;
using RbgCanInsight.TraceIO.Doip;
using RbgCanInsight.TraceIO.Sessions;

namespace RbgCanInsight.App.ViewModels;

public sealed partial class MainViewModel
{
    private void AddRecent(string path, string kind)
    {
        var existing = RecentFiles.FirstOrDefault(item =>
            string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            RecentFiles.Remove(existing);
        }

        RecentFiles.Insert(0, new RecentFile(path, kind));
        while (RecentFiles.Count > 10)
        {
            RecentFiles.RemoveAt(RecentFiles.Count - 1);
        }

        SaveRecentFiles();
    }

    private string BuildExportBaseName(string suffix)
    {
        var trace = _traceWorkspacePaths.Count > 1 && _activeTraceWorkspacePath is null
            ? $"{SourceDisplayName.LabelWithoutExtension(_traceWorkspacePaths[0])}-multi-{_traceWorkspacePaths.Count}"
            : string.IsNullOrWhiteSpace(_tracePath)
                ? "trace"
                : SourceDisplayName.LabelWithoutExtension(_tracePath);
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            trace = trace.Replace(invalid, '_');
        }

        return $"{trace}-{suffix}.csv";
    }

    private void SaveRecentFiles()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RecentFilePath)!);
            File.WriteAllText(RecentFilePath, JsonSerializer.Serialize(RecentFiles.ToArray()));
        }
        catch
        {
            // Recent-files persistence is best-effort.
        }
    }

    private void LoadRecentFiles()
    {
        try
        {
            if (!File.Exists(RecentFilePath))
            {
                return;
            }

            var items = JsonSerializer.Deserialize<RecentFile[]>(File.ReadAllText(RecentFilePath)) ?? [];
            foreach (var item in items.Take(10))
            {
                RecentFiles.Add(item);
            }
        }
        catch
        {
            // Ignore corrupt recent list.
        }
    }

    /// <summary>Drag &amp; drop entry point: routes each dropped file to the right loader.</summary>
    public async Task HandleDroppedFilesAsync(IReadOnlyList<string> paths)
    {
        // A test report is a .csv too, so it must not reach the trace import.
        var reports = paths.Where(FaultTestReport.IsReport).ToArray();
        paths = paths.Except(reports).ToArray();
        var catalogs = paths.Where(path => Path.GetExtension(path).ToLowerInvariant() is ".cdd" or ".pdx" ||
            Path.GetExtension(path).StartsWith(".odx", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (catalogs.Length > 0) await Mapping.LoadCatalogsAsync(catalogs);
        var dbcFiles = paths
            .Where(path =>
                path.EndsWith(".dbc", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".arxml", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (dbcFiles.Length > 0)
        {
            await LoadDbcAsync(dbcFiles);
        }

        var traces = paths.Where(TraceImporter.IsSupported)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (traces.Length > 1)
        {
            if (TraceMergeModeDialog.Ask(System.Windows.Application.Current?.MainWindow, traces.Length) is { } mode)
                await LoadTraceSessionWithRememberedDbcAsync(traces, mode);
        }
        else if (traces.Length == 1)
        {
            await LoadTraceWithRememberedDbcAsync(traces[0]);
        }
        foreach (var report in reports) RequestFaultTestReport(report);
    }

}
