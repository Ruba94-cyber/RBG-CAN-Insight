using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using RbgCanInsight.Analysis.Projects;

namespace RbgCanInsight.App.Projects;

public sealed record VectorComReadResult(
    bool Available,
    VectorMetadataSnapshot? Snapshot,
    string StatusMessage);

/// <summary>
/// Optional, late-bound read-only COM metadata reader for Vector CANalyzer.
/// Has zero compile-time dependency on Vector assemblies, refuses to interfere with an already-running
/// CANw64.exe process, never calls Save() or Measurement.Start(), and falls back cleanly when Vector is absent.
/// </summary>
public static class VectorComMetadataReader
{
    public static VectorComReadResult TryReadCfgMetadata(string cfgPath)
    {
        if (!OperatingSystem.IsWindows())
            return new VectorComReadResult(false, null, "Vector COM inspection is only available on Windows.");

        var comType = Type.GetTypeFromProgID("CANalyzer.Application", throwOnError: false);
        if (comType is null)
            return new VectorComReadResult(false, null, "Vector CANalyzer COM server is not registered on this PC.");

        if (Process.GetProcessesByName("CANw64").Length > 0)
            return new VectorComReadResult(false, null, "A CANalyzer (CANw64.exe) process is already running; skipping COM inspection to avoid interfering with the active session.");

        object? app = null;
        try
        {
            app = Activator.CreateInstance(comType);
            if (app is null)
                return new VectorComReadResult(false, null, "Failed to activate CANalyzer.Application COM instance.");

            // Read-only open: Open(path, readOnly=true, promptUser=false)
            InvokeMethod(app, "Open", Path.GetFullPath(cfgPath), true, false);
            var config = GetProp(app, "Configuration");
            var configName = Path.GetFileNameWithoutExtension(GetProp(config, "FullName")?.ToString() ?? cfgPath);

            var databases = new List<VectorDatabaseMetadata>();
            var general = GetProp(config, "GeneralSetup");
            var dbSetup = GetProp(general, "DatabaseSetup");
            var dbColl = GetProp(dbSetup, "Databases");
            foreach (var db in EnumerateCom(dbColl))
            {
                var path = GetProp(db, "FullName")?.ToString() ?? GetProp(db, "Path")?.ToString();
                if (string.IsNullOrWhiteSpace(path)) continue;
                int? ch = null;
                var rawCh = GetProp(db, "Channel");
                if (rawCh is int c && c > 0) ch = c - 1;
                var net = GetProp(db, "Network")?.ToString();
                databases.Add(new VectorDatabaseMetadata(path, ch, false, net));
            }

            var diags = new List<VectorDiagnosticMetadata>();
            var diagSetup = GetProp(general, "DiagnosticsSetup");
            var diagColl = GetProp(diagSetup, "DiagDescriptions");
            foreach (var dd in EnumerateCom(diagColl))
            {
                var path = GetProp(dd, "FilePath")?.ToString() ?? GetProp(dd, "FullName")?.ToString();
                var qual = GetProp(dd, "Qualifier")?.ToString() ?? GetProp(dd, "Name")?.ToString() ?? "ECU";
                if (string.IsNullOrWhiteSpace(path)) continue;
                var iface = GetProp(dd, "Interface")?.ToString();
                diags.Add(new VectorDiagnosticMetadata(path, qual, null, iface, null));
            }

            var offlineSources = new List<VectorOfflineSourceMetadata>();
            var offlineSetup = GetProp(config, "OfflineSetup");
            var sourceObj = GetProp(offlineSetup, "Source");
            var srcFiles = GetProp(sourceObj, "Files");
            foreach (var sf in EnumerateCom(srcFiles))
            {
                var path = GetProp(sf, "FullName")?.ToString() ?? GetProp(sf, "Path")?.ToString();
                if (!string.IsNullOrWhiteSpace(path))
                    offlineSources.Add(new VectorOfflineSourceMetadata(path));
            }

            var snapshot = new VectorMetadataSnapshot(configName, offlineSources, databases, diags);
            return new VectorComReadResult(true, snapshot,
                $"Read {databases.Count} database(s), {diags.Count} diagnostic description(s), and {offlineSources.Count} offline source(s) via read-only COM.");
        }
        catch (Exception ex) when (ex is COMException or TargetInvocationException or InvalidOperationException or MissingMethodException)
        {
            return new VectorComReadResult(false, null, "Vector COM inspection failed: " + (ex.InnerException?.Message ?? ex.Message));
        }
        finally
        {
            if (app is not null)
            {
                try { InvokeMethod(app, "Quit"); } catch { }
                try { if (Marshal.IsComObject(app)) Marshal.FinalReleaseComObject(app); } catch { }
            }
        }
    }

    private static object? GetProp(object? target, string name) =>
        target?.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, null);

    private static object? InvokeMethod(object? target, string name, params object?[] args) =>
        target?.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, target, args);

    private static IEnumerable<object> EnumerateCom(object? collection)
    {
        if (collection is null) yield break;
        if (GetProp(collection, "Count") is int count)
        {
            for (var i = 1; i <= count; i++)
            {
                object? item = null;
                try { item = collection.GetType().InvokeMember("Item", BindingFlags.GetProperty, null, collection, [i]); }
                catch { }
                if (item is not null) yield return item;
            }
        }
    }
}
