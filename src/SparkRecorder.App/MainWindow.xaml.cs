using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SparkRecorder.App.Pages;
using SparkRecorder.App.Services;
using SparkRecorder.App.Windows;
using SparkRecorder.Core.Models;
using Windows.Graphics;
using Windows.UI;

namespace SparkRecorder.App;

public sealed partial class MainWindow : Window
{
    private RecordingOverlayWindow? _recordingOverlay;
    private AnnotationOverlayWindow? _annotationOverlay;
    private WebcamOverlayWindow? _webcamOverlay;
    private bool _isExplicitExit;

    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        WindowInterop.SetWindowIcon(this);

        var appWin = WindowInterop.GetAppWindow(this);
        appWin.Resize(new SizeInt32(1180, 760));
        ConfigureCaptionButtons(appWin, ElementTheme.Dark);
        appWin.Closing += OnAppWindowClosing;

        var hwnd = WindowInterop.GetHwnd(this);
        var host = SparkAppHost.Instance;

        // Global Hotkeys + System Tray via shared native WndProc
        host.HotkeyService.Attach(hwnd);
        host.HotkeyService.ApplyBindings(host.SettingsService.Current);
        host.HotkeyService.StartStopTriggered += () => DispatcherQueue.TryEnqueue(() => _ = ToggleStartStopRecordingAsync());
        host.HotkeyService.PauseResumeTriggered += () => DispatcherQueue.TryEnqueue(TogglePauseResumeRecording);
        host.HotkeyService.ScreenshotTriggered += () => DispatcherQueue.TryEnqueue(() => _ = CaptureQuickScreenshotAsync(ScreenshotMode.FullScreen));

        host.TrayService.Initialize(hwnd);
        host.HotkeyService.CustomMessageHandler = host.TrayService.HandleWindowMessage;
        host.TrayService.OpenRequested += () => DispatcherQueue.TryEnqueue(() => WindowInterop.ShowAndFocusWindow(this));
        host.TrayService.ToggleRecordingRequested += () => DispatcherQueue.TryEnqueue(() => _ = ToggleStartStopRecordingAsync());
        host.TrayService.ScreenshotRequested += () => DispatcherQueue.TryEnqueue(() => _ = CaptureQuickScreenshotAsync(ScreenshotMode.FullScreen));
        host.TrayService.ExitRequested += () => DispatcherQueue.TryEnqueue(ExitApplication);

        host.Orchestrator.StateChanged += OnRecordingStateChanged;
        host.Orchestrator.StatsUpdated += OnRecordingStatsUpdated;
        host.Orchestrator.RecordingCompleted += OnRecordingCompleted;
        host.Orchestrator.ErrorOccurred += OnRecordingError;
        host.NavigateRequested += tag => DispatcherQueue.TryEnqueue(() => NavigateTo(tag));
        host.StatusToastRequested += (title, msg) => DispatcherQueue.TryEnqueue(() => ShowToast(title, msg));

        NavView.SelectedItem = NavView.MenuItems[0];
        ContentFrame.Navigate(typeof(ScreenRecordingPage));

        _ = RefreshTopBarGpuStatusAsync();
    }

    public void ApplyCaptionColorsForTheme(ElementTheme theme)
    {
        ConfigureCaptionButtons(WindowInterop.GetAppWindow(this), theme);
    }

    private static void ConfigureCaptionButtons(AppWindow appWin, ElementTheme theme)
    {
        try
        {
            var isLight = theme == ElementTheme.Light;
            var tb = appWin.TitleBar;
            tb.ExtendsContentIntoTitleBar = true;
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;
            tb.ButtonForegroundColor = isLight ? Color.FromArgb(255, 15, 23, 42) : Color.FromArgb(255, 226, 232, 240);
            tb.ButtonHoverBackgroundColor = isLight ? Color.FromArgb(255, 226, 232, 240) : Color.FromArgb(255, 30, 41, 66);
            tb.ButtonHoverForegroundColor = isLight ? Color.FromArgb(255, 15, 23, 42) : Colors.White;
            tb.ButtonPressedBackgroundColor = Color.FromArgb(255, 37, 99, 235);
            tb.ButtonPressedForegroundColor = Colors.White;
            tb.ButtonInactiveForegroundColor = Color.FromArgb(255, 100, 116, 139);
        }
        catch { }
    }

    private async Task RefreshTopBarGpuStatusAsync()
    {
        try
        {
            var caps = await SparkAppHost.Instance.EncoderDetector.DetectCapabilitiesAsync();
            var hw = caps.Where(c => c.IsAvailable && c.IsHardwareAccelerated)
                .Select(c => c.Type switch
                {
                    HardwareEncoderType.Nvenc => "NVENC",
                    HardwareEncoderType.QuickSync => "QSV",
                    HardwareEncoderType.Amf => "AMF",
                    HardwareEncoderType.MediaFoundation => "MF",
                    _ => c.Type.ToString()
                })
                .Distinct()
                .ToList();

            DispatcherQueue.TryEnqueue(() =>
            {
                if (hw.Count > 0)
                {
                    GpuStatusLabel.Text = $"GPU: {string.Join("/", hw.Take(2))}";
                    GpuStatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Color.FromArgb(255, 16, 185, 129));
                }
                else
                {
                    GpuStatusLabel.Text = "CPU x264";
                    GpuStatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Color.FromArgb(255, 59, 130, 246));
                }
            });
        }
        catch { }
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!_isExplicitExit && SparkAppHost.Instance.SettingsService.Current.MinimizeToSystemTray)
        {
            args.Cancel = true;
            WindowInterop.HideWindow(this);
            SparkAppHost.Instance.Notify("Spark Recorder", "Minimized to system tray. Press F9 to start recording anytime.");
            return;
        }

        CleanupAllOverlaysAndServices();
    }

    public void ExitApplication()
    {
        _isExplicitExit = true;
        CleanupAllOverlaysAndServices();
        Close();
    }

    private void CleanupAllOverlaysAndServices()
    {
        try { _recordingOverlay?.Close(); } catch { }
        try { _annotationOverlay?.Close(); } catch { }
        try { _webcamOverlay?.Close(); } catch { }
        SparkAppHost.Instance.HotkeyService.Dispose();
        SparkAppHost.Instance.TrayService.Dispose();
        SparkAppHost.Instance.AudioService.Dispose();
        SparkAppHost.Instance.WebcamService.Dispose();
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem item && item.Tag is string tag)
        {
            NavigateTo(tag, selectMenuItem: false);
        }
    }

    public void NavigateTo(string tag, bool selectMenuItem = true)
    {
        var pageType = tag switch
        {
            "home" or "screen" => typeof(ScreenRecordingPage),
            "audio" => typeof(AudioRecordingPage),
            "history" => typeof(RecordingHistoryPage),
            "tools" => typeof(VideoToolsPage),
            "settings" => typeof(SettingsPage),
            "about" => typeof(AboutPage),
            _ => typeof(ScreenRecordingPage)
        };

        if (ContentFrame.CurrentSourcePageType != pageType)
            ContentFrame.Navigate(pageType, null, new Microsoft.UI.Xaml.Media.Animation.EntranceNavigationTransitionInfo());

        if (selectMenuItem)
        {
            foreach (var obj in NavView.MenuItems.Concat(NavView.FooterMenuItems))
            {
                if (obj is NavigationViewItem nvi && nvi.Tag as string == tag)
                {
                    NavView.SelectedItem = nvi;
                    break;
                }
            }
        }
    }

    private void TopBarFloatingBar_Click(object sender, RoutedEventArgs e) => ShowFloatingControls();

    private async void TopBarScreenshot_Click(object sender, RoutedEventArgs e) =>
        await CaptureQuickScreenshotAsync(ScreenshotMode.FullScreen);

    private void TopBarAnnotate_Click(object sender, RoutedEventArgs e) => ToggleAnnotationOverlay();

    public async Task ToggleStartStopRecordingAsync()
    {
        var orch = SparkAppHost.Instance.Orchestrator;
        if (orch.State is RecordingState.Recording or RecordingState.Paused)
            await StopRecordingFromUiAsync();
        else if (orch.State == RecordingState.Idle)
            await StartRecordingFromUiAsync();
    }

    public async Task StartRecordingFromUiAsync(RecordingConfiguration? overrideConfig = null)
    {
        var host = SparkAppHost.Instance;
        if (!host.FfmpegLocator.IsAvailable)
        {
            ShowToast("FFmpeg Required", "FFmpeg was not detected. Place ffmpeg.exe in the app folder or install via WinGet.", InfoBarSeverity.Error);
            return;
        }

        var config = overrideConfig ?? host.ActiveConfig;

        if (!config.AudioOnly && config.Mode == RecordingMode.SelectArea && !config.CustomRegion.IsValid)
        {
            var picked = await PickScreenRegionAsync(config.CustomRegion);
            if (picked is null) return;
            config.CustomRegion = picked.Value;
        }

        EnsureRecordingOverlayVisible();

        if (!config.AudioOnly && config.Webcam.Enabled)
        {
            await EnsureWebcamOverlayAsync(true);
        }

        try
        {
            await host.Orchestrator.StartAsync(config);
            host.TrayService.UpdateTooltip("Spark Recorder – Recording...");
        }
        catch (Exception ex)
        {
            ShowToast("Recording Error", ex.Message, InfoBarSeverity.Error);
        }
    }

    public void TogglePauseResumeRecording()
    {
        var orch = SparkAppHost.Instance.Orchestrator;
        if (orch.State == RecordingState.Recording) orch.Pause();
        else if (orch.State == RecordingState.Paused) orch.Resume();
    }

    public async Task StopRecordingFromUiAsync()
    {
        await SparkAppHost.Instance.Orchestrator.StopAsync();
        SparkAppHost.Instance.TrayService.UpdateTooltip("Spark Recorder");
        CloseOverlaySafe(ref _annotationOverlay);
    }

    public async Task<CaptureRect?> PickScreenRegionAsync(CaptureRect initial)
    {
        var selector = new RegionSelectorWindow(initial);
        return await selector.PickRegionAsync();
    }

    public async Task CaptureQuickScreenshotAsync(ScreenshotMode mode, ScreenshotFormat format = ScreenshotFormat.Png)
    {
        var host = SparkAppHost.Instance;
        CaptureRect? region = null;
        if (mode == ScreenshotMode.SelectedArea)
        {
            region = await PickScreenRegionAsync(host.ActiveConfig.CustomRegion);
            if (region is null) return;
        }

        try
        {
            var result = await host.ScreenshotService.CaptureAsync(
                mode,
                format,
                host.SettingsService.Current.ScreenshotDirectory,
                region,
                host.ActiveConfig.MonitorIndex);

            var preview = new ScreenshotPreviewWindow(result);
            preview.Activate();
            host.Notify("Screenshot Saved", $"{result.Width}×{result.Height} saved to {Path.GetFileName(result.FilePath)}");
        }
        catch (Exception ex)
        {
            ShowToast("Screenshot Error", ex.Message, InfoBarSeverity.Error);
        }
    }

    public void ToggleAnnotationOverlay()
    {
        if (_annotationOverlay is not null)
        {
            CloseOverlaySafe(ref _annotationOverlay);
            _recordingOverlay?.UpdateToolHighlights(_webcamOverlay is not null, false);
            return;
        }

        var controlBarHwnd = _recordingOverlay is not null ? WindowInterop.GetHwnd(_recordingOverlay) : nint.Zero;
        _annotationOverlay = new AnnotationOverlayWindow(controlBarHwnd);
        _annotationOverlay.Closed += (_, _) =>
        {
            _annotationOverlay = null;
            _recordingOverlay?.UpdateToolHighlights(_webcamOverlay is not null, false);
        };
        _annotationOverlay.Activate();
        _recordingOverlay?.UpdateToolHighlights(_webcamOverlay is not null, true);
    }

    public async Task EnsureWebcamOverlayAsync(bool show)
    {
        if (!show)
        {
            CloseOverlaySafe(ref _webcamOverlay);
            _recordingOverlay?.UpdateToolHighlights(false, _annotationOverlay is not null);
            return;
        }

        var webcamSettings = SparkAppHost.Instance.ActiveConfig.Webcam;
        if (_webcamOverlay is null)
        {
            _webcamOverlay = new WebcamOverlayWindow(webcamSettings);
            _webcamOverlay.Closed += (_, _) =>
            {
                _webcamOverlay = null;
                _recordingOverlay?.UpdateToolHighlights(false, _annotationOverlay is not null);
            };
            _webcamOverlay.Activate();
            await _webcamOverlay.StartCameraAsync();
        }
        else
        {
            _webcamOverlay.ApplyAppearance(webcamSettings);
        }
        _recordingOverlay?.UpdateToolHighlights(true, _annotationOverlay is not null);
    }

    public void ShowFloatingControls() => EnsureRecordingOverlayVisible();

    public void ApplyExcludeFromCaptureSetting(bool exclude)
    {
        if (_recordingOverlay is not null)
            WindowInterop.SetExcludeFromCapture(_recordingOverlay, exclude);
        if (_annotationOverlay is not null)
            WindowInterop.SetExcludeFromCapture(_annotationOverlay, exclude);
    }

    private void EnsureRecordingOverlayVisible()
    {
        if (_recordingOverlay is null)
        {
            _recordingOverlay = new RecordingOverlayWindow(
                onStart: () => _ = StartRecordingFromUiAsync(),
                onPause: () => SparkAppHost.Instance.Orchestrator.Pause(),
                onResume: () => SparkAppHost.Instance.Orchestrator.Resume(),
                onStop: () => _ = StopRecordingFromUiAsync(),
                onScreenshot: () => _ = CaptureQuickScreenshotAsync(ScreenshotMode.FullScreen),
                onToggleAnnotation: ToggleAnnotationOverlay,
                onToggleWebcam: () => _ = EnsureWebcamOverlayAsync(_webcamOverlay is null),
                onOpenSettings: () =>
                {
                    WindowInterop.ShowAndFocusWindow(this);
                    NavigateTo("settings");
                });
            _recordingOverlay.Closed += (_, _) => _recordingOverlay = null;
            _recordingOverlay.Activate();
        }
        else
        {
            WindowInterop.ShowWindowNoActivate(_recordingOverlay);
        }
        _recordingOverlay.UpdateStats(SparkAppHost.Instance.Orchestrator.CurrentStats);
        _recordingOverlay.UpdateToolHighlights(_webcamOverlay is not null, _annotationOverlay is not null);
    }

    private void OnRecordingStateChanged(object? sender, RecordingState state)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            LiveTitleBadge.Visibility = (state is RecordingState.Recording or RecordingState.Paused)
                ? Visibility.Visible
                : Visibility.Collapsed;
            LiveTitleDot.Fill = state == RecordingState.Paused
                ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Color.FromArgb(255, 245, 158, 11))
                : new Microsoft.UI.Xaml.Media.SolidColorBrush(Color.FromArgb(255, 255, 38, 54));
            _recordingOverlay?.UpdateStats(SparkAppHost.Instance.Orchestrator.CurrentStats);
        });
    }

    private void OnRecordingStatsUpdated(object? sender, RecordingSessionStats stats)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            LiveTitleTimer.Text = $"{(int)stats.Elapsed.TotalHours:00}:{stats.Elapsed.Minutes:00}:{stats.Elapsed.Seconds:00}";
            _recordingOverlay?.UpdateStats(stats);
        });
    }

    private void OnRecordingCompleted(object? sender, RecordingRecord record)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            SparkAppHost.Instance.Notify("Recording Saved", $"{record.Name} ({SparkRecorder.Core.Services.SparkFormatters.FormatFileSize(record.FileSizeBytes)})");
        });
    }

    private void OnRecordingError(object? sender, string error)
    {
        DispatcherQueue.TryEnqueue(() => ShowToast("Recording Notice", error, InfoBarSeverity.Error));
    }

    public void ShowToast(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Success)
    {
        ToastInfoBar.Title = title;
        ToastInfoBar.Message = message;
        ToastInfoBar.Severity = severity;
        ToastInfoBar.IsOpen = true;
    }

    private static void CloseOverlaySafe<T>(ref T? win) where T : Window
    {
        if (win is null) return;
        try { win.Close(); } catch { }
        win = null;
    }
}
