using RbgCanInsight.App.Localization;
using System.Windows;
using System.Windows.Controls;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.App.ViewModels;

namespace RbgCanInsight.App;

/// <summary>
/// Edits the VehicleEventSettings (bus errors, NM, power state, signal level rules). The fields are plain
/// strings validated live by <see cref="VehicleEventSettingsForm"/>; Apply re-runs the event pipeline.
/// </summary>
public partial class VehicleEventSettingsWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly VehicleEventSettingsForm _form;

    public VehicleEventSettingsWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        _form = VehicleEventSettingsForm.From(viewModel.VehicleEventSettings);
        InitializeComponent();
        NmFlavor.ItemsSource = VehicleEventSettingsForm.NmFlavorChoices;
        DataContext = _form;
        RulesGrid.ItemsSource = _form.LevelRules;
        E2eGrid.ItemsSource = _form.E2eConfigs;
        GatewayGrid.ItemsSource = _form.GatewayRoutes;
        PreservedText.Text = UiText.Message(_form.PreservedRuleCount > 0
            ? $"{_form.PreservedRuleCount} other signal rule(s) from the project are kept unchanged."
            : "");
        PreservedText.Visibility = _form.PreservedRuleCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        J1939UdsPgnsBox.Text = RbgCanInsight.Analysis.J1939UdsPgnList.Format(viewModel.J1939UdsPgns);
        Loaded += (_, _) => Revalidate();
    }

    private IReadOnlyList<RbgCanInsight.Analysis.J1939UdsCandidate> _j1939Candidates = [];

    private async void OnDetectJ1939Uds(object sender, RoutedEventArgs e)
    {
        var frames = _viewModel.Frames;
        if (frames.Count == 0)
        {
            J1939UdsStatus.Text = UiText.Message("Open a trace first: candidates are detected from the loaded frames.");
            return;
        }
        DetectJ1939UdsButton.IsEnabled = false;
        J1939UdsStatus.Text = UiText.Message("Looking for J1939 transport sessions that look like UDS…");
        try
        {
            var configured = RbgCanInsight.Analysis.J1939UdsPgnList.Parse(J1939UdsPgnsBox.Text).Pgns;
            var recognition = await Task.Run(() =>
                RbgCanInsight.Analysis.J1939UdsRecognizer.Analyze(frames, configured));
            _j1939Candidates = recognition.Candidates;
            UseJ1939UdsButton.IsEnabled = _j1939Candidates.Any(c => !c.FromOverride &&
                c.Certainty == RbgCanInsight.Analysis.J1939UdsCertainty.Probable);
            J1939UdsStatus.Text = _j1939Candidates.Count == 0
                ? "No J1939 transport session with a UDS request/response shape was found."
                : string.Join(Environment.NewLine, _j1939Candidates.Select(c =>
                    $"0x{c.Pgn:X5}: {c.Certainty}, {c.PairCount} pair(s). {c.Reason}"));
        }
        catch (Exception ex)
        {
            J1939UdsStatus.Text = UiText.Message("Detection failed: " + ex.Message);
        }
        finally
        {
            DetectJ1939UdsButton.IsEnabled = true;
        }
    }

    private void OnUseProbableJ1939Uds(object sender, RoutedEventArgs e)
    {
        var current = RbgCanInsight.Analysis.J1939UdsPgnList.Parse(J1939UdsPgnsBox.Text).Pgns;
        var probable = _j1939Candidates
            .Where(c => c.Certainty == RbgCanInsight.Analysis.J1939UdsCertainty.Probable).Select(c => c.Pgn);
        J1939UdsPgnsBox.Text = RbgCanInsight.Analysis.J1939UdsPgnList.Format(current.Concat(probable));
    }

    private void OnFieldChanged(object sender, RoutedEventArgs e) => Revalidate();

    private void OnRuleEdited(object? sender, DataGridCellEditEndingEventArgs e) =>
        Dispatcher.BeginInvoke(new Action(Revalidate), System.Windows.Threading.DispatcherPriority.Background);

    private void OnAddRule(object sender, RoutedEventArgs e)
    {
        _form.LevelRules.Add(new LevelRuleForm { Name = $"Rule {_form.LevelRules.Count + 1}" });
        RulesGrid.Items.Refresh();
        Revalidate();
    }

    private void OnRemoveRule(object sender, RoutedEventArgs e)
    {
        if (RulesGrid.SelectedItem is LevelRuleForm rule)
        {
            _form.LevelRules.Remove(rule);
            RulesGrid.Items.Refresh();
            Revalidate();
        }
    }

    private void OnAddE2e(object sender, RoutedEventArgs e)
    {
        var row = new E2eConfigForm();
        row.ApplyDefaultLayout();
        _form.E2eConfigs.Add(row);
        E2eGrid.Items.Refresh();
        Revalidate();
    }

    private void OnRemoveE2e(object sender, RoutedEventArgs e)
    {
        if (E2eGrid.SelectedItem is E2eConfigForm row)
        {
            _form.E2eConfigs.Remove(row);
            E2eGrid.Items.Refresh();
            Revalidate();
        }
    }

    /// <summary>A user-chosen profile resets the layout fields to that profile's default (header byte for 4 / 6 / 7).</summary>
    private void OnE2eProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.RemovedItems.Count > 0 && (sender as FrameworkElement)?.DataContext is E2eConfigForm row)
        {
            row.ApplyDefaultLayout();
            Dispatcher.BeginInvoke(new Action(() => { E2eGrid.Items.Refresh(); Revalidate(); }),
                System.Windows.Threading.DispatcherPriority.Background);
        }
        else Revalidate();
    }

    private void OnAddRoute(object sender, RoutedEventArgs e)
    {
        _form.GatewayRoutes.Add(new GatewayRouteForm());
        GatewayGrid.Items.Refresh();
        Revalidate();
    }

    private void OnRemoveRoute(object sender, RoutedEventArgs e)
    {
        if (GatewayGrid.SelectedItem is GatewayRouteForm row)
        {
            _form.GatewayRoutes.Remove(row);
            GatewayGrid.Items.Refresh();
            Revalidate();
        }
    }

    private async void OnSuggestRoutes(object sender, RoutedEventArgs e)
    {
        var frames = _viewModel.Frames;
        if (frames.Count == 0)
        {
            SuggestStatus.Text = UiText.Message("Open a trace first: routes are suggested from the loaded frames.");
            return;
        }
        SuggestRoutesButton.IsEnabled = false;
        SuggestStatus.Text = UiText.Message("Looking for streams that reappear on another channel…");
        try
        {
            var suggestions = await Task.Run(() => RbgCanInsight.Analysis.Gateway.GatewayLatencyAnalyzer.SuggestRoutes(frames));
            var added = _form.AddSuggestedRoutes(suggestions);
            GatewayGrid.Items.Refresh();
            SuggestStatus.Text = UiText.Message(suggestions.Count == 0
                ? "No stream with an identical payload sequence on another channel was found."
                : $"{added} route(s) added from {suggestions.Count} suggestion(s); they are inferred from identical payloads, not confirmed.");
            Revalidate();
        }
        catch (Exception ex)
        {
            SuggestStatus.Text = UiText.Message("Route suggestion failed: " + ex.Message);
        }
        finally
        {
            SuggestRoutesButton.IsEnabled = true;
        }
    }

    private void Revalidate()
    {
        NmFields.IsEnabled = _form.NmEnabled;
        CycleFields.IsEnabled = _form.CycleEnabled;
        var errors = _form.Validate().ToList();
        errors.AddRange(RbgCanInsight.Analysis.J1939UdsPgnList.Parse(J1939UdsPgnsBox.Text).Errors);
        ErrorsText.Text = UiText.Message(errors.Count == 0 ? "" : string.Join(Environment.NewLine, errors));
        ApplyButton.IsEnabled = errors.Count == 0;
    }

    private async void OnApply(object sender, RoutedEventArgs e)
    {
        RulesGrid.CommitEdit(DataGridEditingUnit.Row, true);
        E2eGrid.CommitEdit(DataGridEditingUnit.Row, true);
        GatewayGrid.CommitEdit(DataGridEditingUnit.Row, true);
        if (_form.Validate().Count > 0 || RbgCanInsight.Analysis.J1939UdsPgnList.Parse(J1939UdsPgnsBox.Text).Errors.Count > 0)
        {
            Revalidate();
            return;
        }
        var udsPgns = RbgCanInsight.Analysis.J1939UdsPgnList.Parse(J1939UdsPgnsBox.Text).Pgns;
        var settings = _form.ToSettings(_viewModel.VehicleEventSettings);
        DialogResult = true;
        Close();
        await _viewModel.ApplyVehicleEventSettingsAsync(settings);
        await _viewModel.ApplyJ1939UdsPgnsAsync(udsPgns);
    }
}
