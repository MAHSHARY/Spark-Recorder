using SparkRecorder.Core.Interfaces;

namespace SparkRecorder.Encoder;

public sealed class FfmpegLocator : IFfmpegLocator
{
    private string? _cachedFfmpeg;
    private string? _cachedFfprobe;

    public bool IsAvailable => !string.IsNullOrWhiteSpace(FindFfmpegPath());

    public string? FindFfmpegPath()
    {
        if (!string.IsNullOrWhiteSpace(_cachedFfmpeg) && File.Exists(_cachedFfmpeg))
            return _cachedFfmpeg;

        _cachedFfmpeg = LocateExecutable("ffmpeg.exe");
        return _cachedFfmpeg;
    }

    public string? FindFfprobePath()
    {
        if (!string.IsNullOrWhiteSpace(_cachedFfprobe) && File.Exists(_cachedFfprobe))
            return _cachedFfprobe;

        // Check sibling of ffmpeg.exe first
        var ffmpeg = FindFfmpegPath();
        if (!string.IsNullOrWhiteSpace(ffmpeg))
        {
            var sibling = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
            if (File.Exists(sibling))
            {
                _cachedFfprobe = sibling;
                return _cachedFfprobe;
            }
        }

        _cachedFfprobe = LocateExecutable("ffprobe.exe");
        return _cachedFfprobe;
    }

    private static string? LocateExecutable(string exeName)
    {
        // 1. Bundled next to application executable
        var baseDir = AppContext.BaseDirectory;
        string[] directCandidates =
        [
            Path.Combine(baseDir, "ffmpeg", exeName),
            Path.Combine(baseDir, exeName),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SparkRecorder", "ffmpeg", exeName),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links", exeName),
            Path.Combine(@"C:\ffmpeg\bin", exeName)
        ];

        foreach (var path in directCandidates)
        {
            if (File.Exists(path)) return path;
        }

        // 2. PATH environment variable (current process + User + Machine registry paths)
        var pathSources = new[]
        {
            Environment.GetEnvironmentVariable("PATH"),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine)
        };

        foreach (var rawPath in pathSources)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) continue;
            foreach (var segment in rawPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var candidate = Path.Combine(segment.Trim(), exeName);
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
        }

        // 3. WinGet Packages directory scan (handles fresh installs before shell restart)
        try
        {
            var wingetPkgs = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WinGet", "Packages");

            if (Directory.Exists(wingetPkgs))
            {
                foreach (var pkgDir in Directory.EnumerateDirectories(wingetPkgs, "*FFmpeg*"))
                {
                    var found = Directory.EnumerateFiles(pkgDir, exeName, SearchOption.AllDirectories).FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(found)) return found;
                }
            }
        }
        catch { }

        return null;
    }
}
