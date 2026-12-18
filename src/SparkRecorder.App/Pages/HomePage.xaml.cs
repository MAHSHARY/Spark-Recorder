using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using SparkRecorder.App.Services;
using SparkRecorder.Core.Models;
using SparkRecorder.Core.Services;
using Windows.UI;

namespace SparkRecorder.App.Pages;

public sealed partial class HomePage : Page
{
    public sealed record RecentItemVm(string Id, string Name, string FilePath, string Subtitle, string SizeText);

    private static readonly SolidColorBrush ActiveBorder = new(Color.FromArgb(255, 59, 130, 246));
    private static readonly SolidColorBrush IdleBorder = new(Color.FromArgb(255, 43, 53, 86));

    public HomePage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Enabled;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        SparkAppHost.Instance.Orchestrator.StateChanged += OnStateChanged;
        SparkAppHost.Instance.Orchestrator.RecordingCompleted += OnRecordingCompleted;
        await RefreshDashboardAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        SparkAppHost.Instance.Orchestrator.StateChanged -= OnStateChanged;
        SparkAppHost.Instance.Orchestrator.RecordingCompleted -= OnRecordingCompleted;
    }

    private void OnStateChanged(object? sender, RecordingState state)
    {
        DispatcherQueue.TryEnqueue(UpdateHeroButtonState);
    }

    private void OnRecordingCompleted(object? sender, RecordingRecord record)
    {
        DispatcherQueue.TryEnqueue(() => _ = RefreshDashboardAsync());
    }

    private async Task RefreshDashboardAsync()
    {
        var host = SparkAppHost.Instance;
        var cfg = host.ActiveConfig;

        var resLabel = cfg.ResolutionPreset switch
        {
            VideoResolutionPreset.P480 => "480p",
            VideoResolutionPreset.P720 => "720p",
            VideoResolutionPreset.P1080 => "1080p",
            VideoResolutionPreset.P1440 => "1440p",
            VideoResolutionPreset.Uhd4K => "4K",
            _ => "Original"
        };
        FooterVideoQualityText.Text = $"{resLabel} · {cfg.Fps} FPS";

        var audioSummary = cfg.AudioMode switch
        {
            AudioCaptureMode.SystemAndMicrophone => "System + Mic",
            AudioCaptureMode.SystemAudio => "System Audio",
            AudioCaptureMode.Microphone => "Microphone",
            _ => "Video Only"
        };
        var modeSummary = cfg.AudioOnly ? "Audio Only" : cfg.Mode.ToString();
        ActiveModeText.Text = $"{modeSummary} • {audioSummary} • Press F9";

        AreaSubtitle.Text = cfg.CustomRegion.IsValid ? $"{cfg.CustomRegion.Width}×{cfg.CustomRegion.Height} region" : "Drag resizable region";
        WebcamCardStatus.Text = cfg.Webcam.Enabled ? "Overlay: Active" : "Overlay: Off";

        UpdateCardHighlights();
        UpdateHeroButtonState();

        var stats = await host.Repository.GetStatsAsync();
        StatCountText.Text = stats.TotalRecordings.ToString();
        StatDurationText.Text = SparkFormatters.FormatDuration(stats.TotalDuration);
        StatSizeText.Text = SparkFormatters.FormatFileSize(stats.TotalSizeBytes);

        var outDir = host.SettingsService.Current.OutputDirectory;
        var storage = await Task.Run(() => host.Repository.GetStorageInfo(outDir));
        StorageProgress.Value = storage.UsedPercentage;
        StorageFreeText.Text = $"Free Space: {SparkFormatters.FormatFileSize(storage.FreeBytes)}";

        var recent = await host.Repository.QueryAsync(null, RecordingSortField.DateDescending);
        var top = recent.Take(5).Select(r => new RecentItemVm(
            r.Id,
            r.Name,
            r.FilePath,
            $"{r.ResolutionText} • {SparkFormatters.FormatDuration(r.Duration)} • {r.Format} • {r.CreatedAtUtc.ToLocalTime():g}",
            SparkFormatters.FormatFileSize(r.FileSizeBytes))).ToList();

        RecentList.ItemsSource = top;
        EmptyRecentText.Visibility = top.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateCardHighlights()
    {
        var cfg = SparkAppHost.Instance.ActiveConfig;
        CardFullScreen.BorderBrush = (!cfg.AudioOnly && cfg.Mode == RecordingMode.FullScreen) ? ActiveBorder : IdleBorder;
        CardSelectArea.BorderBrush = (!cfg.AudioOnly && cfg.Mode is RecordingMode.SelectArea or RecordingMode.CustomRegion) ? ActiveBorder : IdleBorder;
        CardWebcam.BorderBrush = cfg.Webcam.Enabled ? ActiveBorder : IdleBorder;
        CardAudioOnly.BorderBrush = cfg.AudioOnly ? ActiveBorder : IdleBorder;
    }

    private static readonly SolidColorBrush StartBlueBrush = new(Color.FromArgb(255, 29, 99, 255));
    private static readonly SolidColorBrush StopRedBrush = new(Color.FromArgb(255, 239, 68, 68));

    private void UpdateHeroButtonState()
    {
        var state = SparkAppHost.Instance.Orchestrator.State;
        var recording = state is RecordingState.Recording or RecordingState.Paused;
        HeroStartLabel.Text = recording ? "Stop Recording" : "Start Recording";
        HeroStartIcon.Glyph = recording ? "\uE71A" : "\uE768";
        HeroStartBtn.Background = recording ? StopRedBrush : StartBlueBrush;
        BigRecordInnerDot.Visibility = recording ? Visibility.Collapsed : Visibility.Visible;
        BigStopInnerSquare.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void HeroStartBtn_Click(object sender, RoutedEventArgs e)
    {
        HeroStartBtn.IsEnabled = false;
        BigRecordCircleBtn.IsEnabled = false;
        try
        {
            if (SparkAppHost.Instance.MainWindow is { } mw)
                await mw.ToggleStartStopRecordingAsync();
        }
        finally
        {
            HeroStartBtn.IsEnabled = true;
            BigRecordCircleBtn.IsEnabled = true;
            UpdateHeroButtonState();
        }
    }

    private async void QuickFullScreen_Click(object sender, RoutedEventArgs e)
    {
        SparkAppHost.Instance.ActiveConfig.AudioOnly = false;
        SparkAppHost.Instance.ActiveConfig.Mode = RecordingMode.FullScreen;
        await RefreshDashboardAsync();
    }

    private async void QuickArea_Click(object sender, RoutedEventArgs e)
    {
        if (SparkAppHost.Instance.MainWindow is not { } mw) return;
        var rect = await mw.PickScreenRegionAsync(SparkAppHost.Instance.ActiveConfig.CustomRegion);
        if (rect is null) return;
        SparkAppHost.Instance.ActiveConfig.AudioOnly = false;
        SparkAppHost.Instance.ActiveConfig.Mode = RecordingMode.SelectArea;
        SparkAppHost.Instance.ActiveConfig.CustomRegion = rect.Value;
        await RefreshDashboardAsync();
    }

    private async void QuickWebcam_Click(object sender, RoutedEventArgs e)
    {
        var wc = SparkAppHost.Instance.ActiveConfig.Webcam;
        wc.Enabled = !wc.Enabled;
        if (SparkAppHost.Instance.MainWindow is { } mw)
            await mw.EnsureWebcamOverlayAsync(wc.Enabled);
        await RefreshDashboardAsync();
    }

    private async void QuickAudio_Click(object sender, RoutedEventArgs e)
    {
        var cfg = SparkAppHost.Instance.ActiveConfig;
        cfg.AudioOnly = !cfg.AudioOnly;
        if (cfg.AudioOnly && cfg.AudioMode == AudioCaptureMode.None)
            cfg.AudioMode = AudioCaptureMode.SystemAndMicrophone;
        await RefreshDashboardAsync();
    }

    private async void QuickRes_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item && item.Tag is string tag && Enum.TryParse<VideoResolutionPreset>(tag, out var res))
        {
            SparkAppHost.Instance.ActiveConfig.ResolutionPreset = res;
            await RefreshDashboardAsync();
        }
    }

    private async void QuickFps_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item && item.Tag is string tag && int.TryParse(tag, out var fps))
        {
            SparkAppHost.Instance.ActiveConfig.Fps = fps;
            await RefreshDashboardAsync();
        }
    }

    private void OpenOutputFolder_Click(object sender, RoutedEventArgs e) =>
        WindowInterop.RevealInExplorer(SparkAppHost.Instance.SettingsService.Current.OutputDirectory);

    private void RecentList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (RecentList.SelectedItem is RecentItemVm vm)
            WindowInterop.OpenFileWithDefaultApp(vm.FilePath);
    }

    private void GoScreenSettings_Click(object sender, RoutedEventArgs e) => SparkAppHost.Instance.RequestNavigation("screen");
    private void GoAudioSettings_Click(object sender, RoutedEventArgs e) => SparkAppHost.Instance.RequestNavigation("audio");
    private void GoVideoTools_Click(object sender, RoutedEventArgs e) => SparkAppHost.Instance.RequestNavigation("tools");
    private void GoHistory_Click(object sender, RoutedEventArgs e) => SparkAppHost.Instance.RequestNavigation("history");
}
