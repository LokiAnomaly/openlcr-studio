using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using OpenLcrGui.PcMode;

namespace OpenLcrGui;

/// <summary>Settings, diagnostics and calibration of the connected tester.</summary>
public partial class DevicePage
{
    private const int TesterTab = 2;
    private DeviceSettings? _saved; // as last reported by the tester

    private bool _unsaved; // the tester uses them but could not write them

    private DeviceSettings Edited =>
        new(BuzzerBox.IsChecked == true, AutoOffList.SelectedIndex, ContinuityList.SelectedIndex);

    private void UpdateTesterControls()
    {
        var editable = !_busy && _saved != null && _info?.CanWriteSettings == true;
        BuzzerBox.IsEnabled = AutoOffList.IsEnabled = ContinuityList.IsEnabled = editable;
        ApplyButton.IsEnabled = editable && (_unsaved || Edited != _saved);
        ReloadButton.IsEnabled = !_busy && _link != null;
    }

    private void ForgetTester()
    {
        _saved = null;
        _unsaved = false;
        BuzzerBox.IsChecked = false;
        AutoOffList.SelectedIndex = ContinuityList.SelectedIndex = -1;
        DiagnosticRows.ItemsSource = CalibrationRows.ItemsSource = null;
        SettingsStatus.Text = "";
    }

    private void ShowSettings(DeviceSettings settings)
    {
        _saved = null; // no "unsaved change" while the controls are being filled
        BuzzerBox.IsChecked = settings.Buzzer;
        AutoOffList.SelectedIndex = settings.AutoOff;
        ContinuityList.SelectedIndex = settings.Continuity;
        _saved = settings;
        UpdateTesterControls();
    }

    private void OnSettingEdited(object? sender, RoutedEventArgs e)
    {
        if (_saved == null) return;
        SettingsStatus.Text = Edited == _saved ? "" : "Not applied yet.";
        UpdateTesterControls();
    }

    private async void OnReloadTester(object? sender, RoutedEventArgs e) => await LoadTesterAsync();

    private async Task LoadTesterAsync()
    {
        if (_busy || _link is not { } link || _info is not { } info) return;
        var result = await RequestAsync(() => Tuple.Create(
            info.CanReadSettings ? link.ReadSettings() : null,
            info.HasDiagnostics ? link.ReadDiagnostics() : null,
            info.CanReadCalibration ? link.ReadCalibration() : null));
        if (result is null) return;
        var (settings, diagnostics, calibration) = result;
        _unsaved = false;
        if (settings != null) ShowSettings(settings);
        DiagnosticRows.ItemsSource = diagnostics;
        CalibrationRows.ItemsSource = calibration;
        SettingsStatus.Text = "";
    }

    private async void OnApplySettings(object? sender, RoutedEventArgs e)
    {
        if (_busy || _link is not { } link || _saved == null) return;
        ClearNotice?.Invoke();
        var wanted = Edited;
        SettingsStatus.Text = "Applying…";
        var result = await RequestAsync(() => Tuple.Create(link.WriteSettings(wanted)));
        if (result is null) return;
        var (stored, settings) = result.Item1;
        _unsaved = !stored;
        ShowSettings(settings);
        if (stored)
        {
            SettingsStatus.Text = "Saved on the tester.";
            return;
        }
        SettingsStatus.Text = "In use until power-off, but not saved.";
        Notify?.Invoke(Severity.Caution, "Not saved on the tester",
            "The tester could not write to its flash. An uncalibrated tester cannot save settings: "
            + "calibrate it, then apply again.");
    }
}
