using System.IO;
using System.IO.Compression;
using System.Net.Http;

namespace OpenLcrGui;

/// <summary>Fetches the upstream project as a ZIP from GitHub (no git, no API key).</summary>
public static class SourceDownloader
{
    public const string Repository = "https://github.com/lefterisgar/openlcr-p1";

    /// <summary>
    /// Downloads the latest release, or the main branch if no release can be determined.
    /// Each download goes to a new folder, so earlier copies and local edits are kept.
    /// </summary>
    public static async Task<(string Folder, string Ref)> DownloadAsync(string destination)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("OpenLCR-Studio");

        var tag = await LatestReleaseAsync(http);
        var name = tag ?? "main";
        var url = tag is null
            ? $"{Repository}/archive/refs/heads/main.zip"
            : $"{Repository}/archive/refs/tags/{Uri.EscapeDataString(tag)}.zip";

        Directory.CreateDirectory(destination);
        var staging = Path.Combine(destination, $".download-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(staging);
            var archive = Path.Combine(staging, "source.zip");
            await using (var file = File.Create(archive))
            await using (var body = await http.GetStreamAsync(url))
                await body.CopyToAsync(file);

            var extracted = Path.Combine(staging, "files");
            ZipFile.ExtractToDirectory(archive, extracted); // rejects paths outside the target
            var top = Directory.GetDirectories(extracted).Single();
            if (!File.Exists(Path.Combine(top, "tools", "openlcr.py")))
                throw new InvalidDataException("The download does not contain tools/openlcr.py.");

            var safeName = string.Concat(name.Split(Path.GetInvalidFileNameChars()));
            var folder = Path.Combine(destination, $"{safeName}-{DateTime.Now:yyyyMMdd-HHmmss}");
            Directory.Move(top, folder);
            return (folder, name);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    private static async Task<string?> LatestReleaseAsync(HttpClient http)
    {
        // GitHub redirects /releases/latest to /releases/tag/<tag>.
        using var response = await http.GetAsync($"{Repository}/releases/latest", HttpCompletionOption.ResponseHeadersRead);
        var path = response.RequestMessage?.RequestUri?.AbsolutePath ?? "";
        const string marker = "/releases/tag/";
        var index = path.IndexOf(marker, StringComparison.Ordinal);
        return response.IsSuccessStatusCode && index >= 0 ? Uri.UnescapeDataString(path[(index + marker.Length)..]) : null;
    }
}
