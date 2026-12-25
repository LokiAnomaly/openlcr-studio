using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenLcrGui;

/// <summary>Runs tools/openlcr.py, so validation and safety checks stay in one place.</summary>
public static class CommandLine
{
    public static async Task<(int Code, string Output)> RunAsync(
        string python, string root, IEnumerable<string> arguments,
        IReadOnlyDictionary<string, string> environment, Action<string> onText)
    {
        var info = new ProcessStartInfo(python)
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in new[] { "-u", "-B", Path.Combine(root, "tools", "openlcr.py") }.Concat(arguments))
            info.ArgumentList.Add(argument);
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        foreach (var (key, value) in environment)
            if (!string.IsNullOrWhiteSpace(value)) info.Environment[key] = value.Trim();

        using var process = Process.Start(info) ?? throw new InvalidOperationException("Python did not start.");
        process.StandardInput.Close();
        var output = new StringBuilder();

        // Read raw chunks: the flash progress line is redrawn with '\r' and has no newline.
        async Task Pump(StreamReader reader)
        {
            var buffer = new char[512];
            int count;
            while ((count = await reader.ReadAsync(buffer)) > 0)
            {
                var text = new string(buffer, 0, count);
                output.Append(text);
                onText(text);
            }
        }

        // Both pumps resume on the UI thread, so output needs no lock.
        await Task.WhenAll(Pump(process.StandardOutput), Pump(process.StandardError));
        await process.WaitForExitAsync();
        return (process.ExitCode, output.ToString());
    }

    public static (int Sent, int Total)? Progress(string output)
    {
        var matches = Regex.Matches(output, @"Sending firmware:\s*(\d+)/(\d+) blocks");
        if (matches.Count == 0) return null;
        var last = matches[^1];
        return (int.Parse(last.Groups[1].Value), int.Parse(last.Groups[2].Value));
    }

    /// <summary>COM ports that the 'ports' command marks as CH341 candidates.</summary>
    public static IReadOnlyList<SerialPortChoice> Ports(string output) =>
        output.Split('\n')
              .Where(line => line.Contains("[CH341 candidate"))
              .Select(line => Regex.Match(line.Trim(), @"^(COM\d+)\s+\S+\s+\S+\s+(.*?)\s*\[CH341"))
              .Where(match => match.Success)
              .Select(match => new SerialPortChoice(match.Groups[1].Value, match.Groups[2].Value))
              .ToList();
}

public sealed record SerialPortChoice(string Name, string Description)
{
    public override string ToString() => Description.Contains(Name) ? Description : $"{Name}  {Description}";
}
