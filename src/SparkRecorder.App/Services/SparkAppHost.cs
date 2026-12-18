using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using SparkRecorder.Audio;
using SparkRecorder.Capture;
using SparkRecorder.Core.Interfaces;
using SparkRecorder.Core.Models;
using SparkRecorder.Core.Services;
using SparkRecorder.Encoder;
using SparkRecorder.Screenshots;
using SparkRecorder.Settings;
using SparkRecorder.Storage;
using SparkRecorder.VideoTools;
using Windows.UI;

namespace SparkRecorder.App.Services;

public sealed class SparkAppHost
{
    public static SparkAppHost Instance { get; } = new();

    public IServiceProvider Services { get; }
    public ILoggerService Logger => Services.GetRequiredService<ILoggerService>();
    public ISettingsService SettingsService => Services.GetRequiredService<ISettingsService>();
    public IRecordingRepository Repository => Services.GetRequiredService<IRecordingRepository>();
    public IScreenCaptureEngine CaptureEngine => Services.GetRequiredService<IScreenCaptureEngine>();
    public IWebcamCaptureService WebcamService => Services.GetRequiredService<IWebcamCaptureService>();
    public IAudioCaptureService AudioService => Services.GetRequiredService<IAudioCaptureService>();
    public IFfmpegLocator FfmpegLocator => Services.GetRequiredService<IFfmpegLocator>();
    public IHardwareEncoderDetector EncoderDetector => Services.GetRequiredService<IHardwareEncoderDetector>();
    public IVideoEncoder VideoEncoder => Services.GetRequiredService<IVideoEncoder>();
    public IScreenshotService ScreenshotService => Services.GetRequiredService<IScreenshotService>();
    public IVideoToolsService VideoToolsService => Services.GetRequiredService<IVideoToolsService>();
    public IRecordingOrchestrator Orchestrator => Services.GetRequiredService<IRecordingOrchestrator>();
    public IUpdateService UpdateService => Services.GetRequiredService<IUpdateService>();
    public GlobalHotkeyService HotkeyService => Services.GetRequiredService<GlobalHotkeyService>();
    public TrayIconService TrayService => Services.GetRequiredService<TrayIconService>();

    public RecordingConfiguration ActiveConfig { get; } = new();
    public MainWindow? MainWindow { get; set; }
    public IReadOnlyList<EncoderCapability> DetectedEncoders { get; private set; } = [];

    public event Action<string>? NavigateRequested;
    public event Action<string, string>? StatusToastRequested;

    private SparkAppHost()
    {
        var sc = new ServiceCollection();
        sc.AddSingleton<ILoggerService>(_ => new SparkLogger());
        sc.AddSingleton<ISettingsService, SqliteSettingsService>();
        sc.AddSingleton<IRecordingRepository, SqliteRecordingRepository>();
        sc.AddSingleton<IScreenCaptureEngine, ScreenCaptureEngine>();
        sc.AddSingleton<IWebcamCaptureService, WebcamCaptureService>();
        sc.AddSingleton<IAudioCaptureService, WasapiAudioCaptureService>();
        sc.AddSingleton<IFfmpegLocator, FfmpegLocator>();
        sc.AddSingleton<IHardwareEncoderDetector, HardwareEncoderDetector>();
        sc.AddSingleton<IVideoEncoder, FfmpegVideoEncoder>();
        sc.AddSingleton<IScreenshotService, ScreenshotService>();
        sc.AddSingleton<IVideoToolsService, FfmpegVideoToolsService>();
        sc.AddSingleton<IRecordingOrchestrator, RecordingOrchestrator>();
        sc.AddSingleton<IUpdateService, UpdateService>();
        sc.AddSingleton<GlobalHotkeyService>();
        sc.AddSingleton<TrayIconService>();
        Services = sc.BuildServiceProvider();
    }

    public async Task InitializeAsync()
    {
        Logger.Info("App", "Initializing Spark Recorder...");
        var settings = await SettingsService.LoadAsync();
        await Repository.InitializeAsync();
        SyncConfigFromSettings(settings);

        // Detect GPU hardware encoders asynchronously in background
        _ = Task.Run(async () =>
        {
            try
            {
                DetectedEncoders = await EncoderDetector.DetectCapabilitiesAsync();
            }
            catch (Exception ex)
            {
                Logger.Warn("App", $"Background encoder detection error: {ex.Message}");
            }
        });
    }

    public void SyncConfigFromSettings(AppSettings s)
    {
        ActiveConfig.Mode = s.DefaultRecordingMode;
        ActiveConfig.BackendPreference = s.DefaultCaptureBackend;
        ActiveConfig.ResolutionPreset = s.DefaultResolution;
        ActiveConfig.Fps = s.DefaultFps;
        ActiveConfig.Format = s.DefaultFormat;
        ActiveConfig.Codec = s.DefaultCodec;
        ActiveConfig.Quality = s.DefaultQuality;
        ActiveConfig.CustomBitrateKbps = s.CustomBitrateKbps;
        ActiveConfig.PreferredHardwareEncoder = s.PreferredHardwareEncoder;
        ActiveConfig.AudioMode = s.DefaultAudioMode;
        ActiveConfig.SystemAudioDeviceId = s.DefaultSystemAudioId;
        ActiveConfig.MicrophoneDeviceId = s.DefaultMicrophoneId;
        ActiveConfig.OutputMonitorDeviceId = s.DefaultOutputMonitorId;
        ActiveConfig.MicrophoneVolume = s.MicrophoneVolume;
        ActiveConfig.AudioBitrateKbps = s.AudioQualityBitrateKbps;
        ActiveConfig.SeparateAudioTracks = s.SeparateAudioTracks;
        ActiveConfig.EnableMicrophoneMonitoring = s.EnableMicrophoneMonitoring;
        ActiveConfig.ExcludeControlBarFromCapture = s.ExcludeControlBarFromCapture;
        ActiveConfig.OutputDirectory = s.OutputDirectory;
        ActiveConfig.FileNameTemplate = s.FileNameTemplate;
        ActiveConfig.Webcam = s.Webcam;
    }

    public void RequestNavigation(string pageTag) => NavigateRequested?.Invoke(pageTag);

    public void Notify(string title, string message)
    {
        StatusToastRequested?.Invoke(title, message);
        if (SettingsService.Current.ShowNotifications)
        {
            TrayService.ShowBalloon(title, message);
        }
    }

    public void ApplyThemeAndAccent(AppSettings settings)
    {
        if (MainWindow?.Content is FrameworkElement root)
        {
            var theme = settings.Theme switch
            {
                AppThemeMode.Light => ElementTheme.Light,
                AppThemeMode.Dark => ElementTheme.Dark,
                _ => ElementTheme.Default
            };
            root.RequestedTheme = theme;
            MainWindow.ApplyCaptionColorsForTheme(theme);
        }

        if (TryParseHexColor(settings.AccentColorHex, out var accent))
        {
            Application.Current.Resources["SparkAccentColor"] = accent;
            Application.Current.Resources["SparkAccentBrush"] = new SolidColorBrush(accent);
            Application.Current.Resources["SystemAccentColor"] = accent;
        }
    }

    public static bool TryParseHexColor(string? hex, out Color color)
    {
        color = Color.FromArgb(255, 37, 99, 235);
        if (string.IsNullOrWhiteSpace(hex)) return false;
        var clean = hex.Trim().TrimStart('#');
        if (clean.Length == 6 &&
            byte.TryParse(clean[0..2], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
            byte.TryParse(clean[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g) &&
            byte.TryParse(clean[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            color = Color.FromArgb(255, r, g, b);
            return true;
        }
        return false;
    }
}
