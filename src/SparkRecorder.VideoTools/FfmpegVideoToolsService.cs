using System.Diagnostics;
using System.Globalization;
using System.Text;
using SparkRecorder.Core.Interfaces;
using SparkRecorder.Core.Models;
using SparkRecorder.Encoder;

namespace SparkRecorder.VideoTools;

public sealed class FfmpegVideoToolsService : IVideoToolsService
{
    private readonly IFfmpegLocator _locator;
    private readonly IVideoEncoder _encoder;
    private readonly ILoggerService _logger;

    public FfmpegVideoToolsService(IFfmpegLocator locator, IVideoEncoder encoder, ILoggerService logger)
    {
        _locator = locator;
        _encoder = encoder;
        _logger = logger;
    }

    public async Task<string> TrimAsync(
        string inputPath,
        string outputPath,
        TimeSpan start,
        TimeSpan end,
        bool streamCopy,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        ValidateInputFile(inputPath);
        if (end <= start)
            throw new ArgumentException("End time must be greater than start time.");

        var duration = end - start;
        var startStr = FormatFfmpegTime(start);
        var durStr = FormatFfmpegTime(duration);
        var codecArgs = streamCopy
            ? "-c copy"
            : "-c:v libx264 -preset fast -crf 18 -c:a aac -b:a 192k";

        var args = $"-y -hide_banner -loglevel error -ss {startStr} -i \"{inputPath}\" -t {durStr} {codecArgs} -movflags +faststart \"{outputPath}\"";
        _logger.Info("VideoTools", $"Trimming '{inputPath}' [{startStr} + {durStr}] -> '{outputPath}'");
        await RunWithProgressAsync(args, duration, progress, ct);
        return outputPath;
    }

    public async Task<string> CropAsync(
        string inputPath,
        string outputPath,
        CaptureRect cropRect,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        ValidateInputFile(inputPath);
        var even = cropRect.EnsureEvenDimensions();
        if (!even.IsValid)
            throw new ArgumentException("Invalid crop dimensions.");

        var meta = await _encoder.ProbeVideoAsync(inputPath, ct);
        var args = $"-y -hide_banner -loglevel error -i \"{inputPath}\" -vf \"crop={even.Width}:{even.Height}:{Math.Max(0, even.X)}:{Math.Max(0, even.Y)}\" -c:v libx264 -preset fast -crf 18 -c:a copy \"{outputPath}\"";
        _logger.Info("VideoTools", $"Cropping '{inputPath}' to {even} -> '{outputPath}'");
        await RunWithProgressAsync(args, meta?.Duration ?? TimeSpan.Zero, progress, ct);
        return outputPath;
    }

    public async Task<string> ExtractAudioAsync(
        string inputPath,
        string outputPath,
        AudioExtractFormat format,
        int bitrateKbps = 192,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        ValidateInputFile(inputPath);
        var meta = await _encoder.ProbeVideoAsync(inputPath, ct);
        var codecArgs = format switch
        {
            AudioExtractFormat.Mp3 => $"-c:a libmp3lame -b:a {bitrateKbps}k",
            AudioExtractFormat.Wav => "-c:a pcm_s16le",
            AudioExtractFormat.Flac => "-c:a flac",
            _ => $"-c:a aac -b:a {bitrateKbps}k"
        };

        var args = $"-y -hide_banner -loglevel error -i \"{inputPath}\" -vn {codecArgs} \"{outputPath}\"";
        _logger.Info("VideoTools", $"Extracting audio ({format}) from '{inputPath}' -> '{outputPath}'");
        await RunWithProgressAsync(args, meta?.Duration ?? TimeSpan.Zero, progress, ct);
        return outputPath;
    }

    public async Task<string> ConvertFormatAsync(
        string inputPath,
        string outputPath,
        VideoContainerFormat targetFormat,
        VideoCodec codec,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        ValidateInputFile(inputPath);
        var meta = await _encoder.ProbeVideoAsync(inputPath, ct);

        var vCodec = codec switch
        {
            VideoCodec.H265 => "-c:v libx265 -preset fast -crf 22",
            VideoCodec.Av1 => "-c:v libsvtav1 -preset 8 -crf 30",
            _ => "-c:v libx264 -preset fast -crf 20"
        };
        var aCodec = targetFormat == VideoContainerFormat.Avi ? "-c:a libmp3lame -b:a 192k" : "-c:a aac -b:a 192k";
        var fastStart = targetFormat is VideoContainerFormat.Mp4 or VideoContainerFormat.Mov ? "-movflags +faststart" : "";

        var args = $"-y -hide_banner -loglevel error -i \"{inputPath}\" {vCodec} -pix_fmt yuv420p {aCodec} {fastStart} \"{outputPath}\"";
        _logger.Info("VideoTools", $"Converting '{inputPath}' -> {targetFormat}/{codec} at '{outputPath}'");
        await RunWithProgressAsync(args, meta?.Duration ?? TimeSpan.Zero, progress, ct);
        return outputPath;
    }

    public async Task<string> CompressVideoAsync(
        string inputPath,
        string outputPath,
        int crf,
        int? targetMaxHeight = null,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        ValidateInputFile(inputPath);
        var meta = await _encoder.ProbeVideoAsync(inputPath, ct);
        var clampedCrf = Math.Clamp(crf, 16, 40);
        var scaleArg = targetMaxHeight is > 0
            ? $"-vf \"scale=-2:'min({targetMaxHeight.Value},ih)'\""
            : string.Empty;

        var args = $"-y -hide_banner -loglevel error -i \"{inputPath}\" {scaleArg} -c:v libx264 -preset medium -crf {clampedCrf} -pix_fmt yuv420p -c:a aac -b:a 128k -movflags +faststart \"{outputPath}\"";
        _logger.Info("VideoTools", $"Compressing '{inputPath}' (CRF={clampedCrf}) -> '{outputPath}'");
        await RunWithProgressAsync(args, meta?.Duration ?? TimeSpan.Zero, progress, ct);
        return outputPath;
    }

    public async Task<string> MergeVideosAsync(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (inputPaths.Count < 2)
            throw new ArgumentException("Select at least 2 recordings to merge.");

        foreach (var p in inputPaths)
            ValidateInputFile(p);

        var totalDuration = TimeSpan.Zero;
        foreach (var p in inputPaths)
        {
            var m = await _encoder.ProbeVideoAsync(p, ct);
            if (m is not null) totalDuration += m.Duration;
        }

        // Write FFmpeg concat demuxer list file
        var listFile = Path.Combine(Path.GetTempPath(), $"spark_merge_{Guid.NewGuid():N}.txt");
        try
        {
            var sb = new StringBuilder();
            foreach (var p in inputPaths)
            {
                var escaped = Path.GetFullPath(p).Replace("'", "'\\''");
                sb.AppendLine($"file '{escaped}'");
            }
            await File.WriteAllTextAsync(listFile, sb.ToString(), new UTF8Encoding(false), ct);

            // Try fast stream-copy concat first; fall back to re-encoding concat if codecs/dimensions differ
            try
            {
                var fastArgs = $"-y -hide_banner -loglevel error -f concat -safe 0 -i \"{listFile}\" -c copy -movflags +faststart \"{outputPath}\"";
                await RunWithProgressAsync(fastArgs, totalDuration, progress, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.Warn("VideoTools", $"Fast concat copy failed ({ex.Message}); falling back to normalized re-encode merge.");
                var inputs = string.Join(" ", inputPaths.Select(p => $"-i \"{p}\""));
                var firstMeta = await _encoder.ProbeVideoAsync(inputPaths[0], ct);
                var w = firstMeta is { Width: > 0 } ? firstMeta.Width : 1920;
                var h = firstMeta is { Height: > 0 } ? firstMeta.Height : 1080;

                var filterParts = new StringBuilder();
                var concatInputs = new StringBuilder();
                for (var i = 0; i < inputPaths.Count; i++)
                {
                    filterParts.Append($"[{i}:v]scale={w}:{h}:force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,setsar=1[v{i}];");
                    concatInputs.Append($"[v{i}]");
                }
                filterParts.Append($"{concatInputs}concat=n={inputPaths.Count}:v=1:a=0[vout]");

                var reencodeArgs = $"-y -hide_banner -loglevel error {inputs} -filter_complex \"{filterParts}\" -map \"[vout]\" -c:v libx264 -preset fast -crf 20 -pix_fmt yuv420p -movflags +faststart \"{outputPath}\"";
                await RunWithProgressAsync(reencodeArgs, totalDuration, progress, ct);
            }

            _logger.Info("VideoTools", $"Merged {inputPaths.Count} videos -> '{outputPath}'");
            return outputPath;
        }
        finally
        {
            try { if (File.Exists(listFile)) File.Delete(listFile); } catch { }
        }
    }

    private async Task RunWithProgressAsync(string arguments, TimeSpan expectedDuration, IProgress<double>? progress, CancellationToken ct)
    {
        var ffmpeg = _locator.FindFfmpegPath()
            ?? throw new FileNotFoundException("FFmpeg executable not found.");

        var outDir = Path.GetDirectoryName(arguments.TrimEnd('"'));
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = $"-progress pipe:1 -nostats {arguments}",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        proc.Start();
        using var reg = ct.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        });

        var stderrTask = proc.StandardError.ReadToEndAsync(ct);

        while (!proc.StandardOutput.EndOfStream)
        {
            var line = await proc.StandardOutput.ReadLineAsync(ct);
            if (line is null) break;

            if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                expectedDuration.TotalMicroseconds > 0 &&
                long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var us))
            {
                var pct = Math.Clamp(us / expectedDuration.TotalMicroseconds * 100.0, 0, 99.5);
                progress?.Report(pct);
            }
            else if (line == "progress=end")
            {
                progress?.Report(100.0);
            }
        }

        await proc.WaitForExitAsync(ct);
        var stderr = await stderrTask;
        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"FFmpeg tool failed (exit {proc.ExitCode}): {stderr}");
        }
        progress?.Report(100.0);
    }

    private static void ValidateInputFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new FileNotFoundException($"Input video file not found: '{path}'");
    }

    private static string FormatFfmpegTime(TimeSpan ts) =>
        $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds:000}";
}
