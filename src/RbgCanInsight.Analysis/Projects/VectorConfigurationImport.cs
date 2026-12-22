using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using RbgCanInsight.Dbc;

namespace RbgCanInsight.Analysis.Projects;

public enum VectorImportItemStatus
{
    Imported,
    Partial,
    Unsupported,
    Missing
}

public sealed record VectorImportItem(
    string Category,
    string Name,
    VectorImportItemStatus Status,
    string Detail,
    string? SourcePath = null);

public sealed record VectorPanelControlBinding(
    string PanelTitle,
    string ControlName,
    string ControlKind,
    string Label,
    string SymbolKind,
    string NamespaceOrDatabase,
    string MessageName,
    string SignalOrVariableName,
    bool ReadOnly,
    double? MinAlarm = null,
    double? MaxAlarm = null);

public sealed record VectorPanelBindingSummary(
    string PanelTitle,
    string FilePath,
    IReadOnlyList<VectorPanelControlBinding> Controls);

public sealed record VectorSystemVariableInfo(
    string Namespace,
    string Name,
    string Type,
    string Unit,
    string StartValue,
    IReadOnlyDictionary<string, string>? ValueTable = null);

public sealed record VectorConfigurationImportReport(
    string SourcePath,
    string ConfigurationName,
    string ImportMethod,
    IReadOnlyList<VectorImportItem> Items,
    IReadOnlyList<string> ResolvedTracePaths,
    IReadOnlyList<ProjectDbcSource> ResolvedDbcSources,
    IReadOnlyList<string> ResolvedCatalogPaths,
    IReadOnlyList<VectorPanelBindingSummary> Panels,
    IReadOnlyList<VectorSystemVariableInfo> SystemVariables)
{
    public int ImportedCount => Items.Count(i => i.Status == VectorImportItemStatus.Imported);
    public int PartialCount => Items.Count(i => i.Status == VectorImportItemStatus.Partial);
    public int UnsupportedCount => Items.Count(i => i.Status == VectorImportItemStatus.Unsupported);
    public int MissingCount => Items.Count(i => i.Status == VectorImportItemStatus.Missing);
}

/// <summary>
/// Non-destructive importer for Vector CANalyzer/CANoe artifacts (.vector-snapshot.json, .xvp, .vsysvar,
/// and .cfg companion folders with optional read-only COM metadata). Never modifies any Vector file and
/// never reverse-engineers proprietary binary .cfg streams.
/// </summary>
public static class VectorConfigurationImportManager
{
    private static readonly string[] DbcExtensions = [".dbc", ".arxml"];
    private static readonly string[] CatalogExtensions = [".cdd", ".odx", ".odx-d", ".pdx"];
    private static readonly string[] TraceExtensions = [".asc", ".blf", ".trc", ".mf4", ".mdf", ".pcap", ".pcapng"];
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public static VectorConfigurationImportReport Import(
        string inputPath,
        VectorMetadataSnapshot? comSnapshot = null,
        string? importMethodOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        var fullPath = Path.GetFullPath(inputPath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("Vector configuration input was not found.", fullPath);

        var ext = Path.GetExtension(fullPath).ToLowerInvariant();
        return ext switch
        {
            ".json" => ImportSnapshotJson(fullPath),
            ".xvp" => ImportSingleXvp(fullPath),
            ".vsysvar" => ImportSingleSysVar(fullPath),
            ".cfg" => ImportCfgAndCompanions(fullPath, comSnapshot, importMethodOverride),
            _ => throw new NotSupportedException($"Unsupported Vector configuration input '{ext}'. Expected .cfg, .vector-snapshot.json, .xvp, or .vsysvar.")
        };
    }

    private static VectorConfigurationImportReport ImportSnapshotJson(string fullPath)
    {
        RbgCanInsight.DiagData.InputLimits.EnsureWithin(fullPath, "Vector snapshot JSON");
        var json = File.ReadAllText(fullPath);
        var snapshot = JsonSerializer.Deserialize<VectorMetadataSnapshot>(json, JsonOptions)
            ?? throw new InvalidDataException("Snapshot JSON could not be deserialized.");
        if (snapshot.OfflineSources is null || snapshot.Databases is null || snapshot.DiagnosticDescriptions is null)
            throw new InvalidDataException("Snapshot JSON must include OfflineSources, Databases, and DiagnosticDescriptions.");

        var rootDir = Path.GetDirectoryName(fullPath) ?? "";
        var items = new List<VectorImportItem>();
        var traces = new List<string>();
        var dbcs = new List<ProjectDbcSource>();
        var catalogs = new List<string>();

        ResolveSnapshotCollections(rootDir, snapshot, items, traces, dbcs, catalogs, VectorImportItemStatus.Imported, "Snapshot");

        return new VectorConfigurationImportReport(
            fullPath,
            string.IsNullOrWhiteSpace(snapshot.ConfigurationName) ? Path.GetFileNameWithoutExtension(fullPath) : snapshot.ConfigurationName,
            "Snapshot",
            items,
            traces,
            dbcs,
            catalogs,
            [],
            []);
    }

    private static VectorConfigurationImportReport ImportSingleXvp(string fullPath)
    {
        var items = new List<VectorImportItem>();
        var panel = ParseXvp(fullPath, items);
        return new VectorConfigurationImportReport(
            fullPath,
            panel.PanelTitle,
            "PanelXvp",
            items,
            [],
            [],
            [],
            [panel],
            []);
    }

    private static VectorConfigurationImportReport ImportSingleSysVar(string fullPath)
    {
        var items = new List<VectorImportItem>();
        var vars = ParseSysVar(fullPath, items);
        return new VectorConfigurationImportReport(
            fullPath,
            Path.GetFileNameWithoutExtension(fullPath),
            "SysVar",
            items,
            [],
            [],
            [],
            [],
            vars);
    }

    private static VectorConfigurationImportReport ImportCfgAndCompanions(
        string fullPath,
        VectorMetadataSnapshot? comSnapshot,
        string? importMethodOverride)
    {
        var cfgDir = Path.GetDirectoryName(fullPath) ?? "";
        var cfgName = Path.GetFileNameWithoutExtension(fullPath);
        var items = new List<VectorImportItem>();
        var traces = new List<string>();
        var dbcs = new List<ProjectDbcSource>();
        var catalogs = new List<string>();
        var panels = new List<VectorPanelBindingSummary>();
        var sysVars = new List<VectorSystemVariableInfo>();

        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (comSnapshot is not null)
        {
            ResolveSnapshotCollections(cfgDir, comSnapshot, items, traces, dbcs, catalogs, VectorImportItemStatus.Imported, "COM");
            foreach (var p in traces) seenPaths.Add(p);
            foreach (var d in dbcs) seenPaths.Add(d.Path);
            foreach (var c in catalogs) seenPaths.Add(c);
        }

        // Documented text sidecar: <name>.cfg.ini
        var iniPath = fullPath + ".ini";
        if (File.Exists(iniPath))
        {
            var sections = ParseIniSections(iniPath);
            items.Add(new VectorImportItem(
                "Configuration Sidecar",
                Path.GetFileName(iniPath),
                VectorImportItemStatus.Imported,
                $"Read documented .cfg.ini settings ({sections.Count} section(s): {string.Join(", ", sections.Take(6))}).",
                iniPath));
        }

        // Discover co-located standard files without modifying .cfg
        if (Directory.Exists(cfgDir))
        {
            foreach (var file in EnumerateCompanionFiles(cfgDir, maxDepth: 2, maxFiles: 256))
            {
                var fp = Path.GetFullPath(file);
                if (seenPaths.Contains(fp)) continue;
                var ext = Path.GetExtension(fp).ToLowerInvariant();
                if (DbcExtensions.Contains(ext))
                {
                    seenPaths.Add(fp);
                    dbcs.Add(new ProjectDbcSource(fp, null, false));
                    items.Add(new VectorImportItem("Database (folder)", Path.GetFileName(fp), VectorImportItemStatus.Partial,
                        "Co-located with .cfg; confirm channel assignment before applying.", fp));
                }
                else if (CatalogExtensions.Contains(ext))
                {
                    seenPaths.Add(fp);
                    catalogs.Add(fp);
                    items.Add(new VectorImportItem("Diagnostic Catalog (folder)", Path.GetFileName(fp), VectorImportItemStatus.Partial,
                        "Co-located with .cfg; confirm ECU qualifier mapping before applying.", fp));
                }
                else if (TraceExtensions.Contains(ext))
                {
                    seenPaths.Add(fp);
                    traces.Add(fp);
                    items.Add(new VectorImportItem("Trace (folder)", Path.GetFileName(fp), VectorImportItemStatus.Partial,
                        "Co-located trace recording discovered beside .cfg.", fp));
                }
                else if (ext == ".xvp")
                {
                    seenPaths.Add(fp);
                    panels.Add(ParseXvp(fp, items));
                }
                else if (ext == ".vsysvar")
                {
                    seenPaths.Add(fp);
                    sysVars.AddRange(ParseSysVar(fp, items));
                }
            }
        }

        EnrichPanelDbcMatches(items, panels, dbcs);

        // Explicitly declare unsupported proprietary binary .cfg visual state
        items.Add(new VectorImportItem(
            "Graphics Window",
            "Curves, colors, line styles & Y-axis ranges",
            VectorImportItemStatus.Unsupported,
            "Stored in proprietary binary .cfg; not exposed by Vector's documented COM API or public file specification."));
        items.Add(new VectorImportItem(
            "Trace & Desktop Layout",
            "Column widths, window filters & desktop geometry",
            VectorImportItemStatus.Unsupported,
            "Stored in proprietary binary .cfg; not exposed by Vector's documented COM API or public file specification."));
        items.Add(new VectorImportItem(
            "Derived Signals",
            "CAPL expressions & calculated channels",
            VectorImportItemStatus.Unsupported,
            "Requires Vector CAPL runtime; CAN Insight does not execute CAPL scripts."));

        var method = importMethodOverride ?? (comSnapshot is not null ? "ComReadOnlyAndSidecars" : "CfgDirectoryAndIni");
        return new VectorConfigurationImportReport(
            fullPath,
            comSnapshot?.ConfigurationName is { Length: > 0 } n ? n : cfgName,
            method,
            items,
            traces,
            dbcs,
            catalogs,
            panels,
            sysVars);
    }

    private static void ResolveSnapshotCollections(
        string baseDir,
        VectorMetadataSnapshot snapshot,
        List<VectorImportItem> items,
        List<string> traces,
        List<ProjectDbcSource> dbcs,
        List<string> catalogs,
        VectorImportItemStatus foundStatus,
        string sourceLabel)
    {
        foreach (var db in snapshot.Databases)
        {
            var resolved = ResolvePathSafe(baseDir, db.FilePath);
            if (File.Exists(resolved))
            {
                dbcs.Add(new ProjectDbcSource(resolved, db.BusChannelZeroBased, db.J1939Pgn));
                var chText = db.BusChannelZeroBased is int ch ? $"CAN {ch + 1}" : "any channel";
                items.Add(new VectorImportItem("Database", Path.GetFileName(resolved), foundStatus,
                    $"{sourceLabel}: {chText}" + (db.J1939Pgn ? " (J1939 PGN)" : ""), resolved));
            }
            else
            {
                items.Add(new VectorImportItem("Database", Path.GetFileName(db.FilePath), VectorImportItemStatus.Missing,
                    $"Referenced by {sourceLabel} but not found at '{db.FilePath}'.", resolved));
            }
        }

        foreach (var diag in snapshot.DiagnosticDescriptions)
        {
            var resolved = ResolvePathSafe(baseDir, diag.FilePath);
            if (File.Exists(resolved))
            {
                catalogs.Add(resolved);
                items.Add(new VectorImportItem("Diagnostic Catalog", Path.GetFileName(resolved), foundStatus,
                    $"{sourceLabel}: qualifier '{diag.Qualifier}'" + (string.IsNullOrWhiteSpace(diag.InterfaceName) ? "" : $" ({diag.InterfaceName})"), resolved));
            }
            else
            {
                items.Add(new VectorImportItem("Diagnostic Catalog", Path.GetFileName(diag.FilePath), VectorImportItemStatus.Missing,
                    $"Referenced by {sourceLabel} (qualifier '{diag.Qualifier}') but not found.", resolved));
            }
        }

        foreach (var src in snapshot.OfflineSources)
        {
            var resolved = ResolvePathSafe(baseDir, src.FilePath);
            if (File.Exists(resolved))
            {
                traces.Add(resolved);
                items.Add(new VectorImportItem("Offline Source", Path.GetFileName(resolved), foundStatus,
                    $"{sourceLabel} offline source.", resolved));
            }
            else
            {
                items.Add(new VectorImportItem("Offline Source", Path.GetFileName(src.FilePath), VectorImportItemStatus.Missing,
                    $"Referenced by {sourceLabel} but not found.", resolved));
            }
        }
    }

    public static NativeAnalysisConfiguration? BuildVisualizationConfiguration(
        string configurationName,
        IReadOnlyList<VectorPanelBindingSummary> panels,
        IReadOnlyList<SignalTimeline> timelines)
    {
        if (panels.Count == 0 || timelines.Count == 0) return null;

        var bindings = new List<NativeSignalBinding>();
        var nativePanels = new List<NativePanel>();
        var axes = new List<NativeAxisSetting>();
        var usedBindingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var panel in panels)
        {
            var panelBindingNames = new List<string>();
            foreach (var ctrl in panel.Controls)
            {
                if (string.IsNullOrWhiteSpace(ctrl.SignalOrVariableName)) continue;
                var matches = timelines.Where(t =>
                    string.Equals(t.Signal.Name, ctrl.SignalOrVariableName, StringComparison.OrdinalIgnoreCase) &&
                    (string.IsNullOrWhiteSpace(ctrl.MessageName) ||
                     string.Equals(t.Message.Name, ctrl.MessageName, StringComparison.OrdinalIgnoreCase)))
                    .ToArray();

                if (matches.Length != 1) continue;
                var tl = matches[0];
                var bName = $"{panel.PanelTitle} · {tl.Message.Name}.{tl.Signal.Name}";
                if (usedBindingNames.Add(bName))
                {
                    bindings.Add(new NativeSignalBinding(
                        bName,
                        NativeSignalReference.FromTimeline(tl),
                        IsPlotted: true,
                        IsWatched: true));
                    if (ctrl.MinAlarm is { } min && ctrl.MaxAlarm is { } max &&
                        double.IsFinite(min) && double.IsFinite(max) && min < max)
                    {
                        axes.Add(new NativeAxisSetting(
                            $"{tl.Message.Name}.{tl.Signal.Name}",
                            [bName],
                            min,
                            max,
                            "linear",
                            string.IsNullOrWhiteSpace(tl.Signal.Unit) ? null : tl.Signal.Unit));
                    }
                }
                panelBindingNames.Add(bName);
            }

            if (panelBindingNames.Count > 0)
            {
                nativePanels.Add(new NativePanel(panel.PanelTitle, panelBindingNames.Distinct(StringComparer.OrdinalIgnoreCase).ToArray()));
            }
        }

        if (bindings.Count == 0) return null;

        return new NativeAnalysisConfiguration(
            NativeAnalysisConfigurationStore.CurrentSchemaVersion,
            string.IsNullOrWhiteSpace(configurationName) ? "Vector Import" : configurationName,
            new NativePlotSettings(TimeWindowSeconds: 10.0, YAxisModeIndex: 0, ShowInlineLegend: true, LinearInterpolation: false),
            bindings,
            new NativeAnalysisExtras(
                Axes: axes.Count > 0 ? axes : null,
                Panels: nativePanels));
    }

    public static void SaveSharedVisualization(string outputPath, NativeAnalysisConfiguration configuration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(configuration);
        new NativeAnalysisConfigurationStore(outputPath).Write(configuration);
    }

    private static void EnrichPanelDbcMatches(
        List<VectorImportItem> items,
        List<VectorPanelBindingSummary> panels,
        List<ProjectDbcSource> dbcs)
    {
        if (panels.Count == 0 || dbcs.Count == 0) return;

        var dbcLookup = new List<DbcDatabase>();
        var parser = new DbcParser();
        foreach (var d in dbcs)
        {
            if (!string.Equals(Path.GetExtension(d.Path), ".dbc", StringComparison.OrdinalIgnoreCase) || !File.Exists(d.Path))
                continue;
            try
            {
                using var reader = File.OpenText(d.Path);
                dbcLookup.Add(parser.Parse(Path.GetFileNameWithoutExtension(d.Path), reader));
            }
            catch
            {
                // Best-effort enrichment only; malformed DBCs remain surfaced when loaded.
            }
        }
        if (dbcLookup.Count == 0) return;

        foreach (var panel in panels)
        {
            var matched = 0;
            var sysVars = 0;
            foreach (var c in panel.Controls)
            {
                if (c.SymbolKind == "SystemVariable") { sysVars++; continue; }
                var found = dbcLookup.Any(db => db.Messages.Values.Any(m =>
                    (string.IsNullOrWhiteSpace(c.MessageName) || string.Equals(m.Name, c.MessageName, StringComparison.OrdinalIgnoreCase)) &&
                    m.Signals.Any(s => string.Equals(s.Name, c.SignalOrVariableName, StringComparison.OrdinalIgnoreCase))));
                if (found) matched++;
            }

            var idx = items.FindIndex(i =>
                i.Category == "Panel (XVP)" &&
                string.Equals(i.SourcePath, panel.FilePath, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                var orig = items[idx];
                items[idx] = orig with
                {
                    Detail = $"Panel '{panel.PanelTitle}': {panel.Controls.Count} binding(s) ({matched} matched in DBC, {sysVars} system variable(s))."
                };
            }
        }
    }

    private static VectorPanelBindingSummary ParseXvp(string path, List<VectorImportItem> items)
    {
        var doc = LoadXmlSafe(path);
        var panelObj = doc.Root?.Element("Object");
        var panelTitle = panelObj?.Attribute("ControlName")?.Value;
        if (string.IsNullOrWhiteSpace(panelTitle)) panelTitle = Path.GetFileNameWithoutExtension(path);

        var controls = new List<VectorPanelControlBinding>();
        if (panelObj is not null)
        {
            foreach (var obj in panelObj.Descendants("Object"))
            {
                var props = obj.Elements("Property")
                    .Where(p => p.Attribute("Name") is not null)
                    .GroupBy(p => p.Attribute("Name")!.Value, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);

                if (!props.TryGetValue("SymbolConfiguration", out var sym) || string.IsNullOrWhiteSpace(sym))
                    continue;

                var parts = sym.Split(';');
                if (parts.Length < 5) continue;
                var nsOrDb = parts.Length > 2 ? parts[2] : "";
                var msgName = parts.Length > 4 ? parts[4] : "";
                var sigOrVar = parts.Length > 5 ? parts[5] : parts[^1];
                if (string.IsNullOrWhiteSpace(sigOrVar)) continue;
                var ctrlName = obj.Attribute("ControlName")?.Value ?? obj.Attribute("Name")?.Value ?? sigOrVar;
                var typeAttr = obj.Attribute("Type")?.Value ?? "";
                var kind = typeAttr.Split(',')[0].Split('.').LastOrDefault() ?? "Control";
                var label = props.TryGetValue("DescriptionText", out var desc) ? desc : ctrlName;
                var ro = props.TryGetValue("ReadOnlyControl", out var roStr) &&
                    string.Equals(roStr, "True", StringComparison.OrdinalIgnoreCase);
                var symKind = string.IsNullOrWhiteSpace(msgName) ? "SystemVariable" : "Signal";
                double? minAlarm = null;
                double? maxAlarm = null;
                if (props.TryGetValue("AlarmGeneralSettings", out var alarm) && !string.IsNullOrWhiteSpace(alarm))
                {
                    var ap = alarm.Split(';');
                    if (ap.Length >= 4 &&
                        double.TryParse(ap[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lo) &&
                        double.TryParse(ap[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var hi) &&
                        lo < hi)
                    {
                        minAlarm = lo;
                        maxAlarm = hi;
                    }
                }

                controls.Add(new VectorPanelControlBinding(
                    panelTitle, ctrlName, kind, label, symKind, nsOrDb, msgName, sigOrVar, ro, minAlarm, maxAlarm));
            }
        }

        items.Add(new VectorImportItem(
            "Panel (XVP)",
            Path.GetFileName(path),
            VectorImportItemStatus.Imported,
            $"Panel '{panelTitle}': extracted {controls.Count} symbol binding(s).",
            path));
        return new VectorPanelBindingSummary(panelTitle, path, controls);
    }

    private static List<VectorSystemVariableInfo> ParseSysVar(string path, List<VectorImportItem> items)
    {
        var doc = LoadXmlSafe(path);
        var vars = new List<VectorSystemVariableInfo>();
        foreach (var ns in doc.Descendants("namespace"))
        {
            var nsName = ns.Attribute("name")?.Value ?? "";
            if (string.IsNullOrEmpty(nsName)) continue;
            foreach (var v in ns.Elements("variable"))
            {
                var vName = v.Attribute("name")?.Value;
                if (string.IsNullOrWhiteSpace(vName)) continue;
                Dictionary<string, string>? vt = null;
                var vtElem = v.Element("valuetable");
                if (vtElem is not null)
                {
                    vt = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var entry in vtElem.Elements("valuetableentry"))
                    {
                        var val = entry.Attribute("value")?.Value;
                        var label = entry.Attribute("displayString")?.Value ?? entry.Attribute("description")?.Value;
                        if (!string.IsNullOrEmpty(val) && !string.IsNullOrEmpty(label))
                            vt[val] = label;
                    }
                    if (vt.Count == 0) vt = null;
                }
                vars.Add(new VectorSystemVariableInfo(
                    nsName,
                    vName,
                    v.Attribute("type")?.Value ?? "int",
                    v.Attribute("unit")?.Value ?? "",
                    v.Attribute("startValue")?.Value ?? "0",
                    vt));
            }
        }

        var withTables = vars.Count(v => v.ValueTable is { Count: > 0 });
        items.Add(new VectorImportItem(
            "System Variables",
            Path.GetFileName(path),
            VectorImportItemStatus.Imported,
            $"Extracted {vars.Count} system variable definition(s)" + (withTables > 0 ? $" ({withTables} with symbolic value table(s))." : "."),
            path));
        return vars;
    }

    private static XDocument LoadXmlSafe(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > 16 * 1024 * 1024)
            throw new InvalidDataException($"XML file '{Path.GetFileName(path)}' exceeds 16 MB safety limit.");

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 1024
        };
        using (var guardStream = File.OpenRead(path))
        using (var guard = XmlReader.Create(guardStream, settings))
            RbgCanInsight.DiagData.XmlDepthGuard.Check(guard);
        using var stream = File.OpenRead(path);
        using var reader = XmlReader.Create(stream, settings);
        return XDocument.Load(reader, LoadOptions.None);
    }

    private static IReadOnlyList<string> ParseIniSections(string path)
    {
        var sections = new List<string>();
        foreach (var line in File.ReadLines(path))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']') && trimmed.Length > 2)
                sections.Add(trimmed[1..^1]);
        }
        return sections;
    }

    private static IEnumerable<string> EnumerateCompanionFiles(string root, int maxDepth, int maxFiles)
    {
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((root, 0));
        var count = 0;
        while (queue.Count > 0 && count < maxFiles)
        {
            var (dir, depth) = queue.Dequeue();
            string[] files;
            try { files = Directory.GetFiles(dir); }
            catch { continue; }
            foreach (var f in files)
            {
                yield return f;
                if (++count >= maxFiles) yield break;
            }
            if (depth >= maxDepth) continue;
            string[] subdirs;
            try { subdirs = Directory.GetDirectories(dir); }
            catch { continue; }
            foreach (var sub in subdirs)
            {
                var name = Path.GetFileName(sub);
                if (name.StartsWith('.') || name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("obj", StringComparison.OrdinalIgnoreCase))
                    continue;
                queue.Enqueue((sub, depth + 1));
            }
        }
    }

    private static string ResolvePathSafe(string baseDir, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(baseDir, path));
    }
}
