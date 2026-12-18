using SparkRecorder.Core.Models;

namespace SparkRecorder.Core.Interfaces;

public interface ILoggerService
{
    string LogDirectory { get; }
    event EventHandler<string>? LogWritten;
    void Debug(string category, string message);
    void Info(string category, string message);
    void Warn(string category, string message);
    void Error(string category, string message, Exception? exception = null);
    IReadOnlyList<string> GetRecentLogs(int maxCount = 200);
}

public interface ISettingsService
{
    string DatabasePath { get; }
    AppSettings Current { get; }
    event EventHandler<AppSettings>? SettingsChanged;
    Task<AppSettings> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(AppSettings settings, CancellationToken ct = default);
    void ApplyStartupRegistration(bool enabled, string executablePath);
}

public interface IRecordingRepository
{
    Task InitializeAsync(CancellationToken ct = default);
    Task AddAsync(RecordingRecord record, CancellationToken ct = default);
    Task<IReadOnlyList<RecordingRecord>> QueryAsync(
        string? searchQuery = null,
        RecordingSortField sort = RecordingSortField.DateDescending,
        CancellationToken ct = default);
    Task<RecordingRecord?> GetByIdAsync(string id, CancellationToken ct = default);
    Task<bool> RenameAsync(string id, string newName, bool renameFileOnDisk = true, CancellationToken ct = default);
    Task<bool> DeleteAsync(string id, bool deleteFileOnDisk = true, CancellationToken ct = default);
    Task<RecordingLibraryStats> GetStatsAsync(CancellationToken ct = default);
    StorageInfo GetStorageInfo(string outputDirectory);
}

public interface IScreenCaptureBackend : IDisposable
{
    string Name { get; }
    bool IsSupported { get; }
    Task InitializeAsync(RecordingConfiguration config, CaptureRect captureBounds, CancellationToken ct = default);
    Task<PooledVideoFrame?> CaptureFrameAsync(CancellationToken ct = default);
    void Stop();
}

public interface IScreenCaptureEngine : IDisposable
{
    IReadOnlyList<DisplayInfo> GetDisplays();
    IReadOnlyList<WindowInfo> GetWindows();
    CaptureRect ResolveCaptureBounds(RecordingConfiguration config);
    string ActiveBackendName { get; }
    Task StartAsync(
        RecordingConfiguration config,
        Func<PooledVideoFrame, ValueTask> onFrameCaptured,
        CancellationToken ct = default);
    void Pause();
    void Resume();
    Task StopAsync();
}

public interface IWebcamCaptureService : IDisposable
{
    Task<IReadOnlyList<WebcamDeviceInfo>> GetDevicesAsync(CancellationToken ct = default);
    bool IsRunning { get; }
    event EventHandler<PooledVideoFrame>? FrameArrived;
    Task StartAsync(string? deviceId, int width = 640, int height = 480, CancellationToken ct = default);
    Task StopAsync();
}

public interface IAudioCaptureService : IDisposable
{
    IReadOnlyList<AudioDeviceInfo> GetCaptureDevices();
    IReadOnlyList<AudioDeviceInfo> GetRenderDevices();
    bool IsSystemMuted { get; set; }
    bool IsMicrophoneMuted { get; set; }
    float MicrophoneVolume { get; set; }
    bool IsMonitoringEnabled { get; set; }
    event EventHandler<AudioLevelSample>? LevelsUpdated;
    Task StartMonitoringPreviewAsync(string? systemDeviceId, string? micDeviceId, string? outputDeviceId, bool monitorMic, CancellationToken ct = default);
    Task StopMonitoringPreviewAsync();
    Task StartRecordingAsync(
        AudioCaptureMode mode,
        string? systemDeviceId,
        string? micDeviceId,
        string? outputDeviceId,
        bool separateTracks,
        bool monitorMic,
        string workingDirectory,
        CancellationToken ct = default);
    void Pause();
    void Resume();
    Task<IReadOnlyList<string>> StopRecordingAsync();
}

public interface IFfmpegLocator
{
    string? FindFfmpegPath();
    string? FindFfprobePath();
    bool IsAvailable { get; }
}

public interface IHardwareEncoderDetector
{
    Task<IReadOnlyList<EncoderCapability>> DetectCapabilitiesAsync(bool forceRefresh = false, CancellationToken ct = default);
    Task<EncoderCapability> SelectBestEncoderAsync(VideoCodec codec, HardwareEncoderType preference, CancellationToken ct = default);
}

public interface IVideoEncoder : IDisposable
{
    string ActiveEncoderName { get; }
    long EstimatedOutputBytes { get; }
    long EncodedFrames { get; }
    Task StartAsync(RecordingConfiguration config, int sourceWidth, int sourceHeight, CancellationToken ct = default);
    ValueTask WriteFrameAsync(PooledVideoFrame frame, CancellationToken ct = default);
    Task<string> FinalizeAsync(IReadOnlyList<string> audioTrackFiles, CancellationToken ct = default);
    Task<string?> GenerateThumbnailAsync(string videoPath, string thumbnailOutputPath, CancellationToken ct = default);
    Task<VideoMetadata?> ProbeVideoAsync(string videoPath, CancellationToken ct = default);
}

public interface IScreenshotService
{
    Task<ScreenshotResult> CaptureAsync(
        ScreenshotMode mode,
        ScreenshotFormat format,
        string outputDirectory,
        CaptureRect? customRegion = null,
        int monitorIndex = 0,
        CancellationToken ct = default);
    Task<string> SaveAsAsync(byte[] pngBytes, string destinationPath, ScreenshotFormat format, CancellationToken ct = default);
}

public interface IVideoToolsService
{
    Task<string> TrimAsync(string inputPath, string outputPath, TimeSpan start, TimeSpan end, bool streamCopy, IProgress<double>? progress = null, CancellationToken ct = default);
    Task<string> CropAsync(string inputPath, string outputPath, CaptureRect cropRect, IProgress<double>? progress = null, CancellationToken ct = default);
    Task<string> ExtractAudioAsync(string inputPath, string outputPath, AudioExtractFormat format, int bitrateKbps = 192, IProgress<double>? progress = null, CancellationToken ct = default);
    Task<string> ConvertFormatAsync(string inputPath, string outputPath, VideoContainerFormat targetFormat, VideoCodec codec, IProgress<double>? progress = null, CancellationToken ct = default);
    Task<string> CompressVideoAsync(string inputPath, string outputPath, int crf, int? targetMaxHeight = null, IProgress<double>? progress = null, CancellationToken ct = default);
    Task<string> MergeVideosAsync(IReadOnlyList<string> inputPaths, string outputPath, IProgress<double>? progress = null, CancellationToken ct = default);
}

public interface IRecordingOrchestrator : IDisposable
{
    RecordingState State { get; }
    RecordingSessionStats CurrentStats { get; }
    event EventHandler<RecordingSessionStats>? StatsUpdated;
    event EventHandler<RecordingState>? StateChanged;
    event EventHandler<RecordingRecord>? RecordingCompleted;
    event EventHandler<string>? ErrorOccurred;

    Task StartAsync(RecordingConfiguration config, CancellationToken ct = default);
    void Pause();
    void Resume();
    Task<RecordingRecord?> StopAsync(CancellationToken ct = default);
    void ToggleSystemMute();
    void ToggleMicrophoneMute();
}

public interface IUpdateService
{
    string CurrentVersion { get; }
    Task<UpdateCheckResult> CheckForUpdatesAsync(string manifestUrl, CancellationToken ct = default);
    Task<string> DownloadUpdateAsync(string downloadUrl, string targetVersion, IProgress<double>? progress = null, CancellationToken ct = default);
    bool LaunchMsiInstaller(string msiPath, out string? errorMessage);
}
