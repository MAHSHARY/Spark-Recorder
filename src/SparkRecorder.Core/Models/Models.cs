using System.Buffers;

namespace SparkRecorder.Core.Models;

public readonly record struct CaptureRect(int X, int Y, int Width, int Height)
{
    public bool IsValid => Width > 0 && Height > 0;
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public CaptureRect EnsureEvenDimensions()
    {
        var w = Math.Max(2, Width & ~1);
        var h = Math.Max(2, Height & ~1);
        return new CaptureRect(X, Y, w, h);
    }

    public override string ToString() => $"{Width}x{Height} @ ({X}, {Y})";
}

public sealed class DisplayInfo
{
    public string DeviceName { get; set; } = string.Empty;
    public string FriendlyName { get; set; } = string.Empty;
    public nint MonitorHandle { get; set; }
    public int Index { get; set; }
    public CaptureRect Bounds { get; set; }
    public bool IsPrimary { get; set; }
    public double DpiScale { get; set; } = 1.0;
    public int RefreshRateHz { get; set; } = 60;

    public string DisplayLabel =>
        $"{(IsPrimary ? "Primary • " : "")}Display {Index + 1}: {Bounds.Width}×{Bounds.Height} ({RefreshRateHz}Hz)";
}

public sealed class WindowInfo
{
    public nint Handle { get; set; }
    public string Title { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public int ProcessId { get; set; }
    public CaptureRect Bounds { get; set; }
    public bool IsMinimized { get; set; }

    public string DisplayLabel =>
        string.IsNullOrWhiteSpace(ProcessName) ? Title : $"{Title} ({ProcessName})";
}

public sealed class AudioDeviceInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsDefault { get; set; }
    public bool IsCapture { get; set; }
    public int Channels { get; set; } = 2;
    public int SampleRate { get; set; } = 48000;

    public string DisplayLabel => IsDefault ? $"{Name} (Default)" : Name;
}

public sealed class WebcamDeviceInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsDefault { get; set; }
}

public sealed class HotkeyBinding
{
    public string ActionName { get; set; } = string.Empty;
    public uint VirtualKey { get; set; }
    public uint Modifiers { get; set; } // Win32 MOD_ALT=1, MOD_CONTROL=2, MOD_SHIFT=4, MOD_WIN=8
    public string DisplayText { get; set; } = string.Empty;
}

public sealed class WebcamOverlaySettings
{
    public bool Enabled { get; set; }
    public string? DeviceId { get; set; }
    public WebcamShape Shape { get; set; } = WebcamShape.RoundedRectangle;
    public WebcamCorner Position { get; set; } = WebcamCorner.BottomRight;
    public int CustomX { get; set; } = 40;
    public int CustomY { get; set; } = 40;
    public int Width { get; set; } = 260;
    public int Height { get; set; } = 195;
    public int BorderThickness { get; set; } = 3;
    public string BorderColorHex { get; set; } = "#3B82F6";
    public bool MirrorHorizontal { get; set; } = true;
}

public sealed class RecordingConfiguration
{
    public RecordingMode Mode { get; set; } = RecordingMode.FullScreen;
    public CaptureBackendPreference BackendPreference { get; set; } = CaptureBackendPreference.Auto;
    public int MonitorIndex { get; set; }
    public nint TargetMonitorHandle { get; set; }
    public nint TargetWindowHandle { get; set; }
    public string TargetWindowTitle { get; set; } = string.Empty;
    public CaptureRect CustomRegion { get; set; } = new(100, 100, 1280, 720);

    public VideoResolutionPreset ResolutionPreset { get; set; } = VideoResolutionPreset.P1080;
    public int Fps { get; set; } = 60;
    public VideoContainerFormat Format { get; set; } = VideoContainerFormat.Mp4;
    public VideoCodec Codec { get; set; } = VideoCodec.H264;
    public QualityPreset Quality { get; set; } = QualityPreset.High;
    public int CustomBitrateKbps { get; set; } = 8000;
    public HardwareEncoderType PreferredHardwareEncoder { get; set; } = HardwareEncoderType.Auto;

    public AudioCaptureMode AudioMode { get; set; } = AudioCaptureMode.SystemAndMicrophone;
    public string? SystemAudioDeviceId { get; set; }
    public string? MicrophoneDeviceId { get; set; }
    public string? OutputMonitorDeviceId { get; set; }
    public float MicrophoneVolume { get; set; } = 1.0f;
    public int AudioBitrateKbps { get; set; } = 192;
    public bool SeparateAudioTracks { get; set; } = true;
    public bool EnableMicrophoneMonitoring { get; set; }
    public bool CaptureCursor { get; set; } = true;
    public bool ExcludeControlBarFromCapture { get; set; } = true;

    public WebcamOverlaySettings Webcam { get; set; } = new();

    public string OutputDirectory { get; set; } = string.Empty;
    public string FileNameTemplate { get; set; } = "Spark_{yyyy-MM-dd}_{HH-mm-ss}";
    public string? ExplicitOutputPath { get; set; }
    public bool AudioOnly { get; set; }
}

public sealed class RecordingSessionStats
{
    public RecordingState State { get; set; } = RecordingState.Idle;
    public TimeSpan Elapsed { get; set; }
    public double CurrentFps { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public long EstimatedFileSizeBytes { get; set; }
    public long FramesCaptured { get; set; }
    public long FramesDropped { get; set; }
    public bool IsSystemAudioActive { get; set; }
    public bool IsSystemAudioMuted { get; set; }
    public bool IsMicrophoneActive { get; set; }
    public bool IsMicrophoneMuted { get; set; }
    public float SystemAudioLevel { get; set; }
    public float MicrophoneLevel { get; set; }
    public string ActiveEncoderName { get; set; } = string.Empty;
    public string ActiveBackendName { get; set; } = string.Empty;
    public string OutputFilePath { get; set; } = string.Empty;
    public string? LastError { get; set; }
}

public sealed class RecordingRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string ThumbnailPath { get; set; } = string.Empty;
    public long DurationMs { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int Fps { get; set; }
    public long FileSizeBytes { get; set; }
    public string Format { get; set; } = "MP4";
    public string Codec { get; set; } = "H.264";
    public string Mode { get; set; } = "FullScreen";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public TimeSpan Duration => TimeSpan.FromMilliseconds(DurationMs);
    public string ResolutionText => Width > 0 && Height > 0 ? $"{Width}×{Height}" : "Audio Only";
}

public sealed class RecordingLibraryStats
{
    public int TotalRecordings { get; set; }
    public TimeSpan TotalDuration { get; set; }
    public long TotalSizeBytes { get; set; }
    public DateTime? LastRecordingUtc { get; set; }
}

public sealed class StorageInfo
{
    public string DriveName { get; set; } = string.Empty;
    public string DirectoryPath { get; set; } = string.Empty;
    public long TotalBytes { get; set; }
    public long FreeBytes { get; set; }
    public long RecordingsBytes { get; set; }
    public double UsedPercentage => TotalBytes > 0 ? (double)(TotalBytes - FreeBytes) / TotalBytes * 100.0 : 0;
}

public readonly record struct AudioLevelSample(float SystemPeak, float MicrophonePeak, bool SystemMuted, bool MicrophoneMuted);

public sealed class EncoderCapability
{
    public HardwareEncoderType Type { get; set; }
    public VideoCodec Codec { get; set; }
    public string FfmpegEncoderName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool IsHardwareAccelerated { get; set; }
    public bool IsAvailable { get; set; }
}

public sealed class VideoMetadata
{
    public string FilePath { get; set; } = string.Empty;
    public TimeSpan Duration { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Fps { get; set; }
    public long FileSizeBytes { get; set; }
    public string VideoCodec { get; set; } = string.Empty;
    public string AudioCodec { get; set; } = string.Empty;
    public int AudioStreamCount { get; set; }
}

public sealed class ScreenshotResult
{
    public string FilePath { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
    public ScreenshotFormat Format { get; set; }
    public DateTime CapturedAtUtc { get; set; } = DateTime.UtcNow;
    public byte[]? PngPreviewBytes { get; set; }
}

public sealed class AppSettings
{
    // General
    public bool LaunchAtStartup { get; set; }
    public bool MinimizeToSystemTray { get; set; } = true;
    public bool StartRecordingOnLaunch { get; set; }
    public bool ShowNotifications { get; set; } = true;
    public bool ExcludeControlBarFromCapture { get; set; } = true;

    // Recording Defaults
    public RecordingMode DefaultRecordingMode { get; set; } = RecordingMode.FullScreen;
    public CaptureBackendPreference DefaultCaptureBackend { get; set; } = CaptureBackendPreference.Auto;
    public VideoResolutionPreset DefaultResolution { get; set; } = VideoResolutionPreset.P1080;
    public int DefaultFps { get; set; } = 60;
    public VideoContainerFormat DefaultFormat { get; set; } = VideoContainerFormat.Mp4;
    public VideoCodec DefaultCodec { get; set; } = VideoCodec.H264;
    public QualityPreset DefaultQuality { get; set; } = QualityPreset.High;
    public int CustomBitrateKbps { get; set; } = 8000;
    public HardwareEncoderType PreferredHardwareEncoder { get; set; } = HardwareEncoderType.Auto;
    public string OutputDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Spark Recorder");
    public string ScreenshotDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Spark Recorder");
    public string FileNameTemplate { get; set; } = "Spark_{yyyy-MM-dd}_{HH-mm-ss}";

    // Audio
    public AudioCaptureMode DefaultAudioMode { get; set; } = AudioCaptureMode.SystemAndMicrophone;
    public string? DefaultMicrophoneId { get; set; }
    public string? DefaultSystemAudioId { get; set; }
    public string? DefaultOutputMonitorId { get; set; }
    public float MicrophoneVolume { get; set; } = 1.0f;
    public int AudioQualityBitrateKbps { get; set; } = 192;
    public bool SeparateAudioTracks { get; set; } = true;
    public bool EnableMicrophoneMonitoring { get; set; }

    // Webcam
    public WebcamOverlaySettings Webcam { get; set; } = new();

    // Appearance
    public AppThemeMode Theme { get; set; } = AppThemeMode.Dark;
    public string AccentColorHex { get; set; } = "#2563EB";
    public string SecondaryAccentHex { get; set; } = "#7C3AED";

    // Global Hotkeys (Win32 VK_F9=0x78, VK_F10=0x79, VK_F11=0x7A)
    public HotkeyBinding StartStopHotkey { get; set; } = new()
    {
        ActionName = "StartStop",
        VirtualKey = 0x78,
        Modifiers = 0,
        DisplayText = "F9"
    };

    public HotkeyBinding PauseResumeHotkey { get; set; } = new()
    {
        ActionName = "PauseResume",
        VirtualKey = 0x79,
        Modifiers = 0,
        DisplayText = "F10"
    };

    public HotkeyBinding ScreenshotHotkey { get; set; } = new()
    {
        ActionName = "Screenshot",
        VirtualKey = 0x7A,
        Modifiers = 0,
        DisplayText = "F11"
    };

    // Updates (GitHub Releases API for MAHSHARY/Spark-Recorder)
    public string UpdateManifestUrl { get; set; } = "https://api.github.com/repos/MAHSHARY/Spark-Recorder/releases/latest";
    public bool AutoCheckForUpdates { get; set; } = true;
}

public sealed class UpdateCheckResult
{
    public bool IsUpdateAvailable { get; set; }
    public string CurrentVersion { get; set; } = "1.4.0";
    public string LatestVersion { get; set; } = "1.4.0";
    public string ReleaseNotes { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
    public string StatusMessage { get; set; } = string.Empty;
}

public sealed class PooledVideoFrame : IDisposable
{
    private byte[]? _buffer;
    private int _disposed;

    public PooledVideoFrame(byte[] buffer, int dataLength, int width, int height, int stride, long timestampTicks)
    {
        _buffer = buffer;
        DataLength = dataLength;
        Width = width;
        Height = height;
        Stride = stride;
        TimestampTicks = timestampTicks;
    }

    public byte[] Buffer => _buffer ?? throw new ObjectDisposedException(nameof(PooledVideoFrame));
    public int DataLength { get; }
    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
    public long TimestampTicks { get; }

    public static PooledVideoFrame Rent(int width, int height, long timestampTicks)
    {
        var stride = width * 4;
        var length = stride * height;
        var buf = ArrayPool<byte>.Shared.Rent(length);
        return new PooledVideoFrame(buf, length, width, height, stride, timestampTicks);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0 && _buffer is not null)
        {
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = null;
        }
    }
}
