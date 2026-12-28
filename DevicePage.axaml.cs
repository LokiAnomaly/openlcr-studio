using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using OpenLcrGui.PcMode;

namespace OpenLcrGui;

/// <summary>Controls a tester that is in Tools → PC Mode.</summary>
public partial class DevicePage : UserControl
{
    private sealed record Entry(DateTime Time, string Test, Measurement Result)
    {
        public string Summary => string.Join(", ", Result.Readings.Select(r => r.Value));
    }

    private readonly ObservableCollection<Entry> _history = [];
    private PcLink? _link;
    private DeviceInfo? _info;
    private bool _busy;

    public event Action<Severity, string, string>? Notify;
    public event Action? ClearNotice;

    public DevicePage()
    {
        InitializeComponent();
        History.ItemsSource = _history;
        AutoOffList.ItemsSource = DeviceSettings.AutoOffNames;
        ContinuityList.ItemsSource = DeviceSettings.ContinuityNames;
        Update();
    }

    /// <summary>True while connecting or waiting for a measurement or command.</summary>
    public bool IsBusy => _busy;

    public void RefreshPorts()
    {
        if (_busy || _link != null) return;
        var previous = (PortList.SelectedItem as SerialPortChoice)?.Name;
        IReadOnlyList<SerialPortChoice> ports;
        try { ports = SerialLine.FindBridgePorts(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            ports = [];
        }
        PortList.ItemsSource = ports;
        // Never guess between several adapters: the bridge cannot identify the tester.
        PortList.SelectedItem = ports.FirstOrDefault(p => p.Name == previous) ?? (ports.Count == 1 ? ports[0] : null);
        Status.Text = ports.Count == 0
            ? "No CH340/CH341 port found. Check the cable and the WCH CH341SER driver."
            : "Not connected.";
        Update();
    }

    /// <summary>Stops any live tool and closes the port. The tester stays in PC Mode.</summary>
    public void Disconnect()
    {
        if (_busy) return;
        StopToolNow();
        Close();
    }

    private void Close()
    {
        _liveCancel?.Cancel();
        _tool = null;
        _held = false;
        LiveCard.IsVisible = false; // never leave an old reading looking live
        ForgetTester();
        _link?.Dispose();
        _link = null;
        _info = null;
        Status.Text = "Not connected.";
        Update();
    }

    private void Update()
    {
        var connected = _link != null;
        ConnectText.Text = connected ? "Dis_connect" : "_Connect";
        ConnectButton.IsEnabled = !_busy && (connected || PortList.SelectedItem != null);
        PortList.IsEnabled = RefreshButton.IsEnabled = !_busy && !connected;
        EndButton.IsEnabled = !_busy && connected;
        ComponentButton.IsEnabled = !_busy && _info?.CanTestComponents == true;
        ZenerButton.IsEnabled = !_busy && _info?.CanTestZener == true;
        Progress.IsVisible = _busy && connected;
        HistoryCard.IsVisible = _history.Count > 0;
        UpdateToolControls();
        UpdateTesterControls();
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) => Update();

    private void OnRefresh(object? sender, RoutedEventArgs e) => RefreshPorts();

    private async void OnConnect(object? sender, RoutedEventArgs e)
    {
        ClearNotice?.Invoke();
        if (_link != null)
        {
            Disconnect();
            return;
        }
        if (PortList.SelectedItem is not SerialPortChoice port) return;

        _busy = true;
        Status.Text = "Connecting…";
        Update();
        PcLink? link = null;
        try
        {
            var (opened, info) = await Task.Run(() =>
            {
                var candidate = new PcLink(new SerialLine(port.Name));
                try { return (candidate, candidate.Connect()); }
                catch { candidate.Dispose(); throw; }
            });
            (link, _info) = (opened, info);
            Status.Text = $"Connected to OpenLCR {info.Firmware} on {port.Name}.";
        }
        catch (TimeoutException)
        {
            Status.Text = "Not connected.";
            Notify?.Invoke(Severity.Critical, "No reply from the tester",
                "Choose Tools → PC Mode on the tester and check that this is its port.");
        }
        catch (IOException ex)
        {
            Status.Text = "Not connected.";
            Notify?.Invoke(Severity.Critical, "Could not connect", $"{ex.Message} Close other programs that use {port.Name}.");
        }
        _link = link;
        _busy = false;
        Update();
        if (Tabs.SelectedIndex == TesterTab) await LoadTesterAsync();
    }

    private async void OnTestComponent(object? sender, RoutedEventArgs e) =>
        await TestAsync("Component", link => link.TestComponent());

    private async void OnTestZener(object? sender, RoutedEventArgs e) =>
        await TestAsync("Zener", link => link.TestZener());

    private async Task TestAsync(string name, Func<PcLink, Measurement> test)
    {
        if (_busy || _link is not { } link) return;
        ClearNotice?.Invoke();
        var result = await RequestAsync(() => test(link));
        if (result is null) return;
        _history.Insert(0, new Entry(DateTime.Now, name, result));
        History.SelectedIndex = 0;
        History.ScrollIntoView(History.SelectedItem!);
        Show(result);
        Update();
    }

    private async void OnEndSession(object? sender, RoutedEventArgs e)
    {
        if (_busy || _link is not { } link) return;
        ClearNotice?.Invoke();
        _liveCancel?.Cancel();
        if (!await CommandAsync(link.EndSession)) return;
        Close(); // ending the session already stopped any live tool
        Status.Text = "The tester left PC Mode.";
    }

    /// <summary>Runs one exchange off the UI thread. Any failure closes the port.</summary>
    private async Task<T?> RequestAsync<T>(Func<T> request) where T : class
    {
        _busy = true;
        Update();
        try
        {
            return await Task.Run(request);
        }
        catch (Exception e) when (e is TimeoutException or IOException)
        {
            Lost(e);
            return null;
        }
        finally
        {
            _busy = false;
            Update();
        }
    }

    private async Task<bool> CommandAsync(Action command) =>
        await RequestAsync(() => { command(); return "done"; }) != null;

    /// <summary>Drops a connection that stopped answering, without sending anything more.</summary>
    private void Lost(Exception e)
    {
        _busy = false;
        Close();
        Notify?.Invoke(Severity.Critical, "Lost the tester",
            $"{e.Message} Check that it still shows PC Mode, then connect again.");
    }

    private void Show(Measurement result)
    {
        ResultTitle.Text = result.Component;
        ResultReadings.ItemsSource = result.Readings;
        ResultPins.ItemsSource = result.Pins;
        ResultNote.Text = result.Note ?? "";
        ResultNote.IsVisible = !(result.Note is null);
        ResultCard.IsVisible = true;
    }

    private void OnHistorySelected(object? sender, SelectionChangedEventArgs e)
    {
        if (History.SelectedItem is Entry entry) Show(entry.Result);
    }

    private void OnClear(object? sender, RoutedEventArgs e)
    {
        _history.Clear();
        ResultCard.IsVisible = false;
        Update();
    }

    private async void OnExport(object? sender, RoutedEventArgs e)
    {
        var picked = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = $"openlcr-{DateTime.Now:yyyy-MM-dd-HHmm}.csv",
            DefaultExtension = "csv",
            FileTypeChoices = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }],
        });
        if (picked?.TryGetLocalPath() is not { } fileName) return;

        // The Windows list separator, so Excel splits the columns in every locale.
        var separator = CultureInfo.CurrentCulture.TextInfo.ListSeparator;
        var text = new StringBuilder();
        void Row(params string[] cells) => text.Append(string.Join(separator,
            cells.Select(c => "\"" + c.Replace("\"", "\"\"") + "\""))).Append("\r\n");

        Row("Time", "Test", "Component", "Values", "Pins", "Note");
        foreach (var entry in _history.Reverse())
            Row(entry.Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), entry.Test,
                entry.Result.Component,
                string.Join("; ", entry.Result.Readings.Select(r => $"{r.Name}: {r.Value}")),
                string.Join("; ", entry.Result.Pins.Select(p => $"{p.Number}: {p.Role}")),
                entry.Result.Note ?? "");
        try
        {
            File.WriteAllText(fileName, text.ToString(), new UTF8Encoding(true));
            Notify?.Invoke(Severity.Success, "History exported", fileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify?.Invoke(Severity.Critical, "Could not save the file", ex.Message);
        }
    }
}
