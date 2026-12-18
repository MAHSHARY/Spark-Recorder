using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using SparkRecorder.Core.Interfaces;
using SparkRecorder.Core.Models;

namespace SparkRecorder.Settings;

public sealed class UpdateService : IUpdateService
{
    private readonly ILoggerService _logger;
    private readonly HttpClient _http;

    public string CurrentVersion { get; }

    public UpdateService(ILoggerService logger, HttpClient? httpClient = null)
    {
        _logger = logger;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
        {
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("SparkRecorder/1.4.0");
        }

        var ver = typeof(UpdateService).Assembly.GetName().Version ?? new Version(1, 4, 0);
        CurrentVersion = $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}";
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(string manifestUrl, CancellationToken ct = default)
    {
        var result = new UpdateCheckResult
        {
            CurrentVersion = CurrentVersion,
            LatestVersion = CurrentVersion,
            IsUpdateAvailable = false
        };

        if (string.IsNullOrWhiteSpace(manifestUrl))
        {
            result.StatusMessage = $"Spark Recorder v{CurrentVersion} is up to date.";
            return result;
        }

        try
        {
            string json;
            if (File.Exists(manifestUrl))
            {
                json = await File.ReadAllTextAsync(manifestUrl, ct);
            }
            else if (Uri.TryCreate(manifestUrl, UriKind.Absolute, out var uri) && uri.IsFile)
            {
                if (!File.Exists(uri.LocalPath))
                {
                    result.StatusMessage = $"Spark Recorder v{CurrentVersion} is up to date.";
                    return result;
                }
                json = await File.ReadAllTextAsync(uri.LocalPath, ct);
            }
            else
            {
                using var response = await _http.GetAsync(manifestUrl, ct);
                if (!response.IsSuccessStatusCode)
                {
                    result.StatusMessage = $"Spark Recorder v{CurrentVersion} — update server unavailable (HTTP {(int)response.StatusCode}).";
                    return result;
                }
                json = await response.Content.ReadAsStringAsync(ct);
            }

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            // Support both custom Spark JSON ({version, downloadUrl, releaseNotes})
            // AND standard GitHub Releases API JSON ({tag_name, body, assets[].browser_download_url})
            var latestStr = TryGetString(root, "version")
                ?? TryGetString(root, "tag_name")
                ?? CurrentVersion;
            latestStr = latestStr.Trim().TrimStart('v', 'V');

            var notes = TryGetString(root, "releaseNotes")
                ?? TryGetString(root, "body")
                ?? string.Empty;

            var downloadUrl = TryGetString(root, "downloadUrl") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(downloadUrl) &&
                root.TryGetProperty("assets", out var assets) &&
                assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = TryGetString(asset, "name") ?? string.Empty;
                    var url = TryGetString(asset, "browser_download_url") ?? string.Empty;
                    if (name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(url))
                    {
                        downloadUrl = url;
                        break;
                    }
                }
            }

            result.LatestVersion = latestStr;
            result.ReleaseNotes = notes;
            result.DownloadUrl = downloadUrl;

            if (Version.TryParse(NormalizeVersion(CurrentVersion), out var currentVer) &&
                Version.TryParse(NormalizeVersion(latestStr), out var latestVer) &&
                latestVer > currentVer)
            {
                result.IsUpdateAvailable = true;
                result.StatusMessage = !string.IsNullOrWhiteSpace(downloadUrl)
                    ? $"Update available: v{latestStr} (click Download & Install below)"
                    : $"Version v{latestStr} is available, but no .msi download URL was listed in the manifest.";
            }
            else
            {
                result.IsUpdateAvailable = false;
                result.StatusMessage = $"You are running the latest version (v{CurrentVersion}).";
            }

            _logger.Info("Updates", result.StatusMessage);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Warn("Updates", $"Update check failed: {ex.Message}");
            result.StatusMessage = $"Spark Recorder v{CurrentVersion} — unable to reach update feed. Configure your feed URL in Settings.";
            return result;
        }
    }

    public async Task<string> DownloadUpdateAsync(
        string downloadUrl,
        string targetVersion,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(downloadUrl))
            throw new ArgumentException("Update download URL is empty.");

        var updateDir = Path.Combine(Path.GetTempPath(), "SparkRecorderUpdate");
        Directory.CreateDirectory(updateDir);

        var safeVer = string.IsNullOrWhiteSpace(targetVersion) ? "latest" : targetVersion.TrimStart('v', 'V');
        var destPath = Path.Combine(updateDir, $"SparkRecorder-{safeVer}-x64.msi");

        // Local file copy (file:// or direct path)
        if (File.Exists(downloadUrl) || (Uri.TryCreate(downloadUrl, UriKind.Absolute, out var fileUri) && fileUri.IsFile))
        {
            var src = File.Exists(downloadUrl) ? downloadUrl : new Uri(downloadUrl).LocalPath;
            if (!File.Exists(src))
                throw new FileNotFoundException("Update MSI file not found.", src);

            await using var inStream = File.OpenRead(src);
            await using var outStream = File.Create(destPath);
            await CopyWithProgressAsync(inStream, outStream, inStream.Length, progress, ct);
            _logger.Info("Updates", $"Staged local MSI update to {destPath}");
            return destPath;
        }

        // Remote HTTP/HTTPS streaming download with live progress
        using var response = await _http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? -1L;
        await using var netStream = await response.Content.ReadAsStreamAsync(ct);
        await using var destStream = File.Create(destPath);
        await CopyWithProgressAsync(netStream, destStream, totalBytes, progress, ct);

        _logger.Info("Updates", $"Downloaded update installer ({new FileInfo(destPath).Length} bytes) -> {destPath}");
        return destPath;
    }

    public bool LaunchMsiInstaller(string msiPath, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(msiPath) || !File.Exists(msiPath))
        {
            errorMessage = "Installer file does not exist.";
            return false;
        }

        if (!msiPath.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "Selected update file must be a Windows Installer (.msi) package.";
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "msiexec.exe",
                Arguments = $"/i \"{msiPath}\" /qb!",
                UseShellExecute = true
            });
            _logger.Info("Updates", $"Launched MSI installer upgrade: {msiPath}");
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            _logger.Error("Updates", "Failed to launch MSI installer.", ex);
            return false;
        }
    }

    private static async Task CopyWithProgressAsync(
        Stream source,
        Stream destination,
        long totalBytes,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        var buffer = new byte[81920];
        long copied = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, read), ct);
            copied += read;
            if (totalBytes > 0)
            {
                progress?.Report(Math.Clamp(copied * 100.0 / totalBytes, 0, 100));
            }
        }
        progress?.Report(100);
    }

    private static string? TryGetString(JsonElement el, string propName) =>
        el.TryGetProperty(propName, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static string NormalizeVersion(string raw)
    {
        var clean = raw.Split('-')[0].Trim();
        var parts = clean.Split('.');
        return parts.Length == 2 ? $"{clean}.0" : clean;
    }
}
