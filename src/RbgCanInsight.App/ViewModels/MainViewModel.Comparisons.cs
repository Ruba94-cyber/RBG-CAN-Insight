using RbgCanInsight.App.Localization;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using RbgCanInsight.Analysis;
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
    /// <summary>Export source DBC or CDD/ODX definitions independently of trace samples.
    /// The existing catalog search is applied as a case-insensitive AND filter;
    /// original input databases remain unchanged.</summary>
    public AsyncCommand ExportDbcDefinitionsCommand => _exportDbcDefinitionsCommand ??=
        new AsyncCommand(() => ExportCatalogDefinitionsAsync(dbc: true));

    public AsyncCommand CompareDbcFilesCommand => _compareDbcFilesCommand ??=
        new AsyncCommand(CompareDbcFilesDialogAsync);

    public AsyncCommand ExportDbcComparisonCommand => _exportDbcComparisonCommand ??=
        new AsyncCommand(ExportDbcComparisonAsync);

    /// <summary>Navigate from one version-diff row into a loaded DBC only when
    /// source path and understood parsed definitions match that exact version.
    /// Does not apply source changes, substitute a same-named database or infer
    /// an ambiguous 11/29-bit frame or duplicate signal identity.</summary>
    public bool InspectDbcDiffInLoadedDatabase(bool currentVersion)
    {
        var selected = SelectedDbcComparisonDiffRow;
        if (selected is null)
        {
            StatusText = "Select a DBC message or signal difference first.";
            return false;
        }
        if (selected.Change == DbcDefinitionChange.Ambiguous ||
            selected.Scope is not ("Signal" or "Message"))
        {
            StatusText = "Ambiguous or unsupported DBC difference: inspect source definitions manually.";
            return false;
        }
        var which = currentVersion ? "current" : "baseline";
        if ((currentVersion && selected.Change == DbcDefinitionChange.Removed) ||
            (!currentVersion && selected.Change == DbcDefinitionChange.Added))
        {
            StatusText = $"This CAN definition is absent from the {which} version.";
            return false;
        }
        var source = currentVersion ? _comparisonDbcCurrentFile : _comparisonDbcBaselineFile;
        var expected = currentVersion ? _comparisonDbcCurrent : _comparisonDbcBaseline;
        if (expected is null || string.IsNullOrWhiteSpace(source))
        {
            StatusText = "Compare two DBC files before navigating their definitions.";
            return false;
        }
        var matches = _databases.Where(database =>
            _databasePaths.TryGetValue(database.Name, out var path) &&
            string.Equals(Path.GetFullPath(path), Path.GetFullPath(source),
                StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (matches.Length != 1)
        {
            StatusText = matches.Length == 0
                ? $"The exact {which} DBC file is not loaded in DBC Manager."
                : $"Several loaded DBCs use the {which} source path. Resolve duplicate databases first.";
            return false;
        }
        var loaded = matches[0];
        var resolution = DbcDiffNavigationResolver.Resolve(
            selected, currentVersion, expected, source,
            loaded, _databasePaths[loaded.Name]);
        if (resolution.Target is null)
        {
            StatusText = $"{which} DBC inspector: {resolution.Explanation}";
            return false;
        }
        // The pure resolver has already checked exact source, semantic
        // snapshot, frame format and signal multiplicity before UI navigation.
        var target = resolution.Target;
        var databaseRow = DbcDatabases.SingleOrDefault(row =>
            string.Equals(row.Name, loaded.Name, StringComparison.OrdinalIgnoreCase));
        if (databaseRow is null)
        {
            StatusText = "The validated DBC has no unique manager row; refresh the DBC Manager.";
            return false;
        }

        DbcCatalogSearchText = string.Empty;
        SelectedDbcDatabase = databaseRow;
        // The ordinary DBC search uses a debounce timer. Navigation is an
        // explicit action and must populate the target rows immediately even
        // when a previous search hid them or the same database stays selected.
        RebuildDbcMessageRows();
        RebuildDbcSignalRows();
        var frame = target.Identifier.ToString(target.IsExtended ? "X8" : "X3",
            System.Globalization.CultureInfo.InvariantCulture) +
            (target.IsExtended ? "x" : string.Empty);
        var messageRow = DbcMessages.SingleOrDefault(row =>
            row.Database == loaded.Name && row.Identifier == frame &&
            row.Name == target.MessageName);
        if (messageRow is null)
        {
            StatusText = "Unable to display the validated DBC message in the manager.";
            return false;
        }
        SelectedDbcMessage = messageRow;
        SelectedDbcSignal = selected.Scope == "Signal" ?
            DbcSignals.SingleOrDefault(row => row.Database == loaded.Name &&
                row.Identifier == frame && row.Message == target.MessageName &&
                row.Signal == target.SignalName) : null;
        SelectedNavIndex = 2;
        StatusText = $"Inspecting {which} {selected.Scope} 0x{selected.Identifier:X} " +
            $"({(selected.IsExtended ? "29-bit" : "11-bit")}) in " +
            $"{loaded.Name}. Exact source and parsed definitions verified; " +
            "recorded CAN evidence requires a trace and physical channel check.";
        return true;
    }

    /// <summary>Read-only DBC source comparison: does not replace any loaded
    /// DBC or mutate the active CAN decoder. Usable by the Windows GUI gate.</summary>
    public async Task<bool> CompareDbcFilesAsync(string baselinePath, string currentPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baselinePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(currentPath);
        try
        {
            var result = await Task.Run(() =>
            {
                var before = new DbcParser().ParseFile(baselinePath);
                var after = new DbcParser().ParseFile(currentPath);
                var differences = DbcDefinitionComparer.Compare(before, after);
                return (Before: before, After: after, Differences: differences);
            });

            _comparisonDbcBaseline = result.Before;
            _comparisonDbcCurrent = result.After;
            _comparisonDbcBaselineFile = baselinePath;
            _comparisonDbcCurrentFile = currentPath;
            _dbcDefinitionComparison = result.Differences;
            SelectedDbcComparisonDiffRow = null;
            RefreshDbcComparisonRows();
            OnPropertyChanged(nameof(HasDbcComparison));
            OnPropertyChanged(nameof(DbcComparisonSummary));
            StatusText = "Read-only DBC comparison ready. " + result.Differences.Summary +
                ". Export XLSX or CSV ZIP to inspect full before/after values.";
            return true;
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(ex.Message, "DBC comparison failed",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            return false;
        }
    }

    private void RefreshDbcComparisonRows()
    {
        DbcComparisonRows = _dbcDefinitionComparison is null ? [] :
            _dbcDefinitionComparison.Rows.Where(row =>
                !_dbcComparisonChangesOnly || row.Change != DbcDefinitionChange.Unchanged).ToArray();
        if (SelectedDbcComparisonDiffRow is { } selected && !DbcComparisonRows.Contains(selected))
            SelectedDbcComparisonDiffRow = null;
        OnPropertyChanged(nameof(DbcComparisonRows));
    }

    private async Task CompareDbcFilesDialogAsync()
    {
        var beforeDialog = new RbgCanInsight.App.Common.SeamOpenFileDialog
        {
            Filter = "DBC definitions (*.dbc)|*.dbc|All files (*.*)|*.*",
            Title = UiText.Message("Compare DBCs — choose BASELINE file")
        };
        if (beforeDialog.ShowDialog() != true) return;
        var afterDialog = new RbgCanInsight.App.Common.SeamOpenFileDialog
        {
            Filter = "DBC definitions (*.dbc)|*.dbc|All files (*.*)|*.*",
            Title = UiText.Message("Compare DBCs — choose CURRENT file")
        };
        if (afterDialog.ShowDialog() != true) return;
        await CompareDbcFilesAsync(beforeDialog.FileName, afterDialog.FileName);
    }

    private async Task ExportDbcComparisonAsync()
    {
        if (_comparisonDbcBaseline is null || _comparisonDbcCurrent is null ||
            _dbcDefinitionComparison is null) return;
        var save = new RbgCanInsight.App.Common.SeamSaveFileDialog
        {
            Filter = "Excel workbook (*.xlsx)|*.xlsx|CSV files in ZIP (*.zip)|*.zip",
            FilterIndex = 1,
            DefaultExt = ".xlsx",
            FileName = $"dbc-definition-diff-{DateTime.Now:yyyyMMdd-HHmmss}.xlsx",
            Title = UiText.Message("Export read-only DBC definition comparison")
        };
        if (save.ShowDialog() != true) return;
        var archive = save.FilterIndex == 2;
        var destination = Path.ChangeExtension(save.FileName, archive ? ".zip" : ".xlsx");
        var baseline = _comparisonDbcBaseline;
        var current = _comparisonDbcCurrent;
        var comparison = _dbcDefinitionComparison;
        var baselinePath = _comparisonDbcBaselineFile;
        var currentPath = _comparisonDbcCurrentFile;
        try
        {
            await Task.Run(() =>
            {
                var sheets = DbcDefinitionComparisonExport.BuildSheets(
                    baseline, current, comparison, baselinePath, currentPath);
                DbcDefinitionComparisonExport.Write(destination, sheets, csvZip: archive);
            });
            StatusText = $"DBC comparison exported: {Path.GetFileName(destination)}. " +
                comparison.Summary + ". Source DBC files unchanged.";
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(ex.Message, "DBC comparison export failed",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }

    public AsyncCommand ExportDiagnosticDefinitionsCommand => _exportDiagnosticDefinitionsCommand ??=
        new AsyncCommand(() => ExportCatalogDefinitionsAsync(dbc: false));

    /// <summary>Document declared pre-conditions (session, security, other), layouts and what was not
    /// extracted for every loaded CDD/ODX definition, as an Excel workbook or CSV archive.</summary>
    public AsyncCommand ExportDiagnosticConditionsCommand => _exportDiagnosticConditionsCommand ??=
        new AsyncCommand(async () =>
        {
            var catalogs = Mapping.Catalogs;
            if (catalogs.Count == 0)
            {
                StatusText = "Load a CDD, ODX or PDX diagnostic catalog first.";
                return;
            }
            var dialog = new RbgCanInsight.App.Common.SeamSaveFileDialog
            {
                Filter = "Excel workbook (*.xlsx)|*.xlsx|CSV archive (*.zip)|*.zip",
                FilterIndex = 1,
                DefaultExt = ".xlsx",
                AddExtension = true,
                FileName = "diagnostic-conditions-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"),
                Title = UiText.Message("Export diagnostic conditions and access requirements")
            };
            if (dialog.ShowDialog() != true) return;
            var csvArchive = dialog.FilterIndex == 2;
            var destination = Path.ChangeExtension(dialog.FileName, csvArchive ? ".zip" : ".xlsx");
            var temporary = destination + ".partial-" + Guid.NewGuid().ToString("N");
            try
            {
                var sheets = await Task.Run(() => DiagnosticConditionsExport.CreateSheets(catalogs));
                await Task.Run(() =>
                {
                    if (csvArchive) StructuredCsvArchiveExport.Write(temporary, sheets);
                    else StructuredWorkbookExport.Write(temporary, sheets);
                    File.Move(temporary, destination, overwrite: true);
                });
                StatusText = $"Diagnostic conditions exported: {Path.GetFileName(destination)} " +
                             $"({sheets[0].Rows.Count:N0} definitions, {sheets[1].Rows.Count:N0} declared conditions).";
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                StatusText = StatusFormat.Failure("Conditions export", exception);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { /* best effort */ }
            }
        });

    public AsyncCommand CompareDiagnosticFilesCommand => _compareDiagnosticFilesCommand ??=
        new AsyncCommand(CompareDiagnosticFilesDialogAsync);

    public AsyncCommand ExportDiagnosticComparisonCommand => _exportDiagnosticComparisonCommand ??=
        new AsyncCommand(ExportDiagnosticComparisonAsync);

    /// <summary>Open an exact existing source and ECU/identifier, never a same-number
    /// DID from another ECU, another file or an unrelated hierarchy path.</summary>
    public bool InspectDiagnosticDiffInLoadedCatalog(bool currentVersion)
    {
        var selected = SelectedDiagnosticDiffRow;
        if (selected is null)
        {
            StatusText = "Select a diagnostic definition difference first.";
            return false;
        }
        var which = currentVersion ? "current" : "baseline";
        var sourcePath = currentVersion
            ? _comparisonDiagnosticAfterFile : _comparisonDiagnosticBeforeFile;
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            StatusText = "Compare two diagnostic descriptions before opening a definition.";
            return false;
        }
        if ((currentVersion && selected.Change == DiagnosticDefinitionChange.Removed) ||
            (!currentVersion && selected.Change == DiagnosticDefinitionChange.Added))
        {
            StatusText = $"The selected definition is absent from the {which} source.";
            return false;
        }
        var resolution = DiagnosticDiffNavigationResolver.Resolve(
            selected, Mapping.Catalogs, sourcePath);
        if (resolution.Target is null)
        {
            StatusText = $"{which} inspector: {resolution.Explanation}";
            return false;
        }
        if (!CatalogExplorer.TryFocus(resolution.Target))
        {
            StatusText = $"{which} inspector: the matching root or nested parameter " +
                "cannot be selected uniquely in the loaded catalog.";
            return false;
        }
        Uds.SelectedViewIndex = 12;
        SelectedNavIndex = 8;
        StatusText = $"Inspecting {which} {selected.Scope} {selected.Identifier} in ECU " +
            $"{selected.Ecu}. Confirm source provenance; no live ECU value is implied.";
        return true;
    }

    /// <summary>Loads independent baseline/current CDD, ODX or PDX
    /// descriptions for read-only comparison; does not change loaded catalogs.</summary>
    public async Task<bool> CompareDiagnosticFilesAsync(string baselinePath, string currentPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baselinePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(currentPath);
        try
        {
            var loaded = await Task.Run(() =>
            {
                var before = DidCatalog.LoadAll(baselinePath);
                var after = DidCatalog.LoadAll(currentPath);
                var report = DiagnosticDefinitionComparer.Compare(before, after);
                return (Before: before, After: after, Report: report);
            });

            _comparisonDiagnosticBefore = loaded.Before;
            _comparisonDiagnosticAfter = loaded.After;
            _comparisonDiagnosticBeforeFile = baselinePath;
            _comparisonDiagnosticAfterFile = currentPath;
            _diagnosticDefinitionComparison = loaded.Report;
            SelectedDiagnosticDiffRow = null;
            DiagnosticComparisonEcuChoices = ["All ECUs",
                .. loaded.Report.Rows.Select(row => row.Ecu)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(ecu => ecu, StringComparer.OrdinalIgnoreCase)];
            DiagnosticComparisonScopeChoices = ["All types",
                .. loaded.Report.Rows.Select(row => row.Scope)
                    .Distinct(StringComparer.Ordinal).OrderBy(scope => scope, StringComparer.Ordinal)];
            OnPropertyChanged(nameof(DiagnosticComparisonEcuChoices));
            OnPropertyChanged(nameof(DiagnosticComparisonScopeChoices));
            // Reset filters on new source versions. Old ECU and PAR scopes
            // must not hide every row of an otherwise successful comparison.
            _selectedDiagnosticComparisonEcu = "All ECUs";
            _selectedDiagnosticComparisonScope = "All types";
            _diagnosticComparisonSearchText = string.Empty;
            OnPropertyChanged(nameof(SelectedDiagnosticComparisonEcu));
            OnPropertyChanged(nameof(SelectedDiagnosticComparisonScope));
            OnPropertyChanged(nameof(DiagnosticComparisonSearchText));
            RefreshDiagnosticComparisonRows();
            OnPropertyChanged(nameof(HasDiagnosticComparison));
            OnPropertyChanged(nameof(DiagnosticComparisonSummary));
            StatusText = "Read-only CDD/ODX comparison ready. " + loaded.Report.Summary +
                ". Export XLSX or CSV ZIP to inspect the full original definitions.";
            return true;
        }
        catch (Exception exception)
        {
            MessageBox.Show(exception.Message, "Diagnostic definition comparison failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private void RefreshDiagnosticComparisonRows()
    {
        var search = _diagnosticComparisonSearchText.Trim();
        var terms = search.Split(' ',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        DiagnosticComparisonRows = _diagnosticDefinitionComparison is null ? [] :
            _diagnosticDefinitionComparison.Rows.Where(row =>
                (!_diagnosticComparisonChangesOnly ||
                 row.Change != DiagnosticDefinitionChange.Unchanged) &&
                (_selectedDiagnosticComparisonEcu == "All ECUs" ||
                 string.Equals(row.Ecu, _selectedDiagnosticComparisonEcu,
                     StringComparison.OrdinalIgnoreCase)) &&
                (_selectedDiagnosticComparisonScope == "All types" ||
                 row.Scope == _selectedDiagnosticComparisonScope) &&
                terms.All(term =>
                    row.Identifier.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    row.Ecu.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    row.Scope.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    row.Path.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    row.ChangedFields.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    row.BaselineName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    row.CurrentName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    row.BaselineDefinition.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    row.CurrentDefinition.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (SelectedDiagnosticDiffRow is { } selected &&
            !DiagnosticComparisonRows.Contains(selected))
            SelectedDiagnosticDiffRow = null;
        OnPropertyChanged(nameof(DiagnosticComparisonRows));
        OnPropertyChanged(nameof(DiagnosticComparisonVisibleSummary));
    }

    private async Task CompareDiagnosticFilesDialogAsync()
    {
        var beforeDialog = new RbgCanInsight.App.Common.SeamOpenFileDialog
        {
            Filter = DidCatalog.FileDialogFilter,
            Title = UiText.Message("Compare diagnostic descriptions — choose BASELINE CDD/ODX/PDX")
        };
        if (beforeDialog.ShowDialog() != true) return;
        var afterDialog = new RbgCanInsight.App.Common.SeamOpenFileDialog
        {
            Filter = DidCatalog.FileDialogFilter,
            Title = UiText.Message("Compare diagnostic descriptions — choose CURRENT CDD/ODX/PDX")
        };
        if (afterDialog.ShowDialog() != true) return;
        await CompareDiagnosticFilesAsync(beforeDialog.FileName, afterDialog.FileName);
    }

    private async Task ExportDiagnosticComparisonAsync()
    {
        if (_comparisonDiagnosticBefore is null || _comparisonDiagnosticAfter is null ||
            _diagnosticDefinitionComparison is null)
            return;
        var save = new RbgCanInsight.App.Common.SeamSaveFileDialog
        {
            Filter = "Excel workbook (*.xlsx)|*.xlsx|CSV files in ZIP (*.zip)|*.zip",
            FilterIndex = 1,
            DefaultExt = ".xlsx",
            FileName = $"diagnostic-definitions-diff-{DateTime.Now:yyyyMMdd-HHmmss}.xlsx",
            Title = UiText.Message("Export CDD/ODX/PDX definition changes")
        };
        if (save.ShowDialog() != true) return;
        var useZip = save.FilterIndex == 2;
        var target = Path.ChangeExtension(save.FileName, useZip ? ".zip" : ".xlsx");
        var before = _comparisonDiagnosticBefore;
        var after = _comparisonDiagnosticAfter;
        var beforeFile = _comparisonDiagnosticBeforeFile;
        var afterFile = _comparisonDiagnosticAfterFile;
        var report = _diagnosticDefinitionComparison;
        try
        {
            await Task.Run(() =>
            {
                var sheets = DiagnosticDefinitionComparisonExport.BuildSheets(
                    before, after, report, beforeFile, afterFile);
                DiagnosticDefinitionComparisonExport.Write(target, sheets, csvZip: useZip);
            });
            StatusText = "Diagnostic definition diff exported: " +
                Path.GetFileName(target) + ". " + report.Summary +
                ". Source catalogs unchanged.";
        }
        catch (Exception exception)
        {
            MessageBox.Show(exception.Message, "Diagnostic comparison export failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public AsyncCommand ExportSelectedDiagnosticDidCommand => _exportSelectedDiagnosticDidCommand ??=
        new AsyncCommand(() => ExportCatalogDefinitionsAsync(dbc: false, selectedDidOnly: true));

    public AsyncCommand ExportEngineeringParametersCommand => _exportEngineeringParametersCommand ??=
        new AsyncCommand(() => ExportCatalogDefinitionsAsync(dbc: false, engineeringOnly: true));

    private async Task ExportCatalogDefinitionsAsync(
        bool dbc, bool selectedDidOnly = false, bool engineeringOnly = false)
    {
        var databases = _databases.ToArray();
        var catalogs = Mapping.Catalogs;
        if (dbc ? databases.Length == 0 : catalogs.Count == 0)
        {
            StatusText = dbc ? "Load a DBC or ARXML database first." :
                "Load a CDD, ODX or PDX diagnostic catalog first.";
            return;
        }

        var selected = selectedDidOnly ? CatalogExplorer.SelectedDefinition : null;
        if (selectedDidOnly && (selected is null || selected.Kind != "DID" || selected.Did is null))
        {
            StatusText = "Select one diagnostic DID before exporting its definition.";
            return;
        }

        // The user's selection is captured before the file dialog opens; a
        // repeated numeric DID in a different ECU or source must never leak in.
        var didSelection = selectedDidOnly
            ? new DiagnosticDidSelection(selected!.SourceFile, selected.Ecu, selected.Did!.Value, selected.Name)
            : null;
        var filter = selectedDidOnly ? null : dbc ? DbcCatalogSearchText : CatalogExplorer.SearchText;
        var ecuFilter = selectedDidOnly || dbc ? null : CatalogExplorer.SelectedEcuForExport;
        var prefix = selectedDidOnly ? $"selected-did-{selected!.Did!.Value:X4}" :
            engineeringOnly ? "engineering-parameters" :
            dbc ? "dbc-definitions" : "diagnostic-definitions";
        var dialog = new RbgCanInsight.App.Common.SeamSaveFileDialog
        {
            Filter = "Excel workbook (*.xlsx)|*.xlsx|CSV archive (*.zip)|*.zip",
            FilterIndex = 1,
            DefaultExt = ".xlsx",
            AddExtension = true,
            FileName = prefix + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"),
            Title = UiText.Message(selectedDidOnly ? "Export selected DID, engineering PARs and sub-PARs" :
                engineeringOnly ? "Export Engineering Parameters with DID and sub-PAR descriptions" :
                dbc ? "Export DBC definitions (current search)" :
                "Export CDD/ODX definitions (current search)")
        };
        if (dialog.ShowDialog() != true) return;

        // Both formats contain the same filtered source-backed definitions.
        // CSV ZIP is an Excel-friendly fallback for large or externally processed catalogs.
        var csvArchive = dialog.FilterIndex == 2;
        var destination = Path.ChangeExtension(dialog.FileName, csvArchive ? ".zip" : ".xlsx");
        var temporary = destination + ".partial-" + Guid.NewGuid().ToString("N");
        try
        {
            var sheets = await Task.Run(() =>
            {
                return dbc
                    ? CatalogDefinitionExport.CreateDbcSheets(databases, filter)
                    : CatalogDefinitionExport.CreateDiagnosticSheets(
                        catalogs, filter, didSelection, engineeringOnly, ecuFilter);
            });
            var count = sheets.Sum(sheet => sheet.Rows.Count);
            if (count == 0)
            {
                StatusText = "No catalog definitions match the current filter; no file was created.";
                return;
            }

            await Task.Run(() =>
            {
                if (csvArchive)
                    StructuredCsvArchiveExport.Write(temporary, sheets);
                else
                    StructuredWorkbookExport.Write(temporary, sheets);
            });
            File.Move(temporary, destination, overwrite: true);
            StatusText = csvArchive
                ? $"{count:N0} definition row(s) exported in {sheets.Count} CSV tables (ZIP): " +
                  Path.GetFileName(destination)
                : $"{count:N0} definition row(s) exported in {sheets.Count} Excel sheets: " +
                  Path.GetFileName(destination);
        }
        catch (Exception exception)
        {
            StatusText = StatusFormat.Failure("Catalog export", exception);
            MessageBox.Show(exception.Message, "Catalog export failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { /* Preserve the primary error and do not touch source catalogs. */ }
        }
    }

    public AsyncCommand ExportDecodedSignalsCommand => _exportDecodedSignalsCommand ??= new AsyncCommand(async () =>
    {
        if (_timelines.Count == 0)
        {
            StatusText = "No decoded signals to export.";
            return;
        }

        var dialog = new RbgCanInsight.App.Common.SeamSaveFileDialog
        {
            Filter = "CSV (*.csv)|*.csv|Excel workbook (*.xlsx)|*.xlsx",
            FileName = BuildExportBaseName("decoded-signals"),
            Title = UiText.Message("Export decoded signal samples")
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            await Task.Run(() =>
            {
                var rows = _timelines
                    .SelectMany(timeline => timeline.Samples.Select(sample => new
                    {
                        Transmitter = timeline.Message.Transmitter,
                        Message = timeline.Message.Name,
                        Signal = timeline.Signal.Name,
                        Unit = timeline.Signal.Unit,
                        Time = (sample.TimestampNanoseconds / 1_000_000_000d).ToString("F6", System.Globalization.CultureInfo.InvariantCulture),
                        sample.Value,
                        sample.FrameIndex
                    }))
                    .OrderBy(row => row.FrameIndex)
                    .ThenBy(row => row.Message, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(row => row.Signal, StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                var columns = new List<ExportColumn>
                {
                    new("Time [s]", rows.Select(row => row.Time).ToArray()),
                    new("Frame #", rows.Select(row => row.FrameIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
                    new("Transmitter", rows.Select(row => row.Transmitter).ToArray()),
                    new("Message", rows.Select(row => row.Message).ToArray()),
                    new("Signal", rows.Select(row => row.Signal).ToArray()),
                    new("Value", rows.Select(row => row.Value.ToString("G17", System.Globalization.CultureInfo.InvariantCulture)).ToArray()),
                    new("Unit", rows.Select(row => row.Unit).ToArray())
                };

                if (Path.GetExtension(dialog.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
                {
                    TabularExport.WriteXlsx(dialog.FileName, "Decoded signals", columns);
                }
                else
                {
                    TabularExport.WriteCsv(dialog.FileName, columns);
                }
            });

            StatusText = $"Decoded signals exported: {Path.GetFileName(dialog.FileName)}.";
        }
        catch (Exception exception)
        {
            StatusText = StatusFormat.Failure("Decoded export", exception);
            MessageBox.Show(exception.Message, "Export failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    });

}
