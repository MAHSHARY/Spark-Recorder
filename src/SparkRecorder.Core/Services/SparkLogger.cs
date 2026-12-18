using System.Collections.Concurrent;
using System.Text;
using SparkRecorder.Core.Interfaces;
using SparkRecorder.Core.Models;

namespace SparkRecorder.Core.Services;

public sealed class SparkLogger : ILoggerService
{
    private readonly object _fileLock = new();
    private readonly ConcurrentQueue<string> _recent = new();
    private const int MaxBufferedEntries = 500;

    public string LogDirectory { get; }
    public event EventHandler<string>? LogWritten;

    public SparkLogger(string? logDirectory = null)
    {
        LogDirectory = string.IsNullOrWhiteSpace(logDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SparkRecorder",
                "Logs")
            : logDirectory;

        try
        {
            Directory.CreateDirectory(LogDirectory);
        }
        catch
        {
            // Ignore directory creation failure during initialization; fallback safely on write
        }
    }

    public void Debug(string category, string message) => Write(LogLevel.Debug, category, message);
    public void Info(string category, string message) => Write(LogLevel.Info, category, message);
    public void Warn(string category, string message) => Write(LogLevel.Warning, category, message);
    public void Error(string category, string message, Exception? exception = null)
    {
        var full = exception is null ? message : $"{message} | {exception.GetType().Name}: {exception.Message}\n{exception.StackTrace}";
        Write(LogLevel.Error, category, full);
    }

    public IReadOnlyList<string> GetRecentLogs(int maxCount = 200)
    {
        var all = _recent.ToArray();
        return all.Length <= maxCount ? all : all[^maxCount..];
    }

    private void Write(LogLevel level, string category, string message)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level,-7}] [{category}] {message}";
        _recent.Enqueue(line);
        while (_recent.Count > MaxBufferedEntries)
            _recent.TryDequeue(out _);

        try
        {
            var logFile = Path.Combine(LogDirectory, $"spark_{DateTime.Now:yyyy-MM-dd}.log");
            lock (_fileLock)
            {
                Directory.CreateDirectory(LogDirectory);
                File.AppendAllText(logFile, line + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch
        {
            // Never crash application due to file log I/O failure
        }

        LogWritten?.Invoke(this, line);
    }
}

public static class SparkFormatters
{
    public static string FormatFileSize(long bytes)
    {
        if (bytes < 0) bytes = 0;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var index = 0;
        while (value >= 1024.0 && index < units.Length - 1)
        {
            value /= 1024.0;
            index++;
        }
        return index == 0 ? $"{bytes} B" : $"{value:0.##} {units[index]}";
    }

    public static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}"
            : $"{duration.Minutes:00}:{duration.Seconds:00}";
    }

    public static string GetContainerExtension(VideoContainerFormat format) => format switch
    {
        VideoContainerFormat.Mp4 => ".mp4",
        VideoContainerFormat.Mkv => ".mkv",
        VideoContainerFormat.Mov => ".mov",
        VideoContainerFormat.Avi => ".avi",
        _ => ".mp4"
    };

    public static string GetScreenshotExtension(ScreenshotFormat format) => format switch
    {
        ScreenshotFormat.Png => ".png",
        ScreenshotFormat.Jpg => ".jpg",
        ScreenshotFormat.Bmp => ".bmp",
        _ => ".png"
    };

    public static (int Width, int Height) GetTargetResolution(VideoResolutionPreset preset, int sourceWidth, int sourceHeight)
    {
        var (w, h) = preset switch
        {
            VideoResolutionPreset.P480 => (854, 480),
            VideoResolutionPreset.P720 => (1280, 720),
            VideoResolutionPreset.P1080 => (1920, 1080),
            VideoResolutionPreset.P1440 => (2560, 1440),
            VideoResolutionPreset.Uhd4K => (3840, 2160),
            _ => (sourceWidth, sourceHeight)
        };

        // Ensure even dimensions for YUV420p encoders
        w = Math.Max(2, w & ~1);
        h = Math.Max(2, h & ~1);
        return (w, h);
    }

    public static int GetDefaultBitrateKbps(QualityPreset quality, int height, int fps, int customKbps)
    {
        if (quality == QualityPreset.Custom)
            return Math.Clamp(customKbps, 500, 100000);

        var scale = Math.Max(0.4, (height / 1080.0) * (fps >= 60 ? 1.35 : 1.0));
        var baseKbps = quality switch
        {
            QualityPreset.Low => 2500,
            QualityPreset.Medium => 5000,
            QualityPreset.High => 9000,
            QualityPreset.Ultra => 16000,
            _ => 8000
        };
        return (int)Math.Clamp(baseKbps * scale, 800, 80000);
    }

    public static string ExpandFileNameTemplate(string template, RecordingMode mode, DateTime? timestamp = null)
    {
        var now = timestamp ?? DateTime.Now;
        var raw = string.IsNullOrWhiteSpace(template) ? "Spark_{yyyy-MM-dd}_{HH-mm-ss}" : template;
        raw = raw
            .Replace("{yyyy}", now.ToString("yyyy"))
            .Replace("{MM}", now.ToString("MM"))
            .Replace("{dd}", now.ToString("dd"))
            .Replace("{HH}", now.ToString("HH"))
            .Replace("{mm}", now.ToString("mm"))
            .Replace("{ss}", now.ToString("ss"))
            .Replace("{yyyy-MM-dd}", now.ToString("yyyy-MM-dd"))
            .Replace("{HH-mm-ss}", now.ToString("HH-mm-ss"))
            .Replace("{mode}", mode.ToString());

        foreach (var ch in Path.GetInvalidFileNameChars())
            raw = raw.Replace(ch, '_');

        return string.IsNullOrWhiteSpace(raw) ? $"Spark_{now:yyyy-MM-dd_HH-mm-ss}" : raw.Trim();
    }

    public static string GetAppDataDirectory()
    {
        // Support portable mode if a "portable.marker" file exists next to executable
        var portableMarker = Path.Combine(AppContext.BaseDirectory, "portable.marker");
        if (File.Exists(portableMarker))
        {
            var portableDir = Path.Combine(AppContext.BaseDirectory, "Data");
            Directory.CreateDirectory(portableDir);
            return portableDir;
        }

        var localDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SparkRecorder");
        Directory.CreateDirectory(localDir);
        return localDir;
    }
}
