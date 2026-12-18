using NAudio.CoreAudioApi;
using NAudio.Wave;
using SparkRecorder.Core.Interfaces;
using SparkRecorder.Core.Models;

namespace SparkRecorder.Audio;

public sealed class WasapiAudioCaptureService : IAudioCaptureService
{
    private readonly ILoggerService _logger;
    private readonly object _sync = new();

    private WasapiLoopbackCapture? _systemCapture;
    private WasapiOut? _loopbackSilenceKeeper;
    private WasapiCapture? _micCapture;
    private WasapiOut? _monitorOut;
    private BufferedWaveProvider? _monitorBuffer;

    private WaveFileWriter? _systemWriter;
    private WaveFileWriter? _micWriter;
    private string? _systemFilePath;
    private string? _micFilePath;

    private volatile bool _isRecording;
    private volatile bool _isPaused;
    private volatile bool _isPreviewing;
    private volatile float _systemPeak;
    private volatile float _micPeak;
    private Timer? _meterTimer;

    public bool IsSystemMuted { get; set; }
    public bool IsMicrophoneMuted { get; set; }
    public float MicrophoneVolume { get; set; } = 1.0f;
    public bool IsMonitoringEnabled { get; set; }

    public event EventHandler<AudioLevelSample>? LevelsUpdated;

    public WasapiAudioCaptureService(ILoggerService logger)
    {
        _logger = logger;
    }

    public IReadOnlyList<AudioDeviceInfo> GetCaptureDevices() => EnumerateDevices(DataFlow.Capture);

    public IReadOnlyList<AudioDeviceInfo> GetRenderDevices() => EnumerateDevices(DataFlow.Render);

    private IReadOnlyList<AudioDeviceInfo> EnumerateDevices(DataFlow flow)
    {
        var list = new List<AudioDeviceInfo>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            string? defaultId = null;
            try
            {
                using var def = enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia);
                defaultId = def.ID;
            }
            catch { /* No default device */ }

            var devices = enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active);
            foreach (var d in devices)
            {
                using (d)
                {
                    var channels = 2;
                    var sampleRate = 48000;
                    try
                    {
                        var fmt = d.AudioClient.MixFormat;
                        channels = fmt.Channels;
                        sampleRate = fmt.SampleRate;
                    }
                    catch { }

                    list.Add(new AudioDeviceInfo
                    {
                        Id = d.ID,
                        Name = d.FriendlyName,
                        IsDefault = string.Equals(d.ID, defaultId, StringComparison.OrdinalIgnoreCase),
                        IsCapture = flow == DataFlow.Capture,
                        Channels = channels,
                        SampleRate = sampleRate
                    });
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("Audio", $"Failed to enumerate {flow} audio devices: {ex.Message}");
        }

        list.Sort((a, b) =>
        {
            if (a.IsDefault != b.IsDefault) return a.IsDefault ? -1 : 1;
            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        return list;
    }

    public Task StartMonitoringPreviewAsync(
        string? systemDeviceId,
        string? micDeviceId,
        string? outputDeviceId,
        bool monitorMic,
        CancellationToken ct = default)
    {
        if (_isRecording) return Task.CompletedTask;
        StopAllInternal();

        IsMonitoringEnabled = monitorMic;
        _isPreviewing = true;
        StartCaptures(
            AudioCaptureMode.SystemAndMicrophone,
            systemDeviceId,
            micDeviceId,
            outputDeviceId,
            writeToDisk: false,
            workingDirectory: null);

        StartMeterTimer();
        return Task.CompletedTask;
    }

    public Task StopMonitoringPreviewAsync()
    {
        if (_isRecording) return Task.CompletedTask;
        _isPreviewing = false;
        StopAllInternal();
        return Task.CompletedTask;
    }

    public Task StartRecordingAsync(
        AudioCaptureMode mode,
        string? systemDeviceId,
        string? micDeviceId,
        string? outputDeviceId,
        bool separateTracks,
        bool monitorMic,
        string workingDirectory,
        CancellationToken ct = default)
    {
        StopAllInternal();

        if (mode == AudioCaptureMode.None)
            return Task.CompletedTask;

        Directory.CreateDirectory(workingDirectory);
        IsMonitoringEnabled = monitorMic;
        _isRecording = true;
        _isPaused = false;
        _isPreviewing = false;

        StartCaptures(mode, systemDeviceId, micDeviceId, outputDeviceId, writeToDisk: true, workingDirectory);
        StartMeterTimer();
        _logger.Info("Audio", $"Started WASAPI recording mode={mode}, separateTracks={separateTracks}, monitorMic={monitorMic}");
        return Task.CompletedTask;
    }

    private void StartCaptures(
        AudioCaptureMode mode,
        string? systemDeviceId,
        string? micDeviceId,
        string? outputDeviceId,
        bool writeToDisk,
        string? workingDirectory)
    {
        using var enumerator = new MMDeviceEnumerator();

        var wantSystem = mode is AudioCaptureMode.SystemAudio or AudioCaptureMode.SystemAndMicrophone;
        var wantMic = mode is AudioCaptureMode.Microphone or AudioCaptureMode.SystemAndMicrophone;

        if (wantSystem)
        {
            var renderDevice = ResolveDevice(enumerator, DataFlow.Render, systemDeviceId);
            if (renderDevice is not null)
            {
                try
                {
                    // Keep WASAPI loopback clock pumping even when desktop audio is silent
                    try
                    {
                        var silenceFmt = renderDevice.AudioClient.MixFormat;
                        _loopbackSilenceKeeper = new WasapiOut(renderDevice, AudioClientShareMode.Shared, false, 100);
                        _loopbackSilenceKeeper.Init(new SilenceProvider(silenceFmt));
                        _loopbackSilenceKeeper.Play();
                    }
                    catch { /* Optional silence pumper */ }

                    _systemCapture = new WasapiLoopbackCapture(renderDevice);
                    if (writeToDisk && !string.IsNullOrWhiteSpace(workingDirectory))
                    {
                        _systemFilePath = Path.Combine(workingDirectory, $"spark_sys_{Guid.NewGuid():N}.wav");
                        _systemWriter = new WaveFileWriter(_systemFilePath, _systemCapture.WaveFormat);
                    }
                    _systemCapture.DataAvailable += OnSystemDataAvailable;
                    _systemCapture.StartRecording();
                    _logger.Info("Audio", $"System audio capture active: {renderDevice.FriendlyName} ({_systemCapture.WaveFormat.SampleRate}Hz {_systemCapture.WaveFormat.Channels}ch)");
                }
                catch (Exception ex)
                {
                    _logger.Warn("Audio", $"Could not start system loopback capture: {ex.Message}");
                }
            }
        }

        if (wantMic)
        {
            var micDevice = ResolveDevice(enumerator, DataFlow.Capture, micDeviceId);
            if (micDevice is not null)
            {
                try
                {
                    _micCapture = new WasapiCapture(micDevice);
                    if (writeToDisk && !string.IsNullOrWhiteSpace(workingDirectory))
                    {
                        _micFilePath = Path.Combine(workingDirectory, $"spark_mic_{Guid.NewGuid():N}.wav");
                        _micWriter = new WaveFileWriter(_micFilePath, _micCapture.WaveFormat);
                    }

                    // Setup optional real-time mic monitoring to selected playback output
                    var outDevice = ResolveDevice(enumerator, DataFlow.Render, outputDeviceId);
                    if (outDevice is not null)
                    {
                        try
                        {
                            _monitorBuffer = new BufferedWaveProvider(_micCapture.WaveFormat)
                            {
                                DiscardOnBufferOverflow = true,
                                BufferDuration = TimeSpan.FromMilliseconds(250)
                            };
                            _monitorOut = new WasapiOut(outDevice, AudioClientShareMode.Shared, false, 40);
                            _monitorOut.Init(_monitorBuffer);
                            _monitorOut.Play();
                        }
                        catch (Exception ex)
                        {
                            _logger.Debug("Audio", $"Mic monitoring output skipped: {ex.Message}");
                        }
                    }

                    _micCapture.DataAvailable += OnMicDataAvailable;
                    _micCapture.StartRecording();
                    _logger.Info("Audio", $"Microphone capture active: {micDevice.FriendlyName} ({_micCapture.WaveFormat.SampleRate}Hz {_micCapture.WaveFormat.Channels}ch)");
                }
                catch (Exception ex)
                {
                    _logger.Warn("Audio", $"Could not start microphone capture: {ex.Message}");
                }
            }
        }
    }

    private void OnSystemDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0 || _systemCapture is null) return;

        var format = _systemCapture.WaveFormat;
        var buffer = new byte[e.BytesRecorded];
        Buffer.BlockCopy(e.Buffer, 0, buffer, 0, e.BytesRecorded);

        if (IsSystemMuted)
        {
            Array.Clear(buffer, 0, buffer.Length);
            _systemPeak = 0f;
        }
        else
        {
            _systemPeak = ComputePeak(buffer, buffer.Length, format);
        }

        if (_isRecording && !_isPaused)
        {
            lock (_sync)
            {
                _systemWriter?.Write(buffer, 0, buffer.Length);
            }
        }
    }

    private void OnMicDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0 || _micCapture is null) return;

        var format = _micCapture.WaveFormat;
        var buffer = new byte[e.BytesRecorded];
        Buffer.BlockCopy(e.Buffer, 0, buffer, 0, e.BytesRecorded);

        if (IsMicrophoneMuted)
        {
            Array.Clear(buffer, 0, buffer.Length);
            _micPeak = 0f;
        }
        else
        {
            ApplyGain(buffer, buffer.Length, format, MicrophoneVolume);
            _micPeak = ComputePeak(buffer, buffer.Length, format);
        }

        if (IsMonitoringEnabled && !IsMicrophoneMuted && _monitorBuffer is not null)
        {
            _monitorBuffer.AddSamples(buffer, 0, buffer.Length);
        }

        if (_isRecording && !_isPaused)
        {
            lock (_sync)
            {
                _micWriter?.Write(buffer, 0, buffer.Length);
            }
        }
    }

    public void Pause() => _isPaused = true;
    public void Resume() => _isPaused = false;

    public Task<IReadOnlyList<string>> StopRecordingAsync()
    {
        _isRecording = false;
        _isPaused = false;

        var sysPath = _systemFilePath;
        var micPath = _micFilePath;

        StopAllInternal();

        var files = new List<string>();
        if (!string.IsNullOrWhiteSpace(sysPath) && File.Exists(sysPath) && new FileInfo(sysPath).Length > 44)
            files.Add(sysPath);
        if (!string.IsNullOrWhiteSpace(micPath) && File.Exists(micPath) && new FileInfo(micPath).Length > 44)
            files.Add(micPath);

        _logger.Info("Audio", $"Stopped audio recording; produced {files.Count} track file(s).");
        return Task.FromResult<IReadOnlyList<string>>(files);
    }

    private void StartMeterTimer()
    {
        _meterTimer?.Dispose();
        _meterTimer = new Timer(_ =>
        {
            if (!_isRecording && !_isPreviewing) return;
            LevelsUpdated?.Invoke(this, new AudioLevelSample(
                IsSystemMuted ? 0f : _systemPeak,
                IsMicrophoneMuted ? 0f : _micPeak,
                IsSystemMuted,
                IsMicrophoneMuted));
            // Smooth decay when no audio packets arrive
            _systemPeak *= 0.72f;
            _micPeak *= 0.72f;
        }, null, 33, 33);
    }

    private void StopAllInternal()
    {
        _meterTimer?.Dispose();
        _meterTimer = null;

        if (_systemCapture is not null)
        {
            _systemCapture.DataAvailable -= OnSystemDataAvailable;
            try { _systemCapture.StopRecording(); } catch { }
            _systemCapture.Dispose();
            _systemCapture = null;
        }

        if (_loopbackSilenceKeeper is not null)
        {
            try { _loopbackSilenceKeeper.Stop(); } catch { }
            _loopbackSilenceKeeper.Dispose();
            _loopbackSilenceKeeper = null;
        }

        if (_micCapture is not null)
        {
            _micCapture.DataAvailable -= OnMicDataAvailable;
            try { _micCapture.StopRecording(); } catch { }
            _micCapture.Dispose();
            _micCapture = null;
        }

        if (_monitorOut is not null)
        {
            try { _monitorOut.Stop(); } catch { }
            _monitorOut.Dispose();
            _monitorOut = null;
        }
        _monitorBuffer = null;

        lock (_sync)
        {
            _systemWriter?.Flush();
            _systemWriter?.Dispose();
            _systemWriter = null;

            _micWriter?.Flush();
            _micWriter?.Dispose();
            _micWriter = null;
        }

        _systemFilePath = null;
        _micFilePath = null;
        _systemPeak = 0f;
        _micPeak = 0f;
    }

    private static MMDevice? ResolveDevice(MMDeviceEnumerator enumerator, DataFlow flow, string? deviceId)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(deviceId))
            {
                try { return enumerator.GetDevice(deviceId); }
                catch { /* Fall back to default */ }
            }
            return enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia);
        }
        catch
        {
            return null;
        }
    }

    private static void ApplyGain(byte[] buffer, int length, WaveFormat format, float gain)
    {
        if (Math.Abs(gain - 1.0f) < 0.01f) return;

        if (format.Encoding == WaveFormatEncoding.IeeeFloat || format.BitsPerSample == 32)
        {
            for (var i = 0; i + 3 < length; i += 4)
            {
                var sample = BitConverter.ToSingle(buffer, i) * gain;
                sample = Math.Clamp(sample, -1.0f, 1.0f);
                BitConverter.TryWriteBytes(buffer.AsSpan(i, 4), sample);
            }
        }
        else if (format.BitsPerSample == 16)
        {
            for (var i = 0; i + 1 < length; i += 2)
            {
                var sample = (int)(BitConverter.ToInt16(buffer, i) * gain);
                var clamped = (short)Math.Clamp(sample, short.MinValue, short.MaxValue);
                BitConverter.TryWriteBytes(buffer.AsSpan(i, 2), clamped);
            }
        }
    }

    private static float ComputePeak(byte[] buffer, int length, WaveFormat format)
    {
        float peak = 0f;
        if (format.Encoding == WaveFormatEncoding.IeeeFloat || format.BitsPerSample == 32)
        {
            for (var i = 0; i + 3 < length; i += 4)
            {
                var abs = MathF.Abs(BitConverter.ToSingle(buffer, i));
                if (abs > peak) peak = abs;
            }
        }
        else if (format.BitsPerSample == 16)
        {
            for (var i = 0; i + 1 < length; i += 2)
            {
                var abs = MathF.Abs(BitConverter.ToInt16(buffer, i) / 32768f);
                if (abs > peak) peak = abs;
            }
        }
        return Math.Clamp(peak, 0f, 1f);
    }

    public void Dispose()
    {
        StopAllInternal();
    }
}
