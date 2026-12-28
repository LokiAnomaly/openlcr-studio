using System.IO;
using System.Windows;
using System.Windows.Controls;
using OpenLcrGui.PcMode;

namespace OpenLcrGui;

/// <summary>Live tools: the tester keeps measuring and the app polls it.</summary>
public partial class DevicePage
{
    private const int LiveTab = 1;
    private DeviceFunction? _tool; // running on the tester
    private bool _held;
    private int _threshold; // continuity threshold of the running tool, in ohms
    private bool _beeping;
    private CancellationTokenSource? _liveCancel;

    private DeviceFunction SelectedTool =>
        (DeviceFunction)((int)DeviceFunction.Continuity + Math.Max(ToolList.SelectedIndex, 0));

    private void UpdateToolControls()
    {
        var ready = !_busy && _info?.Supports(SelectedTool) == true;
        var running = !_busy && _tool != null;
        ToolList.IsEnabled = !_busy;
        StartButton.IsEnabled = ready;
        StopButton.IsEnabled = running;
        HoldButton.IsEnabled = running;
        HoldButton.Visibility = SelectedTool == DeviceFunction.Ir ? Visibility.Collapsed : Visibility.Visible;
        HoldText.Text = _held ? "Resu_me" : "_Hold";
        ClearIrButton.Visibility = SelectedTool == DeviceFunction.Ir ? Visibility.Visible : Visibility.Collapsed;
        ClearIrButton.IsEnabled = running;
        BeepBox.Visibility = SelectedTool == DeviceFunction.Continuity ? Visibility.Visible : Visibility.Collapsed;
        ToolHint.Text = SelectedTool switch
        {
            DeviceFunction.Potentiometer => "Put all three legs in the socket, in any order.",
            DeviceFunction.Dht => "Put the sensor in the socket; the tester works out the pinout. "
                + "A 4.7 to 10 kΩ pull-up on DATA is recommended.",
            DeviceFunction.Ir => "Point a remote control at the tester. "
                + "If nothing appears, set the tester's switch to IR.",
            DeviceFunction.OneWire => "Put a DS18B20 or similar sensor in the socket; the tester works out the pinout. "
                + "A 4.7 kΩ pull-up on DATA is recommended.",
            _ => "Only test parts and circuits that are unpowered, with capacitors discharged.",
        };
        if (_info?.Supports(SelectedTool) == false)
            ToolHint.Text = "The firmware on this tester does not offer this tool.";
    }

    private async void OnToolSelected(object sender, SelectionChangedEventArgs e)
    {
        if (LiveCard == null) return; // raised while XAML is still loading
        await StopToolAsync();
        LiveCard.Visibility = Visibility.Collapsed;
        Update();
    }

    private async void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        // Lists inside the tabs raise this event too.
        if (e.OriginalSource != Tabs) return;
        if (Tabs.SelectedIndex != LiveTab) await StopToolAsync();
        if (Tabs.SelectedIndex == TesterTab) await LoadTesterAsync();
    }

    private async void OnStartTool(object sender, RoutedEventArgs e)
    {
        if (_busy || _link is not { } link) return;
        ClearNotice?.Invoke();
        var tool = SelectedTool;
        _liveCancel?.Cancel();
        var threshold = 0;
        if (!await CommandAsync(() =>
        {
            if (tool == DeviceFunction.Continuity) threshold = link.ReadSettings().ThresholdOhms;
            link.Start(tool);
        })) return;
        _threshold = threshold;
        _tool = tool;
        _held = false;
        LiveCard.Visibility = Visibility.Collapsed;
        Update();
        _ = PollAsync(link, tool, (_liveCancel = new CancellationTokenSource()).Token);
    }

    private async void OnStopTool(object sender, RoutedEventArgs e) => await StopToolAsync();

    /// <summary>Stops the running live tool, if any, so the tester releases its pins.</summary>
    public async Task StopToolAsync()
    {
        if (_busy || _tool == null || _link is not { } link) return;
        _liveCancel?.Cancel();
        if (!await CommandAsync(link.Stop)) return;
        _tool = null;
        _held = false;
        LiveStatus.Text = "Stopped";
        Update();
    }

    /// <summary>Same, for closing the port or the window, where nothing can be awaited.</summary>
    private void StopToolNow()
    {
        if (_tool == null || _link == null) return;
        _liveCancel?.Cancel();
        try { _link.Stop(); } // waits for a poll in flight first
        catch (Exception e) when (e is TimeoutException or IOException) { } // the tester is gone already
        _tool = null;
    }

    private async void OnHoldTool(object sender, RoutedEventArgs e)
    {
        if (_busy || _link is not { } link || _tool == null) return;
        var hold = !_held;
        if (!await CommandAsync(() => link.Hold(hold))) return;
        _held = hold;
        Update();
    }

    private async void OnClearIr(object sender, RoutedEventArgs e)
    {
        if (_busy || _link is not { } link || _tool != DeviceFunction.Ir) return;
        await CommandAsync(link.ResetIr);
    }

    private async Task PollAsync(PcLink link, DeviceFunction tool, CancellationToken stop)
    {
        // IR frames are short events, so look for them often.
        var pause = tool switch { DeviceFunction.Ir => 60, DeviceFunction.Dht or DeviceFunction.OneWire => 500, DeviceFunction.Potentiometer => 300, _ => 100 };
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var reading = await Task.Run(() => tool == DeviceFunction.Ir
                    ? LiveReading.Ir(link.ReadIr(), link.ReadIrHistory())
                    : LiveReading.Parse(tool, link.ReadManual(tool), _threshold));
                if (stop.IsCancellationRequested) return;
                Show(reading);
                await Task.Delay(pause, stop);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is TimeoutException or IOException or ObjectDisposedException)
        {
            // A poll that was overtaken by Stop or Disconnect is expected to fail.
            if (!stop.IsCancellationRequested) Lost(e);
        }
    }

    private void Show(LiveReading reading)
    {
        LiveHeadline.Text = reading.Headline;
        if (LiveStatus.Text != reading.Status) LiveStatus.Text = reading.Status; // announced to screen readers
        LiveRows.ItemsSource = reading.Rows;
        PositionBar.Value = reading.Position ?? 0;
        PositionBar.Visibility = reading.Position is null ? Visibility.Collapsed : Visibility.Visible;
        LiveCard.Visibility = Visibility.Visible;
        if (reading.Connected && BeepBox.IsChecked == true) Beep();
    }

    // The tester stays silent in PC Mode, so the PC does the beeping.
    private async void Beep()
    {
        if (_beeping) return;
        _beeping = true;
        await Task.Run(() => Console.Beep(2000, 150));
        _beeping = false;
    }
}
