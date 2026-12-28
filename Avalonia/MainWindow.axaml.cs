using System.ComponentModel;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace OpenLcrGui;

public partial class MainWindow : Window
{
    private sealed record Settings(string Root, string Python, string Clang, string Lld);

    private static readonly string SettingsFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenLCR", "gui.json");

    private static readonly string DownloadFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenLCR", "source");

    public MainWindow()
    {
        InitializeComponent();
        AppVersion.Text = $"OpenLCR Studio {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";
        LoadSettings();
        Nav.SelectedIndex = 0;
        Loaded += async (_, _) => await CheckProjectAsync();
        Closing += (_, _) => SaveSettings();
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
        DownloadButton.IsEnabled = false;
        SourceStatus.Text = "Downloading…";
        try
        {
            var (folder, _) = await SourceDownloader.DownloadAsync(DownloadFolder);
            RootPath.Text = folder;
            SaveSettings();
            await CheckProjectAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
            or IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            SourceStatus.Text = $"Download failed. {ex.Message}";
        }
        DownloadButton.IsEnabled = true;
    }

    private async void OnBrowseRoot(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = "Select the OpenLCR-P1 project folder" });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } path) return;
        RootPath.Text = path;
        SaveSettings();
        await CheckProjectAsync();
    }

    private void OnNavigate(object? sender, SelectionChangedEventArgs e)
    {
        if (AboutPage == null) return; // raised while XAML is still loading
        SettingsPage.IsVisible = Nav.SelectedIndex == 0;
        AboutPage.IsVisible = Nav.SelectedIndex == 1;
    }
}
