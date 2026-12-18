using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SparkRecorder.App.Services;
using SparkRecorder.Capture;
using SparkRecorder.Core.Models;
using Windows.Graphics;

namespace SparkRecorder.App.Windows;

public sealed partial class RecordingOverlayWindow : Window
{
    private const int ExpandedDipWidth = 796;
    private const int ExpandedDipHeight = 62;
    private const int CompactDipWidth = 276;
    private const int CompactDipHeight = 52;
    private const int CornerRadiusDip = 14;
    private double _dpiScale = 1.0;

    private readonly Action _onStart;
    private readonly Action _onPause;
    private readonly Action _onResume;
    private readonly Action _onStop;
    private readonly Action _onScreenshot;
    private readonly Action _onToggleAnnotation;
    private readonly Action _onToggleWebcam;
    private readonly Action _onOpenSettings;

    private bool _isCompact;
    private bool _isDragging;
    private POINT _dragStartCursor;
    private PointInt32 _dragStartWindowPos;

    private static readonly SolidColorBrush DefaultToolBg = new(global::Windows.UI.Color.FromArgb(255, 27, 33, 56));
    private static readonly SolidColorBrush DefaultToolBorder = new(global::Windows.UI.Color.FromArgb(255, 59, 71, 107));
    private static readonly SolidColorBrush MutedBg = new(global::Windows.UI.Color.FromArgb(255, 68, 22, 34));
    private static readonly SolidColorBrush MutedBorder = new(global::Windows.UI.Color.FromArgb(255, 239, 68, 68));
    private static readonly SolidColorBrush ActiveCyanBorder = new(global::Windows.UI.Color.FromArgb(255, 56, 189, 248));
    private static readonly SolidColorBrush ActiveBlueBorder = new(global::Windows.UI.Color.FromArgb(255, 59, 130, 246));

    public RecordingOverlayWindow(
        Action onStart,
        Action onPause,
        Action onResume,
        Action onStop,
        Action onScreenshot,
        Action onToggleAnnotation,
        Action onToggleWebcam,
        Action onOpenSettings)
    {
        InitializeComponent();
        _onStart = onStart;
        _onPause = onPause;
        _onResume = onResume;
        _onStop = onStop;
        _onScreenshot = onScreenshot;
        _onToggleAnnotation = onToggleAnnotation;
        _onToggleWebcam = onToggleWebcam;
        _onOpenSettings = onOpenSettings;

        var primary = DisplayAndWindowEnumerator.GetDisplays().FirstOrDefault(d => d.IsPrimary);
        _dpiScale = primary is { DpiScale: > 0 } ? primary.DpiScale : 1.0;
        var physW = (int)Math.Round(ExpandedDipWidth * _dpiScale);
        var physH = (int)Math.Round(ExpandedDipHeight * _dpiScale);
        var physRad = (int)Math.Round(CornerRadiusDip * _dpiScale);
        var screenW = primary?.Bounds.Width ?? 1920;
        var x = (primary?.Bounds.X ?? 0) + (screenW - physW) / 2;
        var y = (primary?.Bounds.Y ?? 0) + 18;

        WindowInterop.ConfigureFloatingOverlay(this, physW, physH, x, y, resizable: false, physCornerRadius: physRad);
        WindowInterop.SetExcludeFromCapture(this, SparkAppHost.Instance.SettingsService.Current.ExcludeControlBarFromCapture);
    }

    public void UpdateToolHighlights(bool webcamActive, bool annotationActive)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            WebcamBtn.BorderBrush = webcamActive ? ActiveCyanBorder : DefaultToolBorder;
            WebcamIcon.Foreground = webcamActive
                ? ActiveCyanBorder
                : new SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 241, 245, 249));

            AnnotateBtn.BorderBrush = annotationActive ? ActiveBlueBorder : DefaultToolBorder;
            AnnotateIcon.Foreground = annotationActive
                ? ActiveCyanBorder
                : new SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 226, 232, 240));
        });
    }

    public void UpdateStats(RecordingSessionStats stats)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            TimerText.Text = $"{(int)stats.Elapsed.TotalHours:00}:{stats.Elapsed.Minutes:00}:{stats.Elapsed.Seconds:00}";

            var isRecording = stats.State == RecordingState.Recording;
            var isPaused = stats.State == RecordingState.Paused;
            var isIdle = stats.State == RecordingState.Idle;

            StateLabel.Text = isRecording ? "REC" : isPaused ? "PAUSED" : "READY";

            StartBtn.Visibility = isIdle ? Visibility.Visible : Visibility.Collapsed;
            PauseBtn.Visibility = isRecording ? Visibility.Visible : Visibility.Collapsed;
            ResumeBtn.Visibility = isPaused ? Visibility.Visible : Visibility.Collapsed;
            StopBtn.IsEnabled = isRecording || isPaused;
            StopBtn.Opacity = (isRecording || isPaused) ? 1.0 : 0.45;

            if (isRecording)
            {
                StatusDot.Fill = new SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 255, 38, 54));
                StateLabel.Foreground = new SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 255, 107, 115));
                RecCapsule.BorderBrush = new SolidColorBrush(global::Windows.UI.Color.FromArgb(204, 255, 59, 71));
                RecCapsule.Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(36, 255, 38, 54));
            }
            else if (isPaused)
            {
                StatusDot.Fill = new SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 245, 158, 11));
                StateLabel.Foreground = new SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 251, 191, 36));
                RecCapsule.BorderBrush = new SolidColorBrush(global::Windows.UI.Color.FromArgb(204, 245, 158, 11));
                RecCapsule.Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(36, 245, 158, 11));
            }
            else
            {
                StatusDot.Fill = new SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 56, 189, 248));
                StateLabel.Foreground = new SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 125, 211, 252));
                RecCapsule.BorderBrush = new SolidColorBrush(global::Windows.UI.Color.FromArgb(160, 56, 189, 248));
                RecCapsule.Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(32, 56, 189, 248));
            }

            // Mic Mute & Live 4-Bar Audio Level Indicator
            MicMuteIcon.Glyph = stats.IsMicrophoneMuted ? "\uF781" : "\uE720";
            MicMuteBtn.Background = stats.IsMicrophoneMuted ? MutedBg : DefaultToolBg;
            MicMuteBtn.BorderBrush = stats.IsMicrophoneMuted ? MutedBorder : DefaultToolBorder;

            var lvl = stats.IsMicrophoneMuted ? 0f : stats.MicrophoneLevel;
            MicBar1.Opacity = lvl > 0.04f ? 1.0 : 0.28;
            MicBar2.Opacity = lvl > 0.16f ? 1.0 : 0.25;
            MicBar3.Opacity = lvl > 0.35f ? 1.0 : 0.22;
            MicBar4.Opacity = lvl > 0.60f ? 1.0 : 0.18;

            // System Audio Mute
            SysMuteIcon.Glyph = stats.IsSystemAudioMuted ? "\uE74F" : "\uE767";
            SysMuteBtn.Background = stats.IsSystemAudioMuted ? MutedBg : DefaultToolBg;
            SysMuteBtn.BorderBrush = stats.IsSystemAudioMuted ? MutedBorder : DefaultToolBorder;
        });
    }

    private void CompactBtn_Click(object sender, RoutedEventArgs e)
    {
        _isCompact = !_isCompact;
        var vis = _isCompact ? Visibility.Collapsed : Visibility.Visible;
        BrandBlock.Visibility = vis;
        Div1.Visibility = vis;
        Div2.Visibility = vis;
        TransportPanel.Visibility = vis;
        Div3.Visibility = vis;
        ToolsPanel.Visibility = vis;

        var appWin = WindowInterop.GetAppWindow(this);
        var curPos = appWin.Position;
        var curW = appWin.Size.Width;
        var scale = RootPill.XamlRoot is { RasterizationScale: > 0 } xr ? xr.RasterizationScale : _dpiScale;
        var targetW = (int)Math.Round((_isCompact ? CompactDipWidth : ExpandedDipWidth) * scale);
        var targetH = (int)Math.Round((_isCompact ? CompactDipHeight : ExpandedDipHeight) * scale);
        var targetRad = (int)Math.Round(CornerRadiusDip * scale);
        var centeredX = curPos.X + (curW - targetW) / 2;
        appWin.MoveAndResize(new RectInt32(Math.Max(0, centeredX), curPos.Y, targetW, targetH));
        WindowInterop.ApplyRoundedWindowRegion(this, targetW, targetH, targetRad);
    }

    private void HideOverlayBtn_Click(object sender, RoutedEventArgs e) => WindowInterop.HideWindow(this);

    private void StartBtn_Click(object sender, RoutedEventArgs e) => _onStart();
    private void PauseBtn_Click(object sender, RoutedEventArgs e) => _onPause();
    private void ResumeBtn_Click(object sender, RoutedEventArgs e) => _onResume();
    private void StopBtn_Click(object sender, RoutedEventArgs e) => _onStop();
    private void ShotBtn_Click(object sender, RoutedEventArgs e) => _onScreenshot();
    private void AnnotateBtn_Click(object sender, RoutedEventArgs e) => _onToggleAnnotation();
    private void WebcamBtn_Click(object sender, RoutedEventArgs e) => _onToggleWebcam();
    private void SettingsBtn_Click(object sender, RoutedEventArgs e) => _onOpenSettings();
    private void SysMuteBtn_Click(object sender, RoutedEventArgs e) => SparkAppHost.Instance.Orchestrator.ToggleSystemMute();
    private void MicMuteBtn_Click(object sender, RoutedEventArgs e) => SparkAppHost.Instance.Orchestrator.ToggleMicrophoneMute();

    private void RootPill_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.GetCurrentPoint(RootPill).Properties.IsLeftButtonPressed)
        {
            _isDragging = true;
            GetCursorPos(out _dragStartCursor);
            _dragStartWindowPos = WindowInterop.GetAppWindow(this).Position;
            RootPill.CapturePointer(e.Pointer);
        }
    }

    private void RootPill_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging) return;
        GetCursorPos(out var cur);
        var dx = cur.X - _dragStartCursor.X;
        var dy = cur.Y - _dragStartCursor.Y;
        WindowInterop.GetAppWindow(this).Move(new PointInt32(_dragStartWindowPos.X + dx, _dragStartWindowPos.Y + dy));
    }

    private void RootPill_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_isDragging)
        {
            _isDragging = false;
            RootPill.ReleasePointerCapture(e.Pointer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);
}
