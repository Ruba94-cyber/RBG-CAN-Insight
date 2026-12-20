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
        PreservedText.Text = _form.PreservedRuleCount > 0
            ? $"{_form.PreservedRuleCount} other signal rule(s) from the project are kept unchanged."
            : "";
        PreservedText.Visibility = _form.PreservedRuleCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) => Revalidate();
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

    private void Revalidate()
    {
        NmFields.IsEnabled = _form.NmEnabled;
        var errors = _form.Validate();
        ErrorsText.Text = errors.Count == 0 ? "" : string.Join(Environment.NewLine, errors);
        ApplyButton.IsEnabled = errors.Count == 0;
    }

    private async void OnApply(object sender, RoutedEventArgs e)
    {
        RulesGrid.CommitEdit(DataGridEditingUnit.Row, true);
        if (_form.Validate().Count > 0)
        {
            Revalidate();
            return;
        }
        var settings = _form.ToSettings(_viewModel.VehicleEventSettings);
        DialogResult = true;
        Close();
        await _viewModel.ApplyVehicleEventSettingsAsync(settings);
    }
}
