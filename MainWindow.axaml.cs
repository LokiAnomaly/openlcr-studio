using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Input;
using Avalonia.Media;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace OpenLcrGui;

public enum Severity { Success, Caution, Critical }

public partial class MainWindow : Window
{
    private sealed record Settings(string Root, string Python, string Clang, string Lld);

    private static readonly string SettingsFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenLCR", "gui.json");

    private static readonly string DownloadFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenLCR", "source");

    private bool _busy;
    private bool _flashing;

    public MainWindow()
    {
        InitializeComponent();
        Closing += OnClosing;
        Activated += (_, _) => Classes.Set("inactive", false);
        Deactivated += (_, _) => Classes.Set("inactive", true);
        AppVersion.Text = $"OpenLCR Studio {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";
        Device.Notify += ShowInfo;
        Device.ClearNotice += () => InfoBar.IsVisible = false;
        LoadSettings();
        UseBuiltImage();
        Nav.SelectedIndex = IsProject(Root) ? 0 : 3;
        UpdateButtons();
        Loaded += async (_, _) => await CheckProjectAsync();
    }

    private string Root => (RootPath.Text ?? "").Trim();

    // ---- settings ----

    private void LoadSettings()
    {
        Settings? saved = null;
        try { saved = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile)); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }

        RootPath.Text = IsProject(saved?.Root) ? saved!.Root : FindProject() ?? "";
        PythonPath.Text = string.IsNullOrWhiteSpace(saved?.Python) ? "py" : saved.Python;
        ClangPath.Text = saved?.Clang ?? "";
        LldPath.Text = saved?.Lld ?? "";
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(
                new Settings(Root, (PythonPath.Text ?? "").Trim(), (ClangPath.Text ?? "").Trim(), (LldPath.Text ?? "").Trim())));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsProject(string? folder) =>
        !string.IsNullOrWhiteSpace(folder) && File.Exists(Path.Combine(folder, "tools", "openlcr.py"));

    private static string? FindProject()
    {
        // A checkout around or next to the app, then the newest downloaded copy.
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
            foreach (var candidate in new[] { folder.FullName, Path.Combine(folder.FullName, "openlcr-p1") })
                if (IsProject(candidate)) return candidate;
        return Directory.Exists(DownloadFolder)
            ? new DirectoryInfo(DownloadFolder).GetDirectories()
                .OrderByDescending(d => d.CreationTimeUtc).Select(d => d.FullName).FirstOrDefault(IsProject)
            : null;
    }

    private void OnSettingsChanged(object? sender, RoutedEventArgs e) => SaveSettings();

    private async void OnRootEdited(object? sender, RoutedEventArgs e)
    {
        SaveSettings();
        UseBuiltImage();
        await CheckProjectAsync();
    }

    /// <summary>Shows the version of the selected project's tooling.</summary>
    private async Task CheckProjectAsync()
    {
        if (!IsProject(Root))
        {
            SourceStatus.Text = "No project selected. Choose a folder or download one.";
            return;
        }
        SourceStatus.Text = "Checking…";
        try
        {
            var result = await CommandLine.RunAsync((PythonPath.Text ?? "").Trim(), Root, ["--version"],
                new Dictionary<string, string>(), _ => { });
            SourceStatus.Text = result.Code == 0 ? result.Output.Trim() : "The project tools did not run. Check Python.";
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            SourceStatus.Text = "Python did not start. Check the Python setting.";
        }
    }

    private async void OnDownload(object? sender, RoutedEventArgs e)
    {
        InfoBar.IsVisible = false;
        SetBusy(true);
        SourceStatus.Text = "Downloading…";
        try
        {
            var (folder, name) = await SourceDownloader.DownloadAsync(DownloadFolder);
            RootPath.Text = folder;
            SaveSettings();
            UseBuiltImage();
            ShowInfo(Severity.Success, $"Downloaded {name}", "It is now the selected project. Build it on the Build page.");
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException
            or IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            ShowInfo(Severity.Critical, "Download failed", ex.Message);
        }
        SetBusy(false);
        await CheckProjectAsync();
    }

    private void OnOpenOutput(object? sender, RoutedEventArgs e)
    {
        var folder = Path.Combine(Root, "artifacts");
        if (!IsProject(Root) || !Directory.Exists(folder))
        {
            ShowInfo(Severity.Caution, "Nothing built yet", "Build the firmware first.");
            return;
        }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
    }

    private async void OnBrowseRoot(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = "Select the OpenLCR-P1 project folder" });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } path) return;
        RootPath.Text = path;
        SaveSettings();
        UseBuiltImage();
        await CheckProjectAsync();
    }

    private void OnOpenProject(object? sender, RoutedEventArgs e) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            "https://github.com/LokiAnomaly/openlcr-studio") { UseShellExecute = true });

    // ---- navigation and state ----

    private void OnNavigate(object? sender, SelectionChangedEventArgs e)
    {
        if (AboutPage == null) return; // raised while XAML is still loading
        Control[] pages = [BuildPage, FlashPage, Device, SettingsPage, AboutPage];
        for (var i = 0; i < pages.Length; i++)
            pages[i].IsVisible = i == Nav.SelectedIndex;
        InfoBar.IsVisible = false;
        // The Details box shows the output of the project tools, which the Device and About pages do not use.
        Details.IsVisible = !(Nav.SelectedIndex is 2 or 4);
        if (Nav.SelectedIndex == 1 && !_busy && IsProject(Root)) _ = RefreshPortsAsync();
        if (Nav.SelectedIndex == 2) Device.RefreshPorts();
        else _ = Device.StopToolAsync(); // do not leave a tool running out of sight
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        if (FlashButton == null) return; // events raised while XAML is still loading
        BuildButton.IsEnabled = CheckButton.IsEnabled = RefreshButton.IsEnabled = !_busy;
        ImagePath.IsEnabled = PortList.IsEnabled = SettingsPage.IsEnabled = !_busy;
        Device.IsEnabled = !_flashing;
        FlashButton.IsEnabled = !_busy && PortList.SelectedItem != null && File.Exists(ImagePath.Text);
    }

    private void OnSelectionChanged(object? sender, RoutedEventArgs e) => UpdateButtons();

    private void ShowInfo(Severity severity, string title, string message)
    {
        var (kind, glyph) = severity switch
        {
            Severity.Success => ("#3FA34D", "\uE73E"),
            Severity.Caution => ("#C98A00", "\uE7BA"),
            _ => ("#E5484D", "\uEA39"),
        };
        var color = Color.Parse(kind);
        InfoBar.Background = new SolidColorBrush(color, 0.15);
        InfoIcon.Foreground = new SolidColorBrush(color);
        InfoIcon.Text = glyph;
        InfoTitle.Text = title;
        InfoMessage.Text = message;
        InfoBar.IsVisible = true;
    }

    private void OnDismissInfo(object? sender, RoutedEventArgs e) => InfoBar.IsVisible = false;

    // ---- running the CLI ----

    /// <summary>Runs one CLI command; returns null if it could not be started.</summary>
    private async Task<(int Code, string Output)?> RunAsync(string[] arguments, Action<string>? onOutput = null)
    {
        if (!IsProject(Root))
        {
            ShowInfo(Severity.Caution, "Project folder not found", "Choose or download it in Settings.");
            return null;
        }
        var soFar = "";
        Log.Text += $"> openlcr {string.Join(' ', arguments)}{Environment.NewLine}";
        try
        {
            var environment = new Dictionary<string, string>
            {
                ["OPENLCR_CLANG"] = ClangPath.Text ?? "",
                ["OPENLCR_LLD"] = LldPath.Text ?? "",
            };
            return await CommandLine.RunAsync((PythonPath.Text ?? "").Trim(), Root, arguments, environment, text =>
            {
                soFar += text;
                Log.Text += (text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", Environment.NewLine));
                Log.CaretIndex = Log.Text?.Length ?? 0;
                onOutput?.Invoke(soFar);
            });
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            ShowInfo(Severity.Critical, "Could not start Python", $"{e.Message} Check the Python setting.");
            return null;
        }
    }

    // ---- build ----

    private async void OnBuild(object? sender, RoutedEventArgs e)
    {
        InfoBar.IsVisible = false;
        SetBusy(true);
        BuildProgress.IsVisible = true;
        var date = (BuildDate.Text ?? "").Trim();
        string[] arguments = date.Length == 0 ? ["build"] : ["build", "--build-date", date];
        var result = await RunAsync(arguments);
        BuildProgress.IsVisible = false;
        SetBusy(false);
        if (result is null) return;
        if (result.Value.Code == 0)
        {
            UseBuiltImage();
            ShowInfo(Severity.Success, "Firmware built", "Continue on the Flash page.");
        }
        else
        {
            Details.IsExpanded = true;
            ShowInfo(Severity.Critical, "Build failed", "See Details. Check that LLVM is installed.");
        }
    }

    // ---- image and port ----

    private void UseBuiltImage() => ImagePath.Text = Path.Combine(Root, "artifacts", "openlcr.bin");

    private void OnUseBuilt(object? sender, RoutedEventArgs e) => UseBuiltImage();

    private void OnUseStock(object? sender, RoutedEventArgs e) =>
        ImagePath.Text = Path.Combine(Root, "APP_LCR-P1-EN_V1.2.0_261111.bin");

    private async void OnBrowseImage(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            FileTypeFilter = [new FilePickerFileType("Firmware") { Patterns = ["*.bin", "*.zip"] }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) ImagePath.Text = path;
    }

    private async void OnCheckImage(object? sender, RoutedEventArgs e)
    {
        SetBusy(true);
        var result = await RunAsync(["flash", ImagePath.Text ?? "", "--dry-run"]);
        SetBusy(false);
        if (result is null) return;
        Details.IsExpanded = true;
        if (result.Value.Code == 0) ShowInfo(Severity.Success, "Image is valid", "Nothing was sent to the tester.");
        else ShowInfo(Severity.Critical, "Image rejected", "See Details. Nothing was sent to the tester.");
    }

    private async void OnRefreshPorts(object? sender, RoutedEventArgs e) => await RefreshPortsAsync();

    private async Task RefreshPortsAsync()
    {
        var previous = (PortList.SelectedItem as SerialPortChoice)?.Name;
        SetBusy(true);
        var result = await RunAsync(["ports"]);
        var ports = result is { Code: 0 } ? CommandLine.Ports(result.Value.Output) : [];
        PortList.ItemsSource = ports;
        // Never guess between several adapters: the bridge cannot identify the tester.
        PortList.SelectedItem = ports.FirstOrDefault(p => p.Name == previous) ?? (ports.Count == 1 ? ports[0] : null);
        PortHint.Text = ports.Count switch
        {
            0 => "No CH340/CH341 port found. Check the cable, upgrade mode and the WCH CH341SER driver.",
            1 => "The CH340 bridge is generic. Make sure this port is your tester.",
            _ => "Several adapters found. Choose the one your tester is on.",
        };
        SetBusy(false);
    }

    // ---- flash ----

    private void OnAskFlash(object? sender, RoutedEventArgs e)
    {
        if (PortList.SelectedItem is not SerialPortChoice port) return;
        if (Device.IsBusy)
        {
            ShowInfo(Severity.Caution, "A measurement is running", "Wait for it to finish on the Device page.");
            return;
        }
        Device.Disconnect(); // the Device and Flash pages cannot share the port
        DialogText.Text = $"{Path.GetFileName(ImagePath.Text)} will be written to {port.Name}. "
            + "Calibration and settings are erased. Do not unplug the tester during the transfer.";
        Confirm.IsChecked = false;
        InfoBar.IsVisible = false;
        Shell.IsEnabled = false; // keeps keyboard focus inside the dialog
        Dialog.IsVisible = true;
        CancelButton.Focus();
    }

    private void OnConfirmChanged(object? sender, RoutedEventArgs e) => ConfirmButton.IsEnabled = Confirm.IsChecked == true;

    private void CloseDialog()
    {
        Dialog.IsVisible = false;
        Shell.IsEnabled = true;
    }

    private void OnCancelDialog(object? sender, RoutedEventArgs e) => CloseDialog();

    private async void OnFlash(object? sender, RoutedEventArgs e)
    {
        CloseDialog();
        if (Confirm.IsChecked != true || PortList.SelectedItem is not SerialPortChoice port) return;

        _flashing = true;
        SetBusy(true);
        FlashProgress.Value = 0;
        FlashProgress.IsIndeterminate = true;
        FlashProgress.IsVisible = true;
        FlashStatus.Text = "Starting. Do not unplug the tester.";
        SetThreadExecutionState(EsContinuous | EsSystemRequired); // no sleep mid-transfer

        var started = false;
        (int Code, string Output)? result;
        try
        {
            result = await RunAsync(["flash", ImagePath.Text ?? "", "--port", port.Name, "--confirm-test-device"], output =>
            {
                if (CommandLine.Progress(output) is not var (sent, total)) return;
                started = true;
                FlashProgress.IsIndeterminate = sent == total;
                FlashProgress.Maximum = total;
                FlashProgress.Value = sent;
                FlashStatus.Text = sent == total
                    ? "Waiting for the bootloader to reply. Do not unplug."
                    : $"Block {sent} of {total}. Do not unplug.";
            });
        }
        finally
        {
            SetThreadExecutionState(EsContinuous);
            _flashing = false;
            FlashProgress.IsVisible = false;
            FlashStatus.Text = "Erases calibration and settings.";
            SetBusy(false);
        }

        if (result is null) return;
        if (result.Value.Code == 0)
        {
            ShowInfo(Severity.Success, "Bootloader accepted the firmware",
                "Wait for the restart, keep all sockets empty and follow the calibration prompt. "
                + "The flash contents cannot be read back to verify them.");
            return;
        }
        Details.IsExpanded = true;
        if (started || result.Value.Output.Contains("transfer interrupted"))
            ShowInfo(Severity.Critical, "Transfer failed",
                "Do not retry right away or power-cycle repeatedly. Inspect the tester and follow docs\\recovery.md.");
        else
            ShowInfo(Severity.Critical, "Flashing did not start", "See Details for the reason.");
    }

    // ---- window ----

    private async void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5 && Nav.SelectedIndex == 2)
        {
            e.Handled = true;
            Device.RefreshPorts();
        }
        else if (e.Key == Key.F5 && !_busy && Nav.SelectedIndex == 1 && !Dialog.IsVisible)
        {
            e.Handled = true;
            await RefreshPortsAsync();
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_flashing)
        {
            e.Cancel = true;
            ShowInfo(Severity.Caution, "Flashing in progress", "The window can be closed when the transfer ends.");
        }
        else
        {
            Device.Disconnect(); // stops a live tool on the tester
            SaveSettings();
        }
    }

    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
