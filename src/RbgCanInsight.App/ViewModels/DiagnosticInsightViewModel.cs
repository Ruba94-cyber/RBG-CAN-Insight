using RbgCanInsight.App.Localization;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows.Data;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.App.Common;
using RbgCanInsight.Correlation;
using RbgCanInsight.DiagData;

namespace RbgCanInsight.App.ViewModels;

/// <summary>State of the "Events &amp; Diagnostics" workspace: the vehicle-event timeline, DTC stories, ECU identity
/// cards, flash / security / state views and the conformance report. All rows, filters, texts and the CSV come from the
/// pure classes in <c>Analysis/Insight</c> (unit-tested); this class only forwards them to the view and raises change
/// notifications. It never reads trace data itself.</summary>
public sealed class DiagnosticInsightViewModel : ObservableObject
{
    public const int EventsSection = 0;
    public const int DtcSection = 1;
    public const int IdentitySection = 2;
    public const int FlashSection = 3;
    public const int ConformanceSection = 4;

    private readonly Action<string> _status;
    private readonly VehicleEventList _eventList = new();

    private DiagnosticInsightReport _report = DiagnosticInsightReport.Empty;
    private IReadOnlyList<DidCatalog> _catalogs = [];
    private int _sectionIndex;
    private int _flashSubIndex;
    private int _specVersion;

    // Events
    private int _eventCategoryIndex;
    private int _eventSeverityIndex;
    private string _eventSearchText = "";
    private bool _eventFreezeFramesOnly;
    private VehicleEventRow? _selectedEvent;

    // DTC stories
    private IReadOnlyList<DtcStoryRow> _dtcStories = [];
    private DtcStoryRow? _selectedDtcStory;

    // Identity
    private bool _maskIdentity;
    private IReadOnlyList<EcuIdentityCard> _identityCards = [];

    // Flash, security, state
    private IReadOnlyList<TransferSessionRow> _transfers = [];
    private TransferSessionRow? _selectedTransfer;
    private IReadOnlyList<InsightFindingRow> _transferFindings = [];
    private IReadOnlyList<SecurityAttemptRow> _securityAttempts = [];
    private IReadOnlyList<InsightFindingRow> _securityFindings = [];
    private IReadOnlyList<StateLaneRow> _stateLanes = [];

    // Conformance
    private IReadOnlyList<ConformanceRow> _specRows = [];
    private IReadOnlyList<ConformanceRow> _allConformance = [];
    private ICollectionView _visibleConformance = CollectionViewSource.GetDefaultView(Array.Empty<ConformanceRow>());
    private IReadOnlyList<string> _catalogChoices = ["No catalog loaded"];
    private int _catalogIndex;
    private int _conformanceSeverityIndex;
    private int _conformanceSourceIndex;
    private string _conformanceSearchText = "";
    private ConformanceRow? _selectedConformance;
    private int _visibleConformanceCount;

    private RelayCommand? _openEventFrameCommand;
    private RelayCommand? _openDtcFrameCommand;
    private RelayCommand? _openTransferFrameCommand;
    private RelayCommand? _openConformanceFrameCommand;
    private RelayCommand? _exportConformanceCsvCommand;
    private RelayCommand? _exportConformanceXlsxCommand;
    private RelayCommand? _openSettingsCommand;
    private RelayCommand<string>? _selectSectionCommand;
    private RelayCommand<string>? _selectFlashSubCommand;

    public DiagnosticInsightViewModel(Action<string> reportStatus)
    {
        _status = reportStatus;
        RebuildConformance();
    }

    /// <summary>A 0-based frame index of the analysed trace should be opened in the Trace view.</summary>
    public event EventHandler<int>? FrameRequested;

    /// <summary>"What changed around this DTC": the window searches the decoded signals.</summary>
    public event EventHandler<DtcStoryRow>? SignalsAroundRequested;

    /// <summary>The event settings dialog was requested (the window owns the dialog).</summary>
    public event EventHandler? SettingsRequested;

    /// <summary>An event without a frame (for example a bookmark) asks to move the shared time cursor.</summary>
    public event EventHandler<long>? TimeRequested;

    public static IReadOnlyList<string> SectionNames { get; } =
        ["Events", "DTC stories", "ECU identity", "Flash, security and state", "Conformance"];

    public IReadOnlyList<string> EventCategoryChoices => VehicleEventList.CategoryChoices;
    public IReadOnlyList<string> EventSeverityChoices => VehicleEventList.SeverityChoices;
    public IReadOnlyList<string> ConformanceSeverityChoices => ConformanceRows.SeverityChoices;
    public IReadOnlyList<string> ConformanceSourceChoices { get; } = ["All sources", "UDS rules", "ISO-TP rules", "Specification"];
    public string NoSecretsText => SecurityAttemptRow.NoSecretsText;

    public int SectionIndex
    {
        get => _sectionIndex;
        set
        {
            if (SetProperty(ref _sectionIndex, Math.Clamp(value, 0, SectionNames.Count - 1)))
                OnPropertyChanged(nameof(ActiveSectionName));
        }
    }

    public string ActiveSectionName => SectionNames[_sectionIndex];

    /// <summary>0 = flash transfers, 1 = SecurityAccess, 2 = ECU state lanes, 3 = Authentication and ResponseOnEvent.</summary>
    public int FlashSubIndex
    {
        get => _flashSubIndex;
        set => SetProperty(ref _flashSubIndex, Math.Clamp(value, 0, 3));
    }

    public RelayCommand<string> SelectFlashSubCommand => _selectFlashSubCommand ??= new RelayCommand<string>(parameter =>
    {
        if (int.TryParse(parameter, out var index)) FlashSubIndex = index;
    });

    public RelayCommand<string> SelectSectionCommand => _selectSectionCommand ??= new RelayCommand<string>(parameter =>
    {
        if (int.TryParse(parameter, out var index)) SectionIndex = index;
    });

    // ------------------------------------------------------------------------------------ publishing a report

    /// <summary>Publishes a finished analysis. <paramref name="specRows"/> are the specification findings for all loaded
    /// <paramref name="catalogs"/>; the catalog selector narrows them later.</summary>
    public void SetReport(DiagnosticInsightReport report, IReadOnlyList<DidCatalog> catalogs, IReadOnlyList<ConformanceRow> specRows)
    {
        _report = report;
        _catalogs = catalogs;
        _specRows = specRows;
        Interlocked.Increment(ref _specVersion);

        _eventList.SetEvents(report.Events, report.Catalog);
        _eventList.SetFilter(_eventCategoryIndex, _eventSeverityIndex, _eventSearchText, _eventFreezeFramesOnly);
        _selectedEvent = null;
        RaiseEvents();

        _dtcStories = DtcStoryRow.Build(report.DtcStories, report.DriveCycles, report.Catalog);
        OnPropertyChanged(nameof(DtcStories));
        // After the rows: replacing them clears the grid's selection, which writes null back here.
        _selectedDtcStory = _dtcStories.FirstOrDefault();
        _signalsAroundDtcCommand?.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(SelectedDtcStory));
        // The first story is selected here, not by the grid: its detail and buttons have to be told.
        OnPropertyChanged(nameof(SelectedDtcStoryDetail));
        _openDtcFrameCommand?.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(DtcSummaryText));
        OnPropertyChanged(nameof(HasNoDtcStories));

        RebuildIdentity();

        _transfers = TransferSessionRow.Build(report.Transfers);
        _transferFindings = InsightFindingRow.FromTransfer(report.Transfers);
        _securityAttempts = SecurityAttemptRow.Build(report.Security, report.Catalog);
        _securityFindings = InsightFindingRow.FromSecurity(report.Security);
        _stateLanes = StateLaneRow.Build(report.StateSegments, report.TraceEndNanoseconds, report.Catalog);
        _authRows = AuthenticationRowView.Build(report.Authentication);
        _authFindings = AuthenticationRowView.Findings(report.Authentication);
        _roeSetups = RoeSetupRow.Build(report.ResponseOnEvent);
        _roeEvents = RoeEventRow.Build(report.ResponseOnEvent);
        foreach (var name in new[]
                 {
                     nameof(AuthenticationRows), nameof(AuthenticationFindings), nameof(RoeSetups), nameof(RoeEvents), nameof(AuthSummaryText),
                     nameof(RoeSummaryText), nameof(FileOperationsText), nameof(HasFileOperations), nameof(HasNoAuthentication),
                     nameof(TransferSessions), nameof(SelectedTransfer), nameof(TransferFindings), nameof(SecurityAttempts),
                     nameof(SecurityFindings), nameof(StateLanes), nameof(TransferSummaryText), nameof(SecuritySummaryText),
                     nameof(StateSummaryText), nameof(HasNoTransfers), nameof(HasNoSecurityAttempts), nameof(HasNoStateLanes)
                 })
            OnPropertyChanged(name);

        // After the rows are listed, for the same reason as the DTC stories above.
        _selectedTransfer = _transfers.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedTransfer));
        OnPropertyChanged(nameof(SelectedTransferDetail));
        _openTransferFrameCommand?.RaiseCanExecuteChanged();

        _catalogChoices = ConformanceRows.CatalogChoices(catalogs);
        RaiseChoices(ref _catalogIndex, 0, nameof(CatalogChoices), nameof(SelectedCatalogIndex));
        OnPropertyChanged(nameof(CanChooseCatalog));
        RebuildConformance();
    }

    /// <summary>Forgets everything (trace closed).</summary>
    public void Clear() => SetReport(DiagnosticInsightReport.Empty, [], []);

    /// <summary>The analysis report and the specification findings currently shown (for the HTML / PDF report writers).</summary>
    public DiagnosticInsightReport CurrentReport => _report;
    public IReadOnlyList<ConformanceRow> CurrentSpecFindings => _specRows;
    public IReadOnlyList<DidCatalog> CurrentCatalogs => _catalogs;

    // ------------------------------------------------------------------------------------ events

    public IReadOnlyList<VehicleEventRow> VisibleEvents => _eventList.Visible;
    public int TotalEventCount => _eventList.All.Count;
    public string EventsSummaryText => _eventList.SummaryText;
    public bool HasNoEvents => _eventList.All.Count == 0;

    public int EventCategoryIndex
    {
        get => _eventCategoryIndex;
        set { if (SetProperty(ref _eventCategoryIndex, value)) RefilterEvents(); }
    }

    public int EventSeverityIndex
    {
        get => _eventSeverityIndex;
        set { if (SetProperty(ref _eventSeverityIndex, value)) RefilterEvents(); }
    }

    public string EventSearchText
    {
        get => _eventSearchText;
        set { if (SetProperty(ref _eventSearchText, value ?? "")) RefilterEvents(); }
    }

    public bool EventFreezeFramesOnly
    {
        get => _eventFreezeFramesOnly;
        set { if (SetProperty(ref _eventFreezeFramesOnly, value)) RefilterEvents(); }
    }

    public VehicleEventRow? SelectedEvent
    {
        get => _selectedEvent;
        set { if (SetProperty(ref _selectedEvent, value)) { OnPropertyChanged(nameof(SelectedEventDetail)); _openEventFrameCommand?.RaiseCanExecuteChanged(); } }
    }

    public string SelectedEventDetail => _selectedEvent?.DetailText ?? "Select an event to see its details. Double-click it to open the frame in the Trace.";

    private void RefilterEvents()
    {
        var previous = _selectedEvent?.Index;
        _eventList.SetFilter(_eventCategoryIndex, _eventSeverityIndex, _eventSearchText, _eventFreezeFramesOnly);
        OnPropertyChanged(nameof(VisibleEvents));
        OnPropertyChanged(nameof(EventsSummaryText));
        SelectedEvent = previous is { } index ? _eventList.VisibleRowAt(index) : null;
    }

    private void RaiseEvents()
    {
        OnPropertyChanged(nameof(VisibleEvents));
        OnPropertyChanged(nameof(TotalEventCount));
        OnPropertyChanged(nameof(EventsSummaryText));
        OnPropertyChanged(nameof(HasNoEvents));
        SelectedEvent = null;
    }

    public RelayCommand OpenEventFrameCommand => _openEventFrameCommand ??= new RelayCommand(
        () => OpenEvent(_selectedEvent), () => _selectedEvent is not null);

    /// <summary>Double-click or "Open frame" on an event: the first frame of its evidence, or the time when it has none.</summary>
    public void OpenEvent(VehicleEventRow? row)
    {
        if (row is null) return;
        if (row.FirstFrameIndex >= 0) FrameRequested?.Invoke(this, row.FirstFrameIndex);
        else
        {
            TimeRequested?.Invoke(this, row.Event.TimestampNanoseconds);
            _status($"The event has no frame; the time cursor moved to {row.TimeText} s.");
        }
    }

    /// <summary>A mark of the plot strip was activated: select the same event in the timeline. A filter that hides it is reset.</summary>
    public bool SelectEventForPlotMark(PlotEvent mark)
    {
        var index = VehicleEventList.IndexOfMark(_report.Events, mark.TimestampNanoseconds, mark.FrameIndex, mark.Label);
        if (index < 0) return false;
        var row = _eventList.VisibleRowAt(index);
        if (row is null)
        {
            _eventCategoryIndex = 0;
            _eventSeverityIndex = 0;
            _eventSearchText = "";
            _eventFreezeFramesOnly = false;
            OnPropertyChanged(nameof(EventFreezeFramesOnly));
            OnPropertyChanged(nameof(EventCategoryIndex));
            OnPropertyChanged(nameof(EventSeverityIndex));
            OnPropertyChanged(nameof(EventSearchText));
            _eventList.SetFilter(0, 0, "");
            OnPropertyChanged(nameof(VisibleEvents));
            OnPropertyChanged(nameof(EventsSummaryText));
            row = _eventList.VisibleRowAt(index);
        }
        SelectedEvent = row;
        return row is not null;
    }

    // ------------------------------------------------------------------------------------ DTC stories

    public IReadOnlyList<DtcStoryRow> DtcStories => _dtcStories;
    public int DtcStoryCount => _dtcStories.Count;
    public bool HasNoDtcStories => _dtcStories.Count == 0;
    public string DtcSummaryText => DtcStoryRow.SummaryText(_dtcStories);

    public DtcStoryRow? SelectedDtcStory
    {
        get => _selectedDtcStory;
        set { if (SetProperty(ref _selectedDtcStory, value)) { OnPropertyChanged(nameof(SelectedDtcStoryDetail)); _openDtcFrameCommand?.RaiseCanExecuteChanged(); _signalsAroundDtcCommand?.RaiseCanExecuteChanged(); } }
    }

    public string SelectedDtcStoryDetail => _selectedDtcStory?.DetailText ?? "Select a DTC to follow its lifecycle step by step.";

    private RelayCommand? _signalsAroundDtcCommand;
    public RelayCommand SignalsAroundDtcCommand => _signalsAroundDtcCommand ??= new RelayCommand(
        () => { if (_selectedDtcStory is { } row) SignalsAroundRequested?.Invoke(this, row); },
        () => _selectedDtcStory is { FirstFrameIndex: >= 0 });

    public RelayCommand OpenDtcFrameCommand => _openDtcFrameCommand ??= new RelayCommand(
        () => RequestFrame(_selectedDtcStory?.FirstFrameIndex ?? -1), () => _selectedDtcStory is { FirstFrameIndex: >= 0 });

    // ------------------------------------------------------------------------------------ identity

    public IReadOnlyList<EcuIdentityCard> IdentityCards => _identityCards;
    public bool HasNoIdentity => _identityCards.Count == 0;
    public string IdentitySummaryText => EcuIdentityCard.SummaryText(_identityCards);

    /// <summary>Masks the VIN and serial numbers on the cards (useful before taking a screenshot).</summary>
    public bool MaskIdentity
    {
        get => _maskIdentity;
        set { if (SetProperty(ref _maskIdentity, value)) { RebuildIdentity(); MaskIdentityChanged?.Invoke(this, EventArgs.Empty); } }
    }

    /// <summary>Raised after the redaction setting changed (identity cards already rebuilt).</summary>
    public event EventHandler? MaskIdentityChanged;

    private void RebuildIdentity()
    {
        _identityCards = EcuIdentityCard.Build(_report.Identities, _maskIdentity, _report.Catalog);
        OnPropertyChanged(nameof(IdentityCards));
        OnPropertyChanged(nameof(HasNoIdentity));
        OnPropertyChanged(nameof(IdentitySummaryText));
    }

    // ------------------------------------------------------------------------------------ flash, security, state

    public IReadOnlyList<TransferSessionRow> TransferSessions => _transfers;
    public IReadOnlyList<InsightFindingRow> TransferFindings => _transferFindings;
    public bool HasNoTransfers => _transfers.Count == 0;
    public string TransferSummaryText => TransferSessionRow.SummaryText(_transfers) + (HasFileOperations ? " \u00B7 " + FileOperationsText : "");
    public IReadOnlyList<SecurityAttemptRow> SecurityAttempts => _securityAttempts;
    public IReadOnlyList<InsightFindingRow> SecurityFindings => _securityFindings;
    public bool HasNoSecurityAttempts => _securityAttempts.Count == 0;
    public string SecuritySummaryText => SecurityAttemptRow.SummaryText(_report.Security);
    private IReadOnlyList<AuthenticationRowView> _authRows = [];
    private IReadOnlyList<InsightFindingRow> _authFindings = [];
    private IReadOnlyList<RoeSetupRow> _roeSetups = [];
    public IReadOnlyList<AuthenticationRowView> AuthenticationRows => _authRows;
    public IReadOnlyList<InsightFindingRow> AuthenticationFindings => _authFindings;
    private IReadOnlyList<RoeEventRow> _roeEvents = [];
    public IReadOnlyList<RoeSetupRow> RoeSetups => _roeSetups;
    public IReadOnlyList<RoeEventRow> RoeEvents => _roeEvents;
    public bool HasNoAuthentication => _authRows.Count == 0;
    public string AuthSummaryText => AuthenticationRowView.SummaryText(_report.Authentication);
    public string RoeSummaryText => RoeSetupRow.SummaryText(_report.ResponseOnEvent);
    public bool HasFileOperations => TransferSessionRow.FileOperationLines(_report.Transfers).Count > 0;
    public string FileOperationsText => HasFileOperations
        ? "File operations (0x38): " + string.Join(" | ", TransferSessionRow.FileOperationLines(_report.Transfers))
        : "";
    public IReadOnlyList<StateLaneRow> StateLanes => _stateLanes;
    public bool HasNoStateLanes => _stateLanes.Count == 0;
    public string StateSummaryText => StateLaneRow.SummaryText(_stateLanes);

    public TransferSessionRow? SelectedTransfer
    {
        get => _selectedTransfer;
        set { if (SetProperty(ref _selectedTransfer, value)) { OnPropertyChanged(nameof(SelectedTransferDetail)); _openTransferFrameCommand?.RaiseCanExecuteChanged(); } }
    }

    public string SelectedTransferDetail => _selectedTransfer?.DetailText ?? "Select a transfer session to see its steps.";

    public RelayCommand OpenTransferFrameCommand => _openTransferFrameCommand ??= new RelayCommand(
        () => RequestFrame(_selectedTransfer?.FirstFrameIndex ?? -1), () => _selectedTransfer is { FirstFrameIndex: >= 0 });

    /// <summary>Opens the first frame of a row of any of the lists above (the grids pass their selected item).</summary>
    public void OpenFirstFrame(int frameIndex) => RequestFrame(frameIndex);

    // ------------------------------------------------------------------------------------ conformance

    public ICollectionView VisibleConformance => _visibleConformance;
    public bool HasNoConformance => _allConformance.Count == 0;
    public IReadOnlyList<string> CatalogChoices => _catalogChoices;
    public bool CanChooseCatalog => _catalogs.Count > 0;
    public int ConformanceFindingCount => _allConformance.Count;
    public string ConformanceSummaryText => ConformanceRows.SummaryText(_allConformance, _visibleConformanceCount);

    public string CatalogHintText => _catalogs.Count == 0
        ? "No CDD or ODX catalog is loaded, so only UDS and ISO-TP rules are checked. Load a catalog in DID \u2194 CAN Mapping to compare the trace with a specification."
        : "Specification findings use the catalog chosen here. UDS and ISO-TP rules do not depend on it.";

    public int SelectedCatalogIndex
    {
        get => _catalogIndex;
        set
        {
            var clamped = Math.Clamp(value, 0, Math.Max(0, _catalogChoices.Count - 1));
            if (SetProperty(ref _catalogIndex, clamped)) _ = RecomputeSpecAsync();
        }
    }

    public int ConformanceSeverityIndex
    {
        get => _conformanceSeverityIndex;
        set { if (SetProperty(ref _conformanceSeverityIndex, value)) RebuildConformance(); }
    }

    public int ConformanceSourceIndex
    {
        get => _conformanceSourceIndex;
        set { if (SetProperty(ref _conformanceSourceIndex, value)) RebuildConformance(); }
    }

    public string ConformanceSearchText
    {
        get => _conformanceSearchText;
        set { if (SetProperty(ref _conformanceSearchText, value ?? "")) RebuildConformance(); }
    }

    public ConformanceRow? SelectedConformance
    {
        get => _selectedConformance;
        set
        {
            if (!SetProperty(ref _selectedConformance, value)) return;
            OnPropertyChanged(nameof(SelectedConformanceDetail));
            _openConformanceFrameCommand?.RaiseCanExecuteChanged();
        }
    }

    public string SelectedConformanceDetail => _selectedConformance?.DetailText ??
        "Select a finding to see what was observed, the first frames that prove it and what it does not prove.";

    public RelayCommand OpenConformanceFrameCommand => _openConformanceFrameCommand ??= new RelayCommand(
        () => RequestFrame(_selectedConformance?.FirstFrameIndex ?? -1), () => _selectedConformance is { FirstFrameIndex: >= 0 });

    private static ConformanceSource? SourceAt(int index) => index switch
    {
        1 => ConformanceSource.Uds,
        2 => ConformanceSource.IsoTp,
        3 => ConformanceSource.Spec,
        _ => null
    };

    private IReadOnlyList<ConformanceRow> CurrentSpecRows() => _specRows;

    private void RebuildConformance()
    {
        _allConformance = [.. _report.StructuralConformance, .. CurrentSpecRows()];
        var shown = ConformanceRows.Apply(_allConformance, _conformanceSeverityIndex, SourceAt(_conformanceSourceIndex), _conformanceSearchText);
        _visibleConformanceCount = shown.Count;
        var view = new ListCollectionView(shown.ToList());
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ConformanceRow.RuleGroup)));
        _visibleConformance = view;
        var previous = _selectedConformance;
        OnPropertyChanged(nameof(VisibleConformance));
        OnPropertyChanged(nameof(HasNoConformance));
        OnPropertyChanged(nameof(ConformanceFindingCount));
        OnPropertyChanged(nameof(ConformanceSummaryText));
        OnPropertyChanged(nameof(CatalogHintText));
        SelectedConformance = previous is not null && shown.Contains(previous) ? previous : shown.FirstOrDefault();
    }

    /// <summary>The catalog selector changed: re-check the trace against the chosen catalog(s) off the UI thread.</summary>
    private async Task RecomputeSpecAsync()
    {
        var version = Interlocked.Increment(ref _specVersion);
        var transactions = _report.Transactions;
        var selected = ConformanceRows.CatalogsFor(_catalogs, _catalogIndex);
        IReadOnlyList<ConformanceRow> rows;
        try
        {
            var context = _report.Catalog;
            rows = await Task.Run(() => DiagnosticInsightBuilder.SpecRows(transactions, selected, default, context));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _status("Specification check failed: " + exception.Message);
            return;
        }
        if (version != Volatile.Read(ref _specVersion)) return; // a newer choice or analysis superseded this one
        _specRows = rows;
        RebuildConformance();
    }

    public RelayCommand ExportConformanceCsvCommand => _exportConformanceCsvCommand ??= new RelayCommand(ExportConformanceCsv);

    /// <summary>Writes every finding of the report (not only the filtered ones) to a CSV file chosen in the save dialog.</summary>
    public void ExportConformanceCsv()
    {
        var dialog = new SeamSaveFileDialog
        {
            Title = UiText.Message("Export conformance report"),
            Filter = "CSV file (*.csv)|*.csv",
            DefaultExt = ".csv",
            AddExtension = true,
            FileName = "conformance-report.csv"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, ConformanceRows.ToCsv(ConformanceRows.Apply(_allConformance, 0)), new UTF8Encoding(true));
            _status($"Conformance report written: {Path.GetFileName(dialog.FileName)} ({_allConformance.Count:N0} finding(s)).");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _status("The conformance report could not be written: " + exception.Message);
        }
    }

    /// <summary>Supplies the name of the open trace for the workbook overview (set by the owner of this view model).</summary>
    public Func<string?>? TraceNameProvider { get; set; }

    public RelayCommand ExportConformanceXlsxCommand => _exportConformanceXlsxCommand ??= new RelayCommand(ExportConformanceXlsx);

    /// <summary>Writes the findings currently shown (after the severity, source and search filters) to an XLSX workbook
    /// with Summary, Findings and Rules sheets. Identity masking applies to the free text when it is switched on.</summary>
    public void ExportConformanceXlsx()
    {
        var dialog = new SeamSaveFileDialog
        {
            Title = UiText.Message("Export conformance workbook"),
            Filter = "Excel workbook (*.xlsx)|*.xlsx",
            DefaultExt = ".xlsx",
            AddExtension = true,
            FileName = "conformance-report.xlsx"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var rows = ConformanceRows.Apply(_allConformance, _conformanceSeverityIndex,
                SourceAt(_conformanceSourceIndex), _conformanceSearchText);
            var options = new RbgCanInsight.Analysis.Reports.ConformanceWorkbookOptions
            {
                Redactor = _maskIdentity ? new RbgCanInsight.Analysis.Reports.DefaultRedactor(6) : null,
                TraceName = TraceNameProvider?.Invoke()
            };
            RbgCanInsight.Analysis.Reports.ConformanceWorkbookExport.Write(dialog.FileName, rows, _catalogs, options);
            _status($"Conformance workbook written: {Path.GetFileName(dialog.FileName)} ({rows.Count:N0} finding(s)).");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _status("The conformance workbook could not be written: " + exception.Message);
        }
    }

    // ------------------------------------------------------------------------------------ shared

    public RelayCommand OpenSettingsCommand => _openSettingsCommand ??= new RelayCommand(
        () => SettingsRequested?.Invoke(this, EventArgs.Empty));

    private void RequestFrame(int frameIndex)
    {
        if (frameIndex >= 0) FrameRequested?.Invoke(this, frameIndex);
    }
}
