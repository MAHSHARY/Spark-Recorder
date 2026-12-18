using System.Diagnostics;
using SparkRecorder.Core.Interfaces;
using SparkRecorder.Core.Models;
using SparkRecorder.Core.Services;

namespace SparkRecorder.Encoder;

public sealed class RecordingOrchestrator : IRecordingOrchestrator
{
    private readonly IScreenCaptureEngine _captureEngine;
    private readonly IAudioCaptureService _audioService;
    private readonly IVideoEncoder _encoder;
    private readonly IRecordingRepository _repository;
    private readonly ILoggerService _logger;

    private readonly Stopwatch _activeStopwatch = new();
    private Timer? _statsTimer;
    private RecordingConfiguration? _activeConfig;
    private RecordingSessionStats _stats = new();
    private long _framesCaptured;
    private long _lastFpsSampleFrames;
    private long _lastFpsSampleTicks;
    private float _sysLevel;
    private float _micLevel;
    private int _targetWidth;
    private int _targetHeight;
    private string _tempWorkingDir = string.Empty;

    public RecordingState State => _stats.State;
    public RecordingSessionStats CurrentStats => _stats;

    public event EventHandler<RecordingSessionStats>? StatsUpdated;
    public event EventHandler<RecordingState>? StateChanged;
    public event EventHandler<RecordingRecord>? RecordingCompleted;
    public event EventHandler<string>? ErrorOccurred;

    public RecordingOrchestrator(
        IScreenCaptureEngine captureEngine,
        IAudioCaptureService audioService,
        IVideoEncoder encoder,
        IRecordingRepository repository,
        ILoggerService logger)
    {
        _captureEngine = captureEngine;
        _audioService = audioService;
        _encoder = encoder;
        _repository = repository;
        _logger = logger;

        _audioService.LevelsUpdated += OnAudioLevelsUpdated;
    }

    private void OnAudioLevelsUpdated(object? sender, AudioLevelSample sample)
    {
        _sysLevel = sample.SystemPeak;
        _micLevel = sample.MicrophonePeak;
    }

    public async Task StartAsync(RecordingConfiguration config, CancellationToken ct = default)
    {
        if (State is RecordingState.Recording or RecordingState.Paused or RecordingState.Preparing)
            return;

        SetState(RecordingState.Preparing);
        _activeConfig = config;
        Interlocked.Exchange(ref _framesCaptured, 0);
        _lastFpsSampleFrames = 0;
        _lastFpsSampleTicks = Stopwatch.GetTimestamp();

        try
        {
            _tempWorkingDir = Path.Combine(SparkFormatters.GetAppDataDirectory(), "Temp", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempWorkingDir);

            CaptureRect bounds = default;
            if (!config.AudioOnly)
            {
                bounds = _captureEngine.ResolveCaptureBounds(config);
                var effectivePreset = config.Mode is RecordingMode.SelectArea or RecordingMode.CustomRegion or RecordingMode.SpecificWindow or RecordingMode.ApplicationWindow
                    ? VideoResolutionPreset.Original
                    : config.ResolutionPreset;
                var (tw, th) = SparkFormatters.GetTargetResolution(effectivePreset, bounds.Width, bounds.Height);
                _targetWidth = tw;
                _targetHeight = th;
            }
            else
            {
                _targetWidth = 0;
                _targetHeight = 0;
            }

            await _encoder.StartAsync(config, bounds.Width, bounds.Height, ct);

            _audioService.MicrophoneVolume = config.MicrophoneVolume;
            await _audioService.StartRecordingAsync(
                config.AudioMode,
                config.SystemAudioDeviceId,
                config.MicrophoneDeviceId,
                config.OutputMonitorDeviceId,
                config.SeparateAudioTracks,
                config.EnableMicrophoneMonitoring,
                _tempWorkingDir,
                ct);

            if (!config.AudioOnly)
            {
                await _captureEngine.StartAsync(config, async frame =>
                {
                    Interlocked.Increment(ref _framesCaptured);
                    await _encoder.WriteFrameAsync(frame, CancellationToken.None);
                }, ct);
            }

            _activeStopwatch.Restart();
            _stats = new RecordingSessionStats
            {
                State = RecordingState.Recording,
                Width = _targetWidth,
                Height = _targetHeight,
                ActiveEncoderName = _encoder.ActiveEncoderName,
                ActiveBackendName = config.AudioOnly ? "WASAPI Audio Only" : _captureEngine.ActiveBackendName,
                IsSystemAudioActive = config.AudioMode is AudioCaptureMode.SystemAudio or AudioCaptureMode.SystemAndMicrophone,
                IsMicrophoneActive = config.AudioMode is AudioCaptureMode.Microphone or AudioCaptureMode.SystemAndMicrophone,
                IsSystemAudioMuted = _audioService.IsSystemMuted,
                IsMicrophoneMuted = _audioService.IsMicrophoneMuted
            };

            SetState(RecordingState.Recording);
            StartStatsTimer();
            _logger.Info("Orchestrator", $"Recording started ({_stats.ActiveBackendName} -> {_stats.ActiveEncoderName})");
        }
        catch (Exception ex)
        {
            _logger.Error("Orchestrator", "Failed to start recording.", ex);
            _stats.LastError = ex.Message;
            await SafeAbortCleanupAsync();
            SetState(RecordingState.Error);
            ErrorOccurred?.Invoke(this, ex.Message);
            SetState(RecordingState.Idle);
            throw;
        }
    }

    public void Pause()
    {
        if (State != RecordingState.Recording) return;
        _activeStopwatch.Stop();
        _captureEngine.Pause();
        _audioService.Pause();
        SetState(RecordingState.Paused);
        PublishStats();
        _logger.Info("Orchestrator", "Recording paused.");
    }

    public void Resume()
    {
        if (State != RecordingState.Paused) return;
        _captureEngine.Resume();
        _audioService.Resume();
        _activeStopwatch.Start();
        SetState(RecordingState.Recording);
        PublishStats();
        _logger.Info("Orchestrator", "Recording resumed.");
    }

    public async Task<RecordingRecord?> StopAsync(CancellationToken ct = default)
    {
        if (State is RecordingState.Idle or RecordingState.Finalizing)
            return null;

        SetState(RecordingState.Finalizing);
        StopStatsTimer();
        _activeStopwatch.Stop();
        var elapsed = _activeStopwatch.Elapsed;

        try
        {
            await _captureEngine.StopAsync();
            var audioFiles = await _audioService.StopRecordingAsync();
            var outputPath = await _encoder.FinalizeAsync(audioFiles, ct);

            var fileInfo = File.Exists(outputPath) ? new FileInfo(outputPath) : null;
            var meta = fileInfo is not null ? await _encoder.ProbeVideoAsync(outputPath, ct) : null;

            var thumbDir = Path.Combine(SparkFormatters.GetAppDataDirectory(), "Thumbnails");
            Directory.CreateDirectory(thumbDir);
            var id = Guid.NewGuid().ToString("N");
            string? thumbPath = null;
            if (!(_activeConfig?.AudioOnly ?? false) && File.Exists(outputPath))
            {
                thumbPath = await _encoder.GenerateThumbnailAsync(outputPath, Path.Combine(thumbDir, $"{id}.jpg"), ct);
            }

            var record = new RecordingRecord
            {
                Id = id,
                Name = Path.GetFileNameWithoutExtension(outputPath),
                FilePath = outputPath,
                ThumbnailPath = thumbPath ?? string.Empty,
                DurationMs = (long)(meta is not null && meta.Duration > TimeSpan.Zero ? meta.Duration.TotalMilliseconds : elapsed.TotalMilliseconds),
                Width = meta?.Width > 0 ? meta.Width : _targetWidth,
                Height = meta?.Height > 0 ? meta.Height : _targetHeight,
                Fps = _activeConfig?.AudioOnly == true ? 0 : (_activeConfig?.Fps ?? 60),
                FileSizeBytes = fileInfo?.Length ?? 0,
                Format = _activeConfig?.AudioOnly == true ? "M4A" : (_activeConfig?.Format.ToString().ToUpperInvariant() ?? "MP4"),
                Codec = _activeConfig?.AudioOnly == true ? "AAC" : (_activeConfig?.Codec.ToString().ToUpperInvariant() ?? "H264"),
                Mode = _activeConfig?.AudioOnly == true ? "AudioOnly" : (_activeConfig?.Mode.ToString() ?? "FullScreen"),
                CreatedAtUtc = DateTime.UtcNow
            };

            await _repository.AddAsync(record, ct);
            CleanupTempDir();

            _stats.OutputFilePath = outputPath;
            _stats.Elapsed = TimeSpan.Zero;
            _stats.CurrentFps = 0;
            _stats.EstimatedFileSizeBytes = 0;
            SetState(RecordingState.Idle);
            RecordingCompleted?.Invoke(this, record);
            _logger.Info("Orchestrator", $"Recording saved: {outputPath} ({SparkFormatters.FormatFileSize(record.FileSizeBytes)})");
            return record;
        }
        catch (Exception ex)
        {
            _logger.Error("Orchestrator", "Error finalizing recording.", ex);
            _stats.LastError = ex.Message;
            _stats.Elapsed = TimeSpan.Zero;
            _stats.CurrentFps = 0;
            CleanupTempDir();
            SetState(RecordingState.Idle);
            ErrorOccurred?.Invoke(this, $"Recording finalization error: {ex.Message}");
            return null;
        }
    }

    public void ToggleSystemMute()
    {
        _audioService.IsSystemMuted = !_audioService.IsSystemMuted;
        _stats.IsSystemAudioMuted = _audioService.IsSystemMuted;
        PublishStats();
    }

    public void ToggleMicrophoneMute()
    {
        _audioService.IsMicrophoneMuted = !_audioService.IsMicrophoneMuted;
        _stats.IsMicrophoneMuted = _audioService.IsMicrophoneMuted;
        PublishStats();
    }

    private void StartStatsTimer()
    {
        StopStatsTimer();
        _statsTimer = new Timer(_ => PublishStats(), null, 100, 100);
    }

    private void StopStatsTimer()
    {
        _statsTimer?.Dispose();
        _statsTimer = null;
    }

    private void PublishStats()
    {
        var nowTicks = Stopwatch.GetTimestamp();
        var frames = Interlocked.Read(ref _framesCaptured);
        var dtSeconds = (nowTicks - _lastFpsSampleTicks) / (double)Stopwatch.Frequency;
        if (dtSeconds >= 0.4)
        {
            _stats.CurrentFps = Math.Round((frames - _lastFpsSampleFrames) / dtSeconds, 1);
            _lastFpsSampleFrames = frames;
            _lastFpsSampleTicks = nowTicks;
        }

        _stats.Elapsed = _activeStopwatch.Elapsed;
        _stats.FramesCaptured = frames;
        _stats.FramesDropped = Math.Max(0, frames - _encoder.EncodedFrames);
        _stats.EstimatedFileSizeBytes = _encoder.EstimatedOutputBytes;
        _stats.IsSystemAudioMuted = _audioService.IsSystemMuted;
        _stats.IsMicrophoneMuted = _audioService.IsMicrophoneMuted;
        _stats.SystemAudioLevel = _sysLevel;
        _stats.MicrophoneLevel = _micLevel;

        StatsUpdated?.Invoke(this, _stats);
    }

    private void SetState(RecordingState newState)
    {
        _stats.State = newState;
        StateChanged?.Invoke(this, newState);
    }

    private async Task SafeAbortCleanupAsync()
    {
        StopStatsTimer();
        _activeStopwatch.Stop();
        try { await _captureEngine.StopAsync(); } catch { }
        try { await _audioService.StopRecordingAsync(); } catch { }
        CleanupTempDir();
    }

    private void CleanupTempDir()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_tempWorkingDir) && Directory.Exists(_tempWorkingDir))
                Directory.Delete(_tempWorkingDir, recursive: true);
        }
        catch { }
    }

    public void Dispose()
    {
        _audioService.LevelsUpdated -= OnAudioLevelsUpdated;
        StopStatsTimer();
    }
}
