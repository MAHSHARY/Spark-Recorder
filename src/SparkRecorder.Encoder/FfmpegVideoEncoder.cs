using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Threading.Channels;
using SparkRecorder.Core.Interfaces;
using SparkRecorder.Core.Models;
using SparkRecorder.Core.Services;

namespace SparkRecorder.Encoder;

public sealed class FfmpegVideoEncoder : IVideoEncoder
{
    private readonly IFfmpegLocator _locator;
    private readonly IHardwareEncoderDetector _detector;
    private readonly ILoggerService _logger;

    private Process? _ffmpegProcess;
    private Stream? _stdinStream;
    private Channel<PooledVideoFrame>? _frameChannel;
    private Task? _writerTask;
    private Task? _stderrTask;
    private RecordingConfiguration? _config;
    private string _rawVideoTempPath = string.Empty;
    private string _finalOutputPath = string.Empty;
    private string _activeEncoder = "libx264";
    private long _encodedFrames;
    private volatile bool _isStarted;

    public string ActiveEncoderName => _activeEncoder;
    public long EncodedFrames => Interlocked.Read(ref _encodedFrames);
    public long EstimatedOutputBytes
    {
        get
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(_rawVideoTempPath) && File.Exists(_rawVideoTempPath))
                    return new FileInfo(_rawVideoTempPath).Length;
                if (!string.IsNullOrWhiteSpace(_finalOutputPath) && File.Exists(_finalOutputPath))
                    return new FileInfo(_finalOutputPath).Length;
            }
            catch { }
            return 0;
        }
    }

    public FfmpegVideoEncoder(
        IFfmpegLocator locator,
        IHardwareEncoderDetector detector,
        ILoggerService logger)
    {
        _locator = locator;
        _detector = detector;
        _logger = logger;
    }

    public async Task StartAsync(RecordingConfiguration config, int sourceWidth, int sourceHeight, CancellationToken ct = default)
    {
        var ffmpeg = _locator.FindFfmpegPath()
            ?? throw new FileNotFoundException("FFmpeg executable was not found. Please install FFmpeg or place ffmpeg.exe in the application's ffmpeg/ folder.");

        _config = config;
        Interlocked.Exchange(ref _encodedFrames, 0);

        var outDir = string.IsNullOrWhiteSpace(config.OutputDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Spark Recorder")
            : config.OutputDirectory;
        Directory.CreateDirectory(outDir);

        var ext = config.AudioOnly ? ".m4a" : SparkFormatters.GetContainerExtension(config.Format);
        if (!string.IsNullOrWhiteSpace(config.ExplicitOutputPath))
        {
            _finalOutputPath = config.ExplicitOutputPath;
            var parent = Path.GetDirectoryName(_finalOutputPath);
            if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
        }
        else
        {
            var baseName = SparkFormatters.ExpandFileNameTemplate(config.FileNameTemplate, config.Mode);
            _finalOutputPath = EnsureUniquePath(Path.Combine(outDir, baseName + ext));
        }

        if (config.AudioOnly)
        {
            _activeEncoder = "AAC Audio";
            _isStarted = true;
            _logger.Info("Encoder", $"Audio-only recording prepared -> {_finalOutputPath}");
            return;
        }

        var selected = await _detector.SelectBestEncoderAsync(config.Codec, config.PreferredHardwareEncoder, ct);
        _activeEncoder = selected.DisplayName;

        var effectivePreset = config.Mode is RecordingMode.SelectArea or RecordingMode.CustomRegion or RecordingMode.SpecificWindow or RecordingMode.ApplicationWindow
            ? VideoResolutionPreset.Original
            : config.ResolutionPreset;
        var (targetW, targetH) = SparkFormatters.GetTargetResolution(effectivePreset, sourceWidth, sourceHeight);
        var fps = Math.Clamp(config.Fps, 15, 120);
        var bitrateKbps = SparkFormatters.GetDefaultBitrateKbps(config.Quality, targetH, fps, config.CustomBitrateKbps);

        // Use intermediate MKV/MP4 video stream for crash resilience and fast lossless muxing with audio tracks
        var tempExt = config.Format == VideoContainerFormat.Avi ? ".avi" : ".mkv";
        _rawVideoTempPath = Path.Combine(
            Path.GetDirectoryName(_finalOutputPath)!,
            $".spark_tmp_{Guid.NewGuid():N}{tempExt}");

        var args = BuildVideoEncodeArguments(
            sourceWidth, sourceHeight, targetW, targetH, fps,
            bitrateKbps, config.Quality, selected, _rawVideoTempPath);

        _logger.Info("Encoder", $"Starting FFmpeg ({selected.DisplayName}): {args}");

        _ffmpegProcess = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            }
        };

        _ffmpegProcess.Start();

        // Guard: if a GPU encoder fails immediately on exotic resolution/driver, fall back transparently to libx264
        if (selected.IsHardwareAccelerated)
        {
            await Task.Delay(180, ct);
            if (_ffmpegProcess.HasExited && _ffmpegProcess.ExitCode != 0)
            {
                _logger.Warn("Encoder", $"Hardware encoder '{selected.FfmpegEncoderName}' exited early ({_ffmpegProcess.ExitCode}); falling back to CPU libx264.");
                _ffmpegProcess.Dispose();
                var fallback = new EncoderCapability
                {
                    Type = HardwareEncoderType.Software,
                    Codec = VideoCodec.H264,
                    FfmpegEncoderName = "libx264",
                    DisplayName = "CPU Software x264 (Auto Fallback)",
                    IsHardwareAccelerated = false,
                    IsAvailable = true
                };
                _activeEncoder = fallback.DisplayName;
                args = BuildVideoEncodeArguments(sourceWidth, sourceHeight, targetW, targetH, fps, bitrateKbps, config.Quality, fallback, _rawVideoTempPath);
                _ffmpegProcess = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = ffmpeg,
                        Arguments = args,
                        UseShellExecute = false,
                        RedirectStandardInput = true,
                        RedirectStandardError = true,
                        RedirectStandardOutput = true,
                        CreateNoWindow = true
                    }
                };
                _ffmpegProcess.Start();
            }
        }

        _stdinStream = _ffmpegProcess.StandardInput.BaseStream;

        _stderrTask = Task.Run(async () =>
        {
            try
            {
                while (!_ffmpegProcess.StandardError.EndOfStream)
                {
                    var line = await _ffmpegProcess.StandardError.ReadLineAsync();
                    if (!string.IsNullOrWhiteSpace(line) && (line.Contains("Error", StringComparison.OrdinalIgnoreCase) || line.Contains("failed", StringComparison.OrdinalIgnoreCase)))
                    {
                        _logger.Warn("FFmpeg", line);
                    }
                }
            }
            catch { }
        });

        // Bounded channel prevents memory spikes while decoupling capture from disk/encoder I/O
        _frameChannel = Channel.CreateBounded<PooledVideoFrame>(new BoundedChannelOptions(12)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

        _writerTask = Task.Run(ProcessFrameQueueAsync);
        _isStarted = true;
    }

    public ValueTask WriteFrameAsync(PooledVideoFrame frame, CancellationToken ct = default)
    {
        if (!_isStarted || _frameChannel is null)
        {
            frame.Dispose();
            return ValueTask.CompletedTask;
        }

        if (!_frameChannel.Writer.TryWrite(frame))
        {
            frame.Dispose();
        }
        return ValueTask.CompletedTask;
    }

    private async Task ProcessFrameQueueAsync()
    {
        if (_frameChannel is null || _stdinStream is null) return;

        try
        {
            await foreach (var frame in _frameChannel.Reader.ReadAllAsync())
            {
                using (frame)
                {
                    if (_ffmpegProcess is null || _ffmpegProcess.HasExited)
                        continue;

                    await _stdinStream.WriteAsync(frame.Buffer.AsMemory(0, frame.DataLength)).ConfigureAwait(false);
                    Interlocked.Increment(ref _encodedFrames);
                }
            }

            await _stdinStream.FlushAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Warn("Encoder", $"Video pipe writer finished with notice: {ex.Message}");
        }
    }

    public async Task<string> FinalizeAsync(IReadOnlyList<string> audioTrackFiles, CancellationToken ct = default)
    {
        if (!_isStarted || _config is null)
            return _finalOutputPath;

        _isStarted = false;
        var ffmpeg = _locator.FindFfmpegPath()!;

        // 1. Audio-Only mode
        if (_config.AudioOnly)
        {
            await FinalizeAudioOnlyAsync(ffmpeg, audioTrackFiles, _config.AudioBitrateKbps, ct);
            return _finalOutputPath;
        }

        // 2. Drain video frame queue and close FFmpeg stdin cleanly
        if (_frameChannel is not null)
        {
            _frameChannel.Writer.TryComplete();
            if (_writerTask is not null)
            {
                try { await _writerTask.WaitAsync(TimeSpan.FromSeconds(10), ct); } catch { }
            }
        }

        if (_stdinStream is not null)
        {
            try { await _stdinStream.DisposeAsync(); } catch { }
            _stdinStream = null;
        }

        if (_ffmpegProcess is not null)
        {
            try
            {
                if (!_ffmpegProcess.HasExited)
                {
                    await _ffmpegProcess.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(15), ct);
                }
            }
            catch
            {
                try { _ffmpegProcess.Kill(entireProcessTree: true); } catch { }
            }
            if (_stderrTask is not null)
            {
                try { await _stderrTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            }
            _ffmpegProcess.Dispose();
            _ffmpegProcess = null;
        }

        if (!File.Exists(_rawVideoTempPath))
        {
            throw new IOException("Encoded video stream was not produced by FFmpeg.");
        }

        // 3. Remux video (lossless -c:v copy) with recorded WASAPI audio track(s) into final container
        try
        {
            await MuxFinalContainerAsync(ffmpeg, _rawVideoTempPath, audioTrackFiles, _finalOutputPath, _config, ct);
        }
        finally
        {
            TryDelete(_rawVideoTempPath);
            foreach (var audioFile in audioTrackFiles)
                TryDelete(audioFile);
        }

        _logger.Info("Encoder", $"Finalized recording: {_finalOutputPath} ({EncodedFrames} frames)");
        return _finalOutputPath;
    }

    private async Task FinalizeAudioOnlyAsync(string ffmpeg, IReadOnlyList<string> audioTrackFiles, int bitrateKbps, CancellationToken ct)
    {
        if (audioTrackFiles.Count == 0)
            throw new InvalidOperationException("No audio samples were captured.");

        string args;
        if (audioTrackFiles.Count == 1)
        {
            args = $"-y -hide_banner -loglevel error -i \"{audioTrackFiles[0]}\" -c:a aac -b:a {bitrateKbps}k \"{_finalOutputPath}\"";
        }
        else
        {
            args = $"-y -hide_banner -loglevel error -i \"{audioTrackFiles[0]}\" -i \"{audioTrackFiles[1]}\" -filter_complex \"[0:a][1:a]amix=inputs=2:duration=longest:normalize=0[aout]\" -map \"[aout]\" -c:a aac -b:a {bitrateKbps}k \"{_finalOutputPath}\"";
        }

        await RunFfmpegCommandAsync(ffmpeg, args, ct);
        foreach (var f in audioTrackFiles) TryDelete(f);
    }

    private async Task MuxFinalContainerAsync(
        string ffmpeg,
        string videoPath,
        IReadOnlyList<string> audioFiles,
        string outputPath,
        RecordingConfiguration config,
        CancellationToken ct)
    {
        var audioBitrate = Math.Clamp(config.AudioBitrateKbps, 64, 512);
        var audioCodec = config.Format == VideoContainerFormat.Avi ? "libmp3lame" : "aac";
        var fastStart = config.Format is VideoContainerFormat.Mp4 or VideoContainerFormat.Mov ? "-movflags +faststart" : "";

        if (audioFiles.Count == 0)
        {
            var args = $"-y -hide_banner -loglevel error -i \"{videoPath}\" -c:v copy {fastStart} \"{outputPath}\"";
            await RunFfmpegCommandAsync(ffmpeg, args, ct);
            return;
        }

        if (audioFiles.Count == 1)
        {
            var args = $"-y -hide_banner -loglevel error -i \"{videoPath}\" -i \"{audioFiles[0]}\" -map 0:v:0 -map 1:a:0 -c:v copy -c:a {audioCodec} -b:a {audioBitrate}k -shortest {fastStart} \"{outputPath}\"";
            await RunFfmpegCommandAsync(ffmpeg, args, ct);
            return;
        }

        // Multiple audio tracks (System + Microphone)
        var supportsMultiTrack = config.Format is VideoContainerFormat.Mp4 or VideoContainerFormat.Mkv or VideoContainerFormat.Mov;
        if (config.SeparateAudioTracks && supportsMultiTrack)
        {
            // Track 0: Mixed master (for universal player playback) + Track 1: System Audio + Track 2: Microphone
            // Or clean 2 separate tracks (System + Microphone) with stream titles!
            var args = $"-y -hide_banner -loglevel error -i \"{videoPath}\" -i \"{audioFiles[0]}\" -i \"{audioFiles[1]}\" " +
                       $"-filter_complex \"[1:a][2:a]amix=inputs=2:duration=longest:normalize=0[mixed]\" " +
                       $"-map 0:v:0 -map \"[mixed]\" -map 1:a:0 -map 2:a:0 " +
                       $"-metadata:s:a:0 title=\"Mixed Audio\" -metadata:s:a:1 title=\"System Audio\" -metadata:s:a:2 title=\"Microphone\" " +
                       $"-c:v copy -c:a {audioCodec} -b:a {audioBitrate}k -shortest {fastStart} \"{outputPath}\"";
            await RunFfmpegCommandAsync(ffmpeg, args, ct);
        }
        else
        {
            var args = $"-y -hide_banner -loglevel error -i \"{videoPath}\" -i \"{audioFiles[0]}\" -i \"{audioFiles[1]}\" " +
                       $"-filter_complex \"[1:a][2:a]amix=inputs=2:duration=longest:normalize=0[aout]\" " +
                       $"-map 0:v:0 -map \"[aout]\" -c:v copy -c:a {audioCodec} -b:a {audioBitrate}k -shortest {fastStart} \"{outputPath}\"";
            await RunFfmpegCommandAsync(ffmpeg, args, ct);
        }
    }

    public async Task<string?> GenerateThumbnailAsync(string videoPath, string thumbnailOutputPath, CancellationToken ct = default)
    {
        var ffmpeg = _locator.FindFfmpegPath();
        if (string.IsNullOrWhiteSpace(ffmpeg) || !File.Exists(videoPath)) return null;

        try
        {
            var dir = Path.GetDirectoryName(thumbnailOutputPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

            var args = $"-y -hide_banner -loglevel error -ss 00:00:00.500 -i \"{videoPath}\" -frames:v 1 -vf \"scale=480:-1\" -q:v 3 \"{thumbnailOutputPath}\"";
            await RunFfmpegCommandAsync(ffmpeg, args, ct);

            if (!File.Exists(thumbnailOutputPath))
            {
                // Video might be shorter than 0.5s — grab first frame
                var fallbackArgs = $"-y -hide_banner -loglevel error -i \"{videoPath}\" -frames:v 1 -vf \"scale=480:-1\" -q:v 3 \"{thumbnailOutputPath}\"";
                await RunFfmpegCommandAsync(ffmpeg, fallbackArgs, ct);
            }

            return File.Exists(thumbnailOutputPath) ? thumbnailOutputPath : null;
        }
        catch (Exception ex)
        {
            _logger.Warn("Encoder", $"Thumbnail generation failed: {ex.Message}");
            return null;
        }
    }

    public async Task<VideoMetadata?> ProbeVideoAsync(string videoPath, CancellationToken ct = default)
    {
        var ffprobe = _locator.FindFfprobePath();
        if (string.IsNullOrWhiteSpace(ffprobe) || !File.Exists(videoPath)) return null;

        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ffprobe,
                    Arguments = $"-v quiet -print_format json -show_format -show_streams \"{videoPath}\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };
            proc.Start();
            var json = await proc.StandardOutput.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);

            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(json)) return null;

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var meta = new VideoMetadata
            {
                FilePath = videoPath,
                FileSizeBytes = new FileInfo(videoPath).Length
            };

            if (root.TryGetProperty("format", out var fmt))
            {
                if (fmt.TryGetProperty("duration", out var durProp) &&
                    double.TryParse(durProp.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var secs))
                {
                    meta.Duration = TimeSpan.FromSeconds(secs);
                }
            }

            if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in streams.EnumerateArray())
                {
                    var codecType = s.TryGetProperty("codec_type", out var ctProp) ? ctProp.GetString() : null;
                    if (codecType == "video" && meta.Width == 0)
                    {
                        meta.Width = s.TryGetProperty("width", out var w) ? w.GetInt32() : 0;
                        meta.Height = s.TryGetProperty("height", out var h) ? h.GetInt32() : 0;
                        meta.VideoCodec = s.TryGetProperty("codec_name", out var cn) ? cn.GetString() ?? "" : "";
                        if (s.TryGetProperty("avg_frame_rate", out var frProp))
                        {
                            var frStr = frProp.GetString() ?? "";
                            var parts = frStr.Split('/');
                            if (parts.Length == 2 &&
                                double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var num) &&
                                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var den) &&
                                den > 0)
                            {
                                meta.Fps = Math.Round(num / den, 2);
                            }
                        }
                    }
                    else if (codecType == "audio")
                    {
                        meta.AudioStreamCount++;
                        if (string.IsNullOrEmpty(meta.AudioCodec))
                            meta.AudioCodec = s.TryGetProperty("codec_name", out var acn) ? acn.GetString() ?? "" : "";
                    }
                }
            }

            return meta;
        }
        catch (Exception ex)
        {
            _logger.Warn("Encoder", $"ffprobe failed for '{videoPath}': {ex.Message}");
            return null;
        }
    }

    private static string BuildVideoEncodeArguments(
        int srcW, int srcH, int dstW, int dstH, int fps,
        int bitrateKbps, QualityPreset quality, EncoderCapability encoder, string outputPath)
    {
        var scaleFilter = srcW != dstW || srcH != dstH
            ? $"scale={dstW}:{dstH}:flags=fast_bilinear,"
            : string.Empty;

        var pixFmt = encoder.Type == HardwareEncoderType.QuickSync ? "nv12" : "yuv420p";
        var vf = $"{scaleFilter}format={pixFmt}";

        var codecArgs = encoder.FfmpegEncoderName switch
        {
            "h264_nvenc" or "hevc_nvenc" or "av1_nvenc" =>
                $"-c:v {encoder.FfmpegEncoderName} -preset p4 -tune ll -rc vbr -b:v {bitrateKbps}k -maxrate {(int)(bitrateKbps * 1.4)}k -bufsize {bitrateKbps * 2}k",
            "h264_qsv" or "hevc_qsv" or "av1_qsv" =>
                $"-c:v {encoder.FfmpegEncoderName} -preset veryfast -b:v {bitrateKbps}k -maxrate {(int)(bitrateKbps * 1.4)}k",
            "h264_amf" or "hevc_amf" or "av1_amf" =>
                $"-c:v {encoder.FfmpegEncoderName} -quality speed -b:v {bitrateKbps}k",
            "h264_mf" or "hevc_mf" =>
                $"-c:v {encoder.FfmpegEncoderName} -b:v {bitrateKbps}k",
            "libx265" =>
                $"-c:v libx265 -preset ultrafast -crf {GetCrf(quality)} -b:v {bitrateKbps}k",
            "libsvtav1" =>
                $"-c:v libsvtav1 -preset 8 -crf {GetCrf(quality) + 6}",
            _ =>
                $"-c:v libx264 -preset veryfast -tune zerolatency -crf {GetCrf(quality)} -maxrate {bitrateKbps}k -bufsize {bitrateKbps * 2}k"
        };

        return $"-y -hide_banner -loglevel warning -f rawvideo -pix_fmt bgra -s {srcW}x{srcH} -r {fps} -i pipe:0 -vf \"{vf}\" {codecArgs} -r {fps} -g {fps * 2} \"{outputPath}\"";
    }

    private static int GetCrf(QualityPreset quality) => quality switch
    {
        QualityPreset.Low => 28,
        QualityPreset.Medium => 23,
        QualityPreset.High => 19,
        QualityPreset.Ultra => 15,
        _ => 20
    };

    private async Task RunFfmpegCommandAsync(string ffmpegPath, string arguments, CancellationToken ct)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };
        proc.Start();
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        var stderr = await stderrTask;
        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"FFmpeg failed (exit code {proc.ExitCode}): {stderr}");
        }
    }

    private static string EnsureUniquePath(string desiredPath)
    {
        if (!File.Exists(desiredPath)) return desiredPath;
        var dir = Path.GetDirectoryName(desiredPath)!;
        var stem = Path.GetFileNameWithoutExtension(desiredPath);
        var ext = Path.GetExtension(desiredPath);
        for (var i = 1; i < 10000; i++)
        {
            var candidate = Path.Combine(dir, $"{stem}_{i}{ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{stem}_{Guid.NewGuid():N}{ext}");
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    public void Dispose()
    {
        try
        {
            _frameChannel?.Writer.TryComplete();
            _stdinStream?.Dispose();
            if (_ffmpegProcess is not null && !_ffmpegProcess.HasExited)
                _ffmpegProcess.Kill(entireProcessTree: true);
            _ffmpegProcess?.Dispose();
        }
        catch { }
    }
}
