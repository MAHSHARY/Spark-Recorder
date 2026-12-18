using SparkRecorder.Audio;
using SparkRecorder.Capture;
using SparkRecorder.Core.Models;
using SparkRecorder.Core.Services;
using SparkRecorder.Encoder;
using SparkRecorder.Screenshots;
using SparkRecorder.Settings;
using SparkRecorder.Storage;
using SparkRecorder.VideoTools;
using Xunit;

namespace SparkRecorder.Tests;

public sealed class SparkRecorderTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SparkLogger _logger;

    public SparkRecorderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "SparkRecorderTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _logger = new SparkLogger(Path.Combine(_tempDir, "logs"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [Fact]
    public void CoreFormattersAndTemplates_WorkAccurately()
    {
        Assert.Equal("512 B", SparkFormatters.FormatFileSize(512));
        Assert.Equal("1 KB", SparkFormatters.FormatFileSize(1024));
        Assert.Equal("01:05", SparkFormatters.FormatDuration(TimeSpan.FromSeconds(65)));
        Assert.Equal("01:02:03", SparkFormatters.FormatDuration(new TimeSpan(1, 2, 3)));

        Assert.Equal((1920, 1080), SparkFormatters.GetTargetResolution(VideoResolutionPreset.P1080, 2560, 1440));
        Assert.Equal((3840, 2160), SparkFormatters.GetTargetResolution(VideoResolutionPreset.Uhd4K, 1920, 1080));
        Assert.Equal((1366, 768), SparkFormatters.GetTargetResolution(VideoResolutionPreset.Original, 1367, 769));

        var dt = new DateTime(2026, 12, 17, 14, 30, 45);
        var expanded = SparkFormatters.ExpandFileNameTemplate("Spark_{yyyy-MM-dd}_{HH-mm-ss}_{mode}", RecordingMode.FullScreen, dt);
        Assert.Equal("Spark_2026-12-17_14-30-45_FullScreen", expanded);
    }

    [Fact]
    public async Task SettingsService_PersistsAndReloadsFromSqlite()
    {
        var dbPath = Path.Combine(_tempDir, "settings_test.db");
        var svc1 = new SqliteSettingsService(_logger, dbPath);
        var loaded = await svc1.LoadAsync();
        Assert.Equal(AppThemeMode.Dark, loaded.Theme);
        Assert.Equal(60, loaded.DefaultFps);

        loaded.DefaultFps = 120;
        loaded.DefaultResolution = VideoResolutionPreset.P1440;
        loaded.Theme = AppThemeMode.Light;
        loaded.AccentColorHex = "#7C3AED";
        loaded.StartStopHotkey = new HotkeyBinding { ActionName = "StartStop", VirtualKey = 0x77, Modifiers = 2, DisplayText = "Ctrl+F8" };
        await svc1.SaveAsync(loaded);

        var svc2 = new SqliteSettingsService(_logger, dbPath);
        var reloaded = await svc2.LoadAsync();
        Assert.Equal(120, reloaded.DefaultFps);
        Assert.Equal(VideoResolutionPreset.P1440, reloaded.DefaultResolution);
        Assert.Equal(AppThemeMode.Light, reloaded.Theme);
        Assert.Equal("#7C3AED", reloaded.AccentColorHex);
        Assert.Equal("Ctrl+F8", reloaded.StartStopHotkey.DisplayText);
    }

    [Fact]
    public async Task RecordingRepository_CrudSearchSortRenameDelete_Works()
    {
        var dbPath = Path.Combine(_tempDir, "history_test.db");
        var repo = new SqliteRecordingRepository(_logger, dbPath);
        await repo.InitializeAsync();

        var file1 = Path.Combine(_tempDir, "alpha.mp4");
        var file2 = Path.Combine(_tempDir, "beta.mkv");
        await File.WriteAllTextAsync(file1, "dummy1");
        await File.WriteAllTextAsync(file2, "dummy2222");

        var rec1 = new RecordingRecord
        {
            Id = "rec1",
            Name = "Alpha Demo",
            FilePath = file1,
            DurationMs = 12000,
            Width = 1920,
            Height = 1080,
            Fps = 60,
            FileSizeBytes = 1024 * 1024,
            Format = "MP4",
            Codec = "H264",
            CreatedAtUtc = DateTime.UtcNow.AddMinutes(-10)
        };
        var rec2 = new RecordingRecord
        {
            Id = "rec2",
            Name = "Beta Tutorial",
            FilePath = file2,
            DurationMs = 45000,
            Width = 2560,
            Height = 1440,
            Fps = 60,
            FileSizeBytes = 4 * 1024 * 1024,
            Format = "MKV",
            Codec = "H265",
            CreatedAtUtc = DateTime.UtcNow
        };

        await repo.AddAsync(rec1);
        await repo.AddAsync(rec2);

        var allNewest = await repo.QueryAsync(null, RecordingSortField.DateDescending);
        Assert.Equal(2, allNewest.Count);
        Assert.Equal("rec2", allNewest[0].Id);

        var search = await repo.QueryAsync("Alpha", RecordingSortField.NameAscending);
        Assert.Single(search);
        Assert.Equal("rec1", search[0].Id);

        var renamed = await repo.RenameAsync("rec1", "Alpha Renamed", renameFileOnDisk: true);
        Assert.True(renamed);
        var updated = await repo.GetByIdAsync("rec1");
        Assert.NotNull(updated);
        Assert.Equal("Alpha Renamed", updated!.Name);
        Assert.True(File.Exists(updated.FilePath));

        var stats = await repo.GetStatsAsync();
        Assert.Equal(2, stats.TotalRecordings);
        Assert.Equal(57000, (long)stats.TotalDuration.TotalMilliseconds);

        var storage = repo.GetStorageInfo(_tempDir);
        Assert.True(storage.TotalBytes > 0);
        Assert.True(storage.FreeBytes > 0);

        var deleted = await repo.DeleteAsync("rec1", deleteFileOnDisk: true);
        Assert.True(deleted);
        Assert.False(File.Exists(updated.FilePath));
        Assert.Single(await repo.QueryAsync());
    }

    [Fact]
    public void CaptureAndAudio_EnumerateRealWindowsHardware()
    {
        using var capture = new ScreenCaptureEngine(_logger);
        var displays = capture.GetDisplays();
        Assert.NotEmpty(displays);
        Assert.True(displays[0].Bounds.Width > 0 && displays[0].Bounds.Height > 0);

        using var audio = new WasapiAudioCaptureService(_logger);
        // Should not throw even on headless audio systems
        var renderDevices = audio.GetRenderDevices();
        var captureDevices = audio.GetCaptureDevices();
        Assert.NotNull(renderDevices);
        Assert.NotNull(captureDevices);
    }

    [Fact]
    public async Task FfmpegAndHardwareEncoderDetector_DetectsRealEncoders()
    {
        var locator = new FfmpegLocator();
        Assert.True(locator.IsAvailable, "FFmpeg must be available on this machine.");
        Assert.NotNull(locator.FindFfprobePath());

        var detector = new HardwareEncoderDetector(locator, _logger);
        var caps = await detector.DetectCapabilitiesAsync(forceRefresh: true);
        Assert.NotEmpty(caps);
        Assert.Contains(caps, c => c.IsAvailable && c.Codec == VideoCodec.H264);

        var bestH264 = await detector.SelectBestEncoderAsync(VideoCodec.H264, HardwareEncoderType.Auto);
        Assert.True(bestH264.IsAvailable);
        Assert.False(string.IsNullOrWhiteSpace(bestH264.FfmpegEncoderName));
    }

    [Fact]
    public async Task ScreenshotService_CapturesAndSavesPngJpgBmp()
    {
        var svc = new ScreenshotService(_logger);
        var shotDir = Path.Combine(_tempDir, "shots");

        var pngRes = await svc.CaptureAsync(ScreenshotMode.SelectedArea, ScreenshotFormat.Png, shotDir, new CaptureRect(0, 0, 320, 240));
        Assert.True(File.Exists(pngRes.FilePath));
        Assert.Equal(320, pngRes.Width);
        Assert.Equal(240, pngRes.Height);
        Assert.NotNull(pngRes.PngPreviewBytes);
        Assert.True(pngRes.PngPreviewBytes!.Length > 100);

        var jpgPath = Path.Combine(shotDir, "copy.jpg");
        var bmpPath = Path.Combine(shotDir, "copy.bmp");
        await svc.SaveAsAsync(pngRes.PngPreviewBytes, jpgPath, ScreenshotFormat.Jpg);
        await svc.SaveAsAsync(pngRes.PngPreviewBytes, bmpPath, ScreenshotFormat.Bmp);

        Assert.True(new FileInfo(jpgPath).Length > 100);
        Assert.True(new FileInfo(bmpPath).Length > 1000);
    }

    [Fact]
    public async Task EndToEnd_RecordingAndVideoTools_Pipeline()
    {
        var locator = new FfmpegLocator();
        var detector = new HardwareEncoderDetector(locator, _logger);
        var encoder = new FfmpegVideoEncoder(locator, detector, _logger);
        var repo = new SqliteRecordingRepository(_logger, Path.Combine(_tempDir, "e2e.db"));
        using var capture = new ScreenCaptureEngine(_logger);
        using var audio = new WasapiAudioCaptureService(_logger);
        using var orchestrator = new RecordingOrchestrator(capture, audio, encoder, repo, _logger);

        var outDir = Path.Combine(_tempDir, "videos");
        var config = new RecordingConfiguration
        {
            Mode = RecordingMode.CustomRegion,
            BackendPreference = CaptureBackendPreference.Auto,
            CustomRegion = new CaptureRect(0, 0, 640, 360),
            ResolutionPreset = VideoResolutionPreset.Original,
            Fps = 30,
            Format = VideoContainerFormat.Mp4,
            Codec = VideoCodec.H264,
            Quality = QualityPreset.Medium,
            PreferredHardwareEncoder = HardwareEncoderType.Auto,
            AudioMode = AudioCaptureMode.None,
            OutputDirectory = outDir,
            FileNameTemplate = "e2e_clip"
        };

        await orchestrator.StartAsync(config);
        await Task.Delay(1200);
        orchestrator.Pause();
        await Task.Delay(250);
        orchestrator.Resume();
        await Task.Delay(600);
        var record = await orchestrator.StopAsync();

        Assert.NotNull(record);
        Assert.True(File.Exists(record!.FilePath), "Recorded MP4 file must exist.");
        Assert.True(record.FileSizeBytes > 1000, "Recorded MP4 must have valid encoded data.");
        Assert.Equal(640, record.Width);
        Assert.Equal(360, record.Height);
        Assert.True(File.Exists(record.ThumbnailPath), "Recording thumbnail must be generated.");

        // Verify Video Tools on the real recorded clip
        var tools = new FfmpegVideoToolsService(locator, encoder, _logger);

        var trimmed = await tools.TrimAsync(
            record.FilePath,
            Path.Combine(outDir, "trimmed.mp4"),
            TimeSpan.Zero,
            TimeSpan.FromSeconds(1),
            streamCopy: false);
        Assert.True(new FileInfo(trimmed).Length > 1000);

        var cropped = await tools.CropAsync(
            record.FilePath,
            Path.Combine(outDir, "cropped.mp4"),
            new CaptureRect(20, 20, 320, 240));
        var cropMeta = await encoder.ProbeVideoAsync(cropped);
        Assert.NotNull(cropMeta);
        Assert.Equal(320, cropMeta!.Width);
        Assert.Equal(240, cropMeta.Height);

        var converted = await tools.ConvertFormatAsync(
            record.FilePath,
            Path.Combine(outDir, "converted.mkv"),
            VideoContainerFormat.Mkv,
            VideoCodec.H264);
        Assert.True(new FileInfo(converted).Length > 1000);

        var compressed = await tools.CompressVideoAsync(
            record.FilePath,
            Path.Combine(outDir, "compressed.mp4"),
            crf: 30,
            targetMaxHeight: 240);
        Assert.True(new FileInfo(compressed).Length > 500);

        var merged = await tools.MergeVideosAsync(
            [trimmed, trimmed],
            Path.Combine(outDir, "merged.mp4"));
        Assert.True(new FileInfo(merged).Length > 1000);
    }

    [Fact]
    public async Task UpdateService_DetectsNewerVersionAndDownloadsMsiPayload()
    {
        var svc = new UpdateService(_logger);
        var fakeMsi = Path.Combine(_tempDir, "SparkRecorder-2.0.0-x64.msi");
        await File.WriteAllBytesAsync(fakeMsi, new byte[4096]);

        // Test GitHub Releases API JSON format
        var manifestPath = Path.Combine(_tempDir, "latest.json");
        var json = $$"""
            {
              "tag_name": "v2.0.0",
              "body": "Major update",
              "assets": [
                { "name": "SparkRecorder-2.0.0-x64.msi", "browser_download_url": "{{new Uri(fakeMsi).AbsoluteUri}}" }
              ]
            }
            """;
        await File.WriteAllTextAsync(manifestPath, json);

        var check = await svc.CheckForUpdatesAsync(manifestPath);
        Assert.True(check.IsUpdateAvailable);
        Assert.Equal("2.0.0", check.LatestVersion);
        Assert.False(string.IsNullOrWhiteSpace(check.DownloadUrl));

        double lastProgress = 0;
        var stagedPath = await svc.DownloadUpdateAsync(
            check.DownloadUrl,
            check.LatestVersion,
            new Progress<double>(p => lastProgress = p));

        Assert.True(File.Exists(stagedPath));
        Assert.Equal(4096, new FileInfo(stagedPath).Length);
        Assert.Equal(100, lastProgress);
        try { File.Delete(stagedPath); } catch { }
    }
}
