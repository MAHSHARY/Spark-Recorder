using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using SparkRecorder.Core.Interfaces;
using SparkRecorder.Core.Models;

namespace SparkRecorder.Settings;

public sealed class UpdateService : IUpdateService
{
    private readonly ILoggerService _logger;
    private readonly HttpClient _http;
    private readonly HttpClient _downloadHttp;

    public string CurrentVersion { get; }
    public bool IsPortableInstall { get; }

    public UpdateService(ILoggerService logger, HttpClient? httpClient = null)
    {
        _logger = logger;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _downloadHttp = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(30) };

        ConfigureHeaders(_http);
        if (!ReferenceEquals(_downloadHttp, _http))
            ConfigureHeaders(_downloadHttp);

        var ver = typeof(UpdateService).Assembly.GetName().Version ?? new Version(1, 5, 1);
        CurrentVersion = $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}";
        IsPortableInstall = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.marker"));
    }

    private static void ConfigureHeaders(HttpClient client)
    {
        if (!client.DefaultRequestHeaders.UserAgent.Any())
            client.DefaultRequestHeaders.UserAgent.ParseAdd("SparkRecorder/1.5.1");
        if (!client.DefaultRequestHeaders.Accept.Any())
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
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
                if ((response.StatusCode == System.Net.HttpStatusCode.Forbidden ||
                     response.StatusCode == System.Net.HttpStatusCode.TooManyRequests ||
                     response.StatusCode == System.Net.HttpStatusCode.NotFound) &&
                    manifestUrl.Contains("api.github.com/repos/", StringComparison.OrdinalIgnoreCase))
                {
                    return await CheckGitHubReleasesRedirectAsync(manifestUrl, result, ct);
                }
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
                string? msiUrl = null;
                string? portableZipUrl = null;

                foreach (var asset in assets.EnumerateArray())
                {
                    var name = TryGetString(asset, "name") ?? string.Empty;
                    var url = TryGetString(asset, "browser_download_url") ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(url)) continue;

                    if (name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
                        msiUrl ??= url;
                    else if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                             name.Contains("Portable", StringComparison.OrdinalIgnoreCase))
                        portableZipUrl ??= url;
                }

                // Portable installs prefer the Portable ZIP for seamless in-place update; MSI installs use the .msi
                downloadUrl = IsPortableInstall
                    ? (portableZipUrl ?? msiUrl ?? string.Empty)
                    : (msiUrl ?? portableZipUrl ?? string.Empty);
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
                    : $"Version v{latestStr} is available, but no installer asset was attached to the release.";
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
            result.StatusMessage = $"Spark Recorder v{CurrentVersion} — unable to reach GitHub update server.";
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
        var isZip = downloadUrl.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                    (Uri.TryCreate(downloadUrl, UriKind.Absolute, out var checkUri) &&
                     checkUri.AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        var fileName = isZip ? $"SparkRecorder-{safeVer}-Portable-win-x64.zip" : $"SparkRecorder-{safeVer}-x64.msi";
        var destPath = Path.Combine(updateDir, fileName);

        // Local file copy (file:// or direct path)
        if (File.Exists(downloadUrl) || (Uri.TryCreate(downloadUrl, UriKind.Absolute, out var fileUri) && fileUri.IsFile))
        {
            var src = File.Exists(downloadUrl) ? downloadUrl : new Uri(downloadUrl).LocalPath;
            if (!File.Exists(src))
                throw new FileNotFoundException("Update package file not found.", src);

            await using var inStream = File.OpenRead(src);
            await using var outStream = File.Create(destPath);
            await CopyWithProgressAsync(inStream, outStream, inStream.Length, progress, ct);
            _logger.Info("Updates", $"Staged local update package to {destPath}");
            return destPath;
        }

        // Remote HTTP/HTTPS streaming download with long timeout & live progress
        using var response = await _downloadHttp.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? -1L;
        await using var netStream = await response.Content.ReadAsStreamAsync(ct);
        await using var destStream = File.Create(destPath);
        await CopyWithProgressAsync(netStream, destStream, totalBytes, progress, ct);

        _logger.Info("Updates", $"Downloaded update package ({new FileInfo(destPath).Length} bytes) -> {destPath}");
        return destPath;
    }

    public bool LaunchMsiInstaller(string packagePath, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(packagePath) || !File.Exists(packagePath))
        {
            errorMessage = "Update package file does not exist.";
            return false;
        }

        if (packagePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return LaunchPortableZipUpdater(packagePath, out errorMessage);
        }

        if (!packagePath.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "Selected update file must be a Windows Installer (.msi) or Portable (.zip) package.";
            return false;
        }

        try
        {
            // Run msiexec silently with progress UI, then relaunch Spark Recorder after upgrade completes
            var appExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Spark Recorder", "SparkRecorder.exe");
            var script = $$"""
                $pidToWait = {{Environment.ProcessId}}
                while (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue) { Start-Sleep -Milliseconds 250 }
                $p = Start-Process -FilePath "msiexec.exe" -ArgumentList '/i "{{packagePath.Replace("'", "''")}}" /qb! REBOOT=ReallySuppress' -Wait -PassThru
                if ($p.ExitCode -eq 0 -and (Test-Path "{{appExe.Replace("'", "''")}}")) {
                    Start-Process -FilePath "{{appExe.Replace("'", "''")}}"
                }
                """;
            var scriptPath = Path.Combine(Path.GetTempPath(), "SparkRecorderUpdate", "apply_msi_update.ps1");
            File.WriteAllText(scriptPath, script);

            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });

            _logger.Info("Updates", $"Launched in-app MSI upgrade script for: {packagePath}");
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            _logger.Error("Updates", "Failed to launch MSI installer.", ex);
            return false;
        }
    }

    private bool LaunchPortableZipUpdater(string zipPath, out string? errorMessage)
    {
        errorMessage = null;
        try
        {
            var updateRoot = Path.Combine(Path.GetTempPath(), "SparkRecorderUpdate");
            var extractDir = Path.Combine(updateRoot, "extracted");
            if (Directory.Exists(extractDir))
                Directory.Delete(extractDir, recursive: true);
            Directory.CreateDirectory(extractDir);

            ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

            // Handle ZIPs that wrap everything in a single top-level folder
            var sourceDir = extractDir;
            var entries = Directory.GetFileSystemEntries(extractDir);
            if (entries.Length == 1 && Directory.Exists(entries[0]))
                sourceDir = entries[0];

            var targetDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var targetExe = Path.Combine(targetDir, "SparkRecorder.exe");
            var script = $$"""
                $pidToWait = {{Environment.ProcessId}}
                while (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue) { Start-Sleep -Milliseconds 250 }
                Start-Sleep -Milliseconds 300
                $src = "{{sourceDir.Replace("'", "''")}}"
                $dst = "{{targetDir.Replace("'", "''")}}"
                Get-ChildItem -Path $src -Force | Where-Object { $_.Name -ne "Data" } | ForEach-Object {
                    Copy-Item -Path $_.FullName -Destination $dst -Recurse -Force
                }
                $exe = "{{targetExe.Replace("'", "''")}}"
                if (Test-Path $exe) {
                    Start-Process -FilePath $exe
                }
                """;
            var scriptPath = Path.Combine(updateRoot, "apply_portable_update.ps1");
            File.WriteAllText(scriptPath, script);

            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });

            _logger.Info("Updates", $"Launched in-app Portable update script for: {zipPath}");
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            _logger.Error("Updates", "Failed to apply portable update.", ex);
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

    private async Task<UpdateCheckResult> CheckGitHubReleasesRedirectAsync(
        string apiUrl,
        UpdateCheckResult result,
        CancellationToken ct)
    {
        try
        {
            // Extract "owner/repo" from https://api.github.com/repos/{owner}/{repo}/releases/latest
            var marker = "api.github.com/repos/";
            var idx = apiUrl.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                result.StatusMessage = $"You are running the latest version (v{CurrentVersion}).";
                return result;
            }

            var tail = apiUrl[(idx + marker.Length)..].Trim('/');
            var parts = tail.Split('/');
            if (parts.Length < 2)
            {
                result.StatusMessage = $"You are running the latest version (v{CurrentVersion}).";
                return result;
            }

            var owner = parts[0];
            var repo = parts[1];
            var webLatestUrl = $"https://github.com/{owner}/{repo}/releases/latest";

            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var webClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            ConfigureHeaders(webClient);

            using var headResp = await webClient.GetAsync(webLatestUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            var location = headResp.Headers.Location?.ToString() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(location) || !location.Contains("/releases/tag/", StringComparison.OrdinalIgnoreCase))
            {
                result.IsUpdateAvailable = false;
                result.LatestVersion = CurrentVersion;
                result.StatusMessage = $"You are running the latest version (v{CurrentVersion}).";
                _logger.Info("Updates", $"GitHub redirect check: no newer release yet ({webLatestUrl}).");
                return result;
            }

            var tagIdx = location.LastIndexOf("/releases/tag/", StringComparison.OrdinalIgnoreCase);
            var rawTag = location[(tagIdx + "/releases/tag/".Length)..].Trim('/');
            var latestStr = rawTag.TrimStart('v', 'V');
            result.LatestVersion = latestStr;

            var assetFile = IsPortableInstall
                ? $"SparkRecorder-{latestStr}-Portable-win-x64.zip"
                : $"SparkRecorder-{latestStr}-x64.msi";
            var downloadUrl = $"https://github.com/{owner}/{repo}/releases/download/{rawTag}/{assetFile}";
            result.DownloadUrl = downloadUrl;

            if (Version.TryParse(NormalizeVersion(CurrentVersion), out var currentVer) &&
                Version.TryParse(NormalizeVersion(latestStr), out var latestVer) &&
                latestVer > currentVer)
            {
                result.IsUpdateAvailable = true;
                result.StatusMessage = $"Update available: v{latestStr} (click Download & Install below)";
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
            _logger.Warn("Updates", $"GitHub redirect fallback failed: {ex.Message}");
            result.StatusMessage = $"Spark Recorder v{CurrentVersion} — unable to reach GitHub update server.";
            return result;
        }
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
