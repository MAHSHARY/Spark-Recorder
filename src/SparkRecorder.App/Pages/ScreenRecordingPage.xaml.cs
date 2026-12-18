using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using SparkRecorder.App.Services;
using SparkRecorder.Core.Models;
using Windows.Storage.Streams;

namespace SparkRecorder.App.Pages;

public sealed partial class ScreenRecordingPage : Page
{
    private bool _loading;
    private IReadOnlyList<DisplayInfo> _displays = [];
    private IReadOnlyList<WindowInfo> _windows = [];
    private IReadOnlyList<WebcamDeviceInfo> _webcams = [];

    public ScreenRecordingPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Enabled;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        SparkAppHost.Instance.Orchestrator.StateChanged += OnOrchestratorStateChanged;
        await LoadPageAsync();
        UpdateRecordButtonLabel();
        _ = RefreshSourcePreviewAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        SparkAppHost.Instance.Orchestrator.StateChanged -= OnOrchestratorStateChanged;
    }

    private void OnOrchestratorStateChanged(object? sender, RecordingState state)
    {
        DispatcherQueue.TryEnqueue(UpdateRecordButtonLabel);
    }

    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush StartCaptureBrush = new(global::Windows.UI.Color.FromArgb(255, 29, 99, 255));
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush StopCaptureBrush = new(global::Windows.UI.Color.FromArgb(255, 239, 68, 68));

    private void UpdateRecordButtonLabel()
    {
        var st = SparkAppHost.Instance.Orchestrator.State;
        var recording = st is RecordingState.Recording or RecordingState.Paused;
        RecordBtn.Content = recording ? "Stop Capture (F9)" : "Start Capture (F9)";
        RecordBtn.Background = recording ? StopCaptureBrush : StartCaptureBrush;
    }

    private async Task RefreshSourcePreviewAsync()
    {
        try
        {
            var host = SparkAppHost.Instance;
            var bounds = await Task.Run(() => host.CaptureEngine.ResolveCaptureBounds(host.ActiveConfig));
            PreviewMetaBadge.Text = $"{bounds.Width}×{bounds.Height} • {host.ActiveConfig.Mode}";
            PreviewDetailsText.Text = $"Capturing {host.ActiveConfig.Mode} ({bounds.Width}×{bounds.Height} @ {bounds.X},{bounds.Y}) • {host.ActiveConfig.Fps} FPS • {host.ActiveConfig.Format} ({host.ActiveConfig.Codec})";

            var tempDir = Path.Combine(Path.GetTempPath(), "SparkPreview");
            var shot = await host.ScreenshotService.CaptureAsync(
                ScreenshotMode.SelectedArea,
                ScreenshotFormat.Png,
                tempDir,
                bounds,
                host.ActiveConfig.MonitorIndex);

            if (shot.PngPreviewBytes is { Length: > 0 })
            {
                using var stream = new InMemoryRandomAccessStream();
                using var writer = new DataWriter(stream.GetOutputStreamAt(0));
                writer.WriteBytes(shot.PngPreviewBytes);
                await writer.StoreAsync();
                stream.Seek(0);
                var bmp = new BitmapImage { DecodePixelWidth = 480 };
                await bmp.SetSourceAsync(stream);
                LivePreviewImage.Source = bmp;
            }
            try { if (File.Exists(shot.FilePath)) File.Delete(shot.FilePath); } catch { }
        }
        catch { }
    }

    private async void RefreshPreview_Click(object sender, RoutedEventArgs e) => await RefreshSourcePreviewAsync();

    private async void SavePresetBtn_Click(object sender, RoutedEventArgs e)
    {
        SyncUiToConfig();
        var host = SparkAppHost.Instance;
        var cfg = host.ActiveConfig;
        var s = host.SettingsService.Current;
        s.DefaultRecordingMode = cfg.Mode;
        s.DefaultCaptureBackend = cfg.BackendPreference;
        s.DefaultResolution = cfg.ResolutionPreset;
        s.DefaultFps = cfg.Fps;
        s.DefaultFormat = cfg.Format;
        s.DefaultCodec = cfg.Codec;
        s.DefaultQuality = cfg.Quality;
        s.CustomBitrateKbps = cfg.CustomBitrateKbps;
        s.PreferredHardwareEncoder = cfg.PreferredHardwareEncoder;
        s.ExcludeControlBarFromCapture = cfg.ExcludeControlBarFromCapture;
        s.Webcam = cfg.Webcam;
        await host.SettingsService.SaveAsync(s);
        host.MainWindow?.ShowToast("Studio Preset Saved", "Your capture & encoder settings are now saved as defaults.");
    }

    private async Task LoadPageAsync()
    {
        _loading = true;
        var host = SparkAppHost.Instance;
        var cfg = host.ActiveConfig;

        // Enumerate monitors, windows, and webcams off the UI thread so tab switching stays silky-smooth
        var displaysTask = Task.Run(() => host.CaptureEngine.GetDisplays());
        var windowsTask = Task.Run(() => host.CaptureEngine.GetWindows());
        var webcamsTask = host.WebcamService.GetDevicesAsync();
        await Task.WhenAll(displaysTask, windowsTask, webcamsTask);

        _displays = displaysTask.Result;
        MonitorCombo.ItemsSource = _displays.Select(d => d.DisplayLabel).ToList();
        MonitorCombo.SelectedIndex = Math.Clamp(cfg.MonitorIndex, 0, Math.Max(0, _displays.Count - 1));

        _windows = windowsTask.Result;
        WindowCombo.ItemsSource = _windows.Select(w => w.DisplayLabel).ToList();
        if (_windows.Count > 0)
        {
            var winIdx = cfg.TargetWindowHandle != nint.Zero
                ? _windows.ToList().FindIndex(w => w.Handle == cfg.TargetWindowHandle)
                : -1;
            WindowCombo.SelectedIndex = winIdx >= 0 ? winIdx : 0;
        }

        _webcams = webcamsTask.Result;
        WebcamDeviceCombo.ItemsSource = _webcams.Count > 0
            ? _webcams.Select(w => w.Name).ToList()
            : new List<string> { "No webcam detected" };
        if (_webcams.Count > 0)
        {
            var camIdx = !string.IsNullOrWhiteSpace(cfg.Webcam.DeviceId)
                ? _webcams.ToList().FindIndex(w => string.Equals(w.Id, cfg.Webcam.DeviceId, StringComparison.OrdinalIgnoreCase))
                : -1;
            WebcamDeviceCombo.SelectedIndex = camIdx >= 0 ? camIdx : 0;
        }
        else
        {
            WebcamDeviceCombo.SelectedIndex = 0;
        }

        SelectByTag(ModeCombo, cfg.Mode.ToString());
        SelectByTag(BackendCombo, cfg.BackendPreference.ToString());
        SelectByTag(ResolutionCombo, cfg.ResolutionPreset.ToString());
        SelectByTag(FpsCombo, cfg.Fps.ToString());
        SelectByTag(FormatCombo, cfg.Format.ToString());
        SelectByTag(CodecCombo, cfg.Codec.ToString());
        SelectByTag(QualityCombo, cfg.Quality.ToString());
        SelectByTag(HwEncoderCombo, cfg.PreferredHardwareEncoder.ToString());

        BitrateSlider.Value = cfg.CustomBitrateKbps;
        BitrateLabel.Text = $"Custom Bitrate: {cfg.CustomBitrateKbps:N0} kbps";
        CursorCheck.IsChecked = cfg.CaptureCursor;
        ExcludeBarCheck.IsChecked = cfg.ExcludeControlBarFromCapture;

        RegionXBox.Value = cfg.CustomRegion.X;
        RegionYBox.Value = cfg.CustomRegion.Y;
        RegionWBox.Value = cfg.CustomRegion.Width;
        RegionHBox.Value = cfg.CustomRegion.Height;
        RegionSummaryText.Text = $"Region: {cfg.CustomRegion}";
        CustomRegionPanel.Visibility = cfg.Mode is RecordingMode.CustomRegion or RecordingMode.SelectArea
            ? Visibility.Visible : Visibility.Collapsed;

        WebcamToggle.IsOn = cfg.Webcam.Enabled;
        SelectByTag(WebcamShapeCombo, cfg.Webcam.Shape.ToString());
        SelectByTag(WebcamPosCombo, cfg.Webcam.Position.ToString());
        SelectByTag(WebcamBorderColorCombo, cfg.Webcam.BorderColorHex);
        WebcamSizeSlider.Value = cfg.Webcam.Width;
        WebcamBorderSlider.Value = cfg.Webcam.BorderThickness;

        var hw = host.DetectedEncoders.Where(x => x.IsAvailable && x.IsHardwareAccelerated).Select(x => x.DisplayName).ToList();
        DetectedHwText.Text = hw.Count > 0
            ? $"Active GPU Encoders: {string.Join(" • ", hw.Take(3))}"
            : "Hardware encoders probing / CPU x264 fallback ready.";

        _loading = false;
    }

    private void ConfigControl_Changed(object sender, RoutedEventArgs e) => SyncUiToConfig();
    private void ConfigControl_Changed(object sender, SelectionChangedEventArgs e) => SyncUiToConfig();

    private void SyncUiToConfig()
    {
        if (_loading) return;
        var cfg = SparkAppHost.Instance.ActiveConfig;

        if (GetSelectedTag(ModeCombo) is string mStr && Enum.TryParse<RecordingMode>(mStr, out var mode))
            cfg.Mode = mode;

        if (GetSelectedTag(BackendCombo) is string bStr && Enum.TryParse<CaptureBackendPreference>(bStr, out var backend))
            cfg.BackendPreference = backend;

        if (MonitorCombo.SelectedIndex >= 0 && MonitorCombo.SelectedIndex < _displays.Count)
        {
            cfg.MonitorIndex = MonitorCombo.SelectedIndex;
            cfg.TargetMonitorHandle = _displays[MonitorCombo.SelectedIndex].MonitorHandle;
        }

        if (WindowCombo.SelectedIndex >= 0 && WindowCombo.SelectedIndex < _windows.Count)
        {
            cfg.TargetWindowHandle = _windows[WindowCombo.SelectedIndex].Handle;
            cfg.TargetWindowTitle = _windows[WindowCombo.SelectedIndex].Title;
        }

        if (GetSelectedTag(ResolutionCombo) is string rStr && Enum.TryParse<VideoResolutionPreset>(rStr, out var res))
            cfg.ResolutionPreset = res;

        if (GetSelectedTag(FpsCombo) is string fStr && int.TryParse(fStr, out var fps))
            cfg.Fps = fps;

        if (GetSelectedTag(FormatCombo) is string fmtStr && Enum.TryParse<VideoContainerFormat>(fmtStr, out var fmt))
            cfg.Format = fmt;

        if (GetSelectedTag(CodecCombo) is string cStr && Enum.TryParse<VideoCodec>(cStr, out var codec))
            cfg.Codec = codec;

        if (GetSelectedTag(QualityCombo) is string qStr && Enum.TryParse<QualityPreset>(qStr, out var qual))
            cfg.Quality = qual;

        if (GetSelectedTag(HwEncoderCombo) is string hwStr && Enum.TryParse<HardwareEncoderType>(hwStr, out var hw))
            cfg.PreferredHardwareEncoder = hw;

        cfg.CaptureCursor = CursorCheck.IsChecked == true;
        cfg.ExcludeControlBarFromCapture = ExcludeBarCheck.IsChecked == true;
        SparkAppHost.Instance.MainWindow?.ApplyExcludeFromCaptureSetting(cfg.ExcludeControlBarFromCapture);

        CustomRegionPanel.Visibility = cfg.Mode is RecordingMode.CustomRegion or RecordingMode.SelectArea
            ? Visibility.Visible : Visibility.Collapsed;

        _ = RefreshSourcePreviewAsync();
    }

    private void BitrateSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loading) return;
        var kbps = (int)e.NewValue;
        SparkAppHost.Instance.ActiveConfig.CustomBitrateKbps = kbps;
        BitrateLabel.Text = $"Custom Bitrate: {kbps:N0} kbps";
    }

    private void RegionBox_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading) return;
        var rect = new CaptureRect(
            (int)RegionXBox.Value,
            (int)RegionYBox.Value,
            (int)Math.Max(64, RegionWBox.Value),
            (int)Math.Max(64, RegionHBox.Value)).EnsureEvenDimensions();
        SparkAppHost.Instance.ActiveConfig.CustomRegion = rect;
        RegionSummaryText.Text = $"Region: {rect}";
    }

    private async void PickAreaBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SparkAppHost.Instance.MainWindow is not { } mw) return;
        var picked = await mw.PickScreenRegionAsync(SparkAppHost.Instance.ActiveConfig.CustomRegion);
        if (picked is null) return;

        _loading = true;
        SparkAppHost.Instance.ActiveConfig.CustomRegion = picked.Value;
        SparkAppHost.Instance.ActiveConfig.Mode = RecordingMode.SelectArea;
        SelectByTag(ModeCombo, RecordingMode.SelectArea.ToString());
        RegionXBox.Value = picked.Value.X;
        RegionYBox.Value = picked.Value.Y;
        RegionWBox.Value = picked.Value.Width;
        RegionHBox.Value = picked.Value.Height;
        RegionSummaryText.Text = $"Region: {picked.Value}";
        CustomRegionPanel.Visibility = Visibility.Visible;
        _loading = false;
        _ = RefreshSourcePreviewAsync();
    }

    private async void RefreshSources_Click(object sender, RoutedEventArgs e)
    {
        var prevHandle = SparkAppHost.Instance.ActiveConfig.TargetWindowHandle;
        _windows = await Task.Run(() => SparkAppHost.Instance.CaptureEngine.GetWindows());
        WindowCombo.ItemsSource = _windows.Select(w => w.DisplayLabel).ToList();
        if (_windows.Count > 0)
        {
            var idx = prevHandle != nint.Zero ? _windows.ToList().FindIndex(w => w.Handle == prevHandle) : -1;
            WindowCombo.SelectedIndex = idx >= 0 ? idx : 0;
        }
        _ = RefreshSourcePreviewAsync();
    }

    private async void WebcamToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SparkAppHost.Instance.ActiveConfig.Webcam.Enabled = WebcamToggle.IsOn;
        if (SparkAppHost.Instance.MainWindow is { } mw)
            await mw.EnsureWebcamOverlayAsync(WebcamToggle.IsOn);
    }

    private async void WebcamOption_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var wc = SparkAppHost.Instance.ActiveConfig.Webcam;
        if (WebcamDeviceCombo.SelectedIndex >= 0 && WebcamDeviceCombo.SelectedIndex < _webcams.Count)
            wc.DeviceId = _webcams[WebcamDeviceCombo.SelectedIndex].Id;
        if (GetSelectedTag(WebcamShapeCombo) is string s && Enum.TryParse<WebcamShape>(s, out var shape))
            wc.Shape = shape;
        if (GetSelectedTag(WebcamPosCombo) is string p && Enum.TryParse<WebcamCorner>(p, out var pos))
            wc.Position = pos;
        if (GetSelectedTag(WebcamBorderColorCombo) is string col)
            wc.BorderColorHex = col;

        if (wc.Enabled && SparkAppHost.Instance.MainWindow is { } mw)
            await mw.EnsureWebcamOverlayAsync(true);
    }

    private async void WebcamSlider_Changed(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loading) return;
        var wc = SparkAppHost.Instance.ActiveConfig.Webcam;
        wc.Width = (int)WebcamSizeSlider.Value;
        wc.Height = (int)(wc.Width * 0.75);
        wc.BorderThickness = (int)WebcamBorderSlider.Value;
        WebcamSizeLabel.Text = $"Size: {wc.Width} px";
        WebcamBorderLabel.Text = $"Border Thickness: {wc.BorderThickness} px";
        if (wc.Enabled && SparkAppHost.Instance.MainWindow is { } mw)
            await mw.EnsureWebcamOverlayAsync(true);
    }

    private void OpenAnnotation_Click(object sender, RoutedEventArgs e) =>
        SparkAppHost.Instance.MainWindow?.ToggleAnnotationOverlay();

    private async void RecordBtn_Click(object sender, RoutedEventArgs e)
    {
        RecordBtn.IsEnabled = false;
        try
        {
            SparkAppHost.Instance.ActiveConfig.AudioOnly = false;
            SyncUiToConfig();
            if (SparkAppHost.Instance.MainWindow is { } mw)
                await mw.ToggleStartStopRecordingAsync();
        }
        finally
        {
            RecordBtn.IsEnabled = true;
            UpdateRecordButtonLabel();
        }
    }

    private ScreenshotFormat GetSelectedShotFormat() =>
        GetSelectedTag(ScreenshotFormatCombo) is string s && Enum.TryParse<ScreenshotFormat>(s, out var f) ? f : ScreenshotFormat.Png;

    private async void ShotFullScreen_Click(object sender, RoutedEventArgs e)
    {
        if (SparkAppHost.Instance.MainWindow is { } mw)
            await mw.CaptureQuickScreenshotAsync(ScreenshotMode.FullScreen, GetSelectedShotFormat());
    }

    private async void ShotArea_Click(object sender, RoutedEventArgs e)
    {
        if (SparkAppHost.Instance.MainWindow is { } mw)
            await mw.CaptureQuickScreenshotAsync(ScreenshotMode.SelectedArea, GetSelectedShotFormat());
    }

    private async void ShotWindow_Click(object sender, RoutedEventArgs e)
    {
        if (SparkAppHost.Instance.MainWindow is { } mw)
            await mw.CaptureQuickScreenshotAsync(ScreenshotMode.ActiveWindow, GetSelectedShotFormat());
    }

    private void OpenShotsFolder_Click(object sender, RoutedEventArgs e) =>
        WindowInterop.RevealInExplorer(SparkAppHost.Instance.SettingsService.Current.ScreenshotDirectory);

    private static string? GetSelectedTag(ComboBox cb) =>
        (cb.SelectedItem as ComboBoxItem)?.Tag as string;

    private static void SelectByTag(ComboBox cb, string tag)
    {
        for (var i = 0; i < cb.Items.Count; i++)
        {
            if (cb.Items[i] is ComboBoxItem item && string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                cb.SelectedIndex = i;
                return;
            }
        }
        if (cb.Items.Count > 0) cb.SelectedIndex = 0;
    }
}
