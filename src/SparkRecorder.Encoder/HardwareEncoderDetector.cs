using System.Diagnostics;
using SparkRecorder.Core.Interfaces;
using SparkRecorder.Core.Models;

namespace SparkRecorder.Encoder;

public sealed class HardwareEncoderDetector : IHardwareEncoderDetector
{
    private readonly IFfmpegLocator _locator;
    private readonly ILoggerService _logger;
    private IReadOnlyList<EncoderCapability>? _cached;
    private readonly SemaphoreSlim _lock = new(1, 1);

    private static readonly (HardwareEncoderType Type, VideoCodec Codec, string Encoder, string Display, bool IsHw)[] Candidates =
    [
        // H.264
        (HardwareEncoderType.Nvenc, VideoCodec.H264, "h264_nvenc", "NVIDIA NVENC (H.264)", true),
        (HardwareEncoderType.QuickSync, VideoCodec.H264, "h264_qsv", "Intel Quick Sync (H.264)", true),
        (HardwareEncoderType.Amf, VideoCodec.H264, "h264_amf", "AMD AMF (H.264)", true),
        (HardwareEncoderType.MediaFoundation, VideoCodec.H264, "h264_mf", "Windows Media Foundation (H.264)", true),
        (HardwareEncoderType.Software, VideoCodec.H264, "libx264", "CPU Software x264 (H.264)", false),

        // H.265 / HEVC
        (HardwareEncoderType.Nvenc, VideoCodec.H265, "hevc_nvenc", "NVIDIA NVENC (HEVC)", true),
        (HardwareEncoderType.QuickSync, VideoCodec.H265, "hevc_qsv", "Intel Quick Sync (HEVC)", true),
        (HardwareEncoderType.Amf, VideoCodec.H265, "hevc_amf", "AMD AMF (HEVC)", true),
        (HardwareEncoderType.MediaFoundation, VideoCodec.H265, "hevc_mf", "Windows Media Foundation (HEVC)", true),
        (HardwareEncoderType.Software, VideoCodec.H265, "libx265", "CPU Software x265 (HEVC)", false),

        // AV1
        (HardwareEncoderType.Nvenc, VideoCodec.Av1, "av1_nvenc", "NVIDIA NVENC (AV1)", true),
        (HardwareEncoderType.QuickSync, VideoCodec.Av1, "av1_qsv", "Intel Quick Sync (AV1)", true),
        (HardwareEncoderType.Amf, VideoCodec.Av1, "av1_amf", "AMD AMF (AV1)", true),
        (HardwareEncoderType.Software, VideoCodec.Av1, "libsvtav1", "CPU Software SVT-AV1 (AV1)", false)
    ];

    public HardwareEncoderDetector(IFfmpegLocator locator, ILoggerService logger)
    {
        _locator = locator;
        _logger = logger;
    }

    public async Task<IReadOnlyList<EncoderCapability>> DetectCapabilitiesAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        if (!forceRefresh && _cached is not null)
            return _cached;

        await _lock.WaitAsync(ct);
        try
        {
            if (!forceRefresh && _cached is not null)
                return _cached;

            var ffmpeg = _locator.FindFfmpegPath();
            if (string.IsNullOrWhiteSpace(ffmpeg))
            {
                _logger.Warn("Encoder", "FFmpeg executable not found; encoder detection skipped.");
                _cached = [];
                return _cached;
            }

            var listedEncoders = await QueryEncoderListAsync(ffmpeg, ct);
            var probeTasks = Candidates.Select(async c =>
            {
                var available = listedEncoders.Contains(c.Encoder, StringComparer.OrdinalIgnoreCase);
                if (available && c.IsHw)
                {
                    // Actually verify GPU driver / hardware supports this encoder with a 50ms test encode
                    available = await ProbeEncoderAsync(ffmpeg, c.Encoder, ct);
                }
                return new EncoderCapability
                {
                    Type = c.Type,
                    Codec = c.Codec,
                    FfmpegEncoderName = c.Encoder,
                    DisplayName = c.Display,
                    IsHardwareAccelerated = c.IsHw,
                    IsAvailable = available
                };
            });

            var results = await Task.WhenAll(probeTasks);
            _cached = results;

            var activeHw = results.Where(r => r.IsAvailable && r.IsHardwareAccelerated).Select(r => r.FfmpegEncoderName);
            _logger.Info("Encoder", $"Detected hardware encoders: {string.Join(", ", activeHw)}");
            return _cached;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<EncoderCapability> SelectBestEncoderAsync(
        VideoCodec codec,
        HardwareEncoderType preference,
        CancellationToken ct = default)
    {
        var all = await DetectCapabilitiesAsync(false, ct);
        var forCodec = all.Where(c => c.Codec == codec && c.IsAvailable).ToList();

        if (preference != HardwareEncoderType.Auto)
        {
            var exact = forCodec.FirstOrDefault(c => c.Type == preference);
            if (exact is not null) return exact;
        }

        // Priority: NVENC -> QuickSync -> AMF -> MediaFoundation -> Software
        HardwareEncoderType[] priority =
        [
            HardwareEncoderType.Nvenc,
            HardwareEncoderType.QuickSync,
            HardwareEncoderType.Amf,
            HardwareEncoderType.MediaFoundation,
            HardwareEncoderType.Software
        ];

        foreach (var p in priority)
        {
            var match = forCodec.FirstOrDefault(c => c.Type == p);
            if (match is not null) return match;
        }

        // Ultimate fallback to libx264 if requested codec (e.g. AV1) has no available encoder
        var h264Fallback = all.FirstOrDefault(c => c.Codec == VideoCodec.H264 && c.IsAvailable);
        if (h264Fallback is not null) return h264Fallback;

        return new EncoderCapability
        {
            Type = HardwareEncoderType.Software,
            Codec = VideoCodec.H264,
            FfmpegEncoderName = "libx264",
            DisplayName = "CPU Software x264 (Fallback)",
            IsHardwareAccelerated = false,
            IsAvailable = true
        };
    }

    private static async Task<HashSet<string>> QueryEncoderListAsync(string ffmpegPath, CancellationToken ct)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = "-hide_banner -encoders",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };
        proc.Start();
        var stdout = await proc.StandardOutput.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);

        foreach (var line in stdout.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length < 10 || !trimmed.StartsWith('V')) continue;
            var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
                set.Add(parts[1]);
        }
        return set;
    }

    private static async Task<bool> ProbeEncoderAsync(string ffmpegPath, string encoderName, CancellationToken ct)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            var pixFmt = encoderName.EndsWith("_qsv", StringComparison.OrdinalIgnoreCase) ? "nv12" : "yuv420p";
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = $"-hide_banner -loglevel error -f lavfi -i color=c=black:s=256x256:r=30:d=0.1 -frames:v 3 -pix_fmt {pixFmt} -c:v {encoderName} -f null -",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };
            proc.Start();
            await proc.WaitForExitAsync(timeoutCts.Token);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
