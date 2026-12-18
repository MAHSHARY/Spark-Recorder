using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SparkRecorder.App.Services;
using SparkRecorder.Capture;
using SparkRecorder.Core.Models;
using Windows.Graphics;

namespace SparkRecorder.App.Windows;

public sealed partial class WebcamOverlayWindow : Window
{
    private WebcamOverlaySettings _settings;
    private WriteableBitmap? _bitmap;
    private bool _isDragging;
    private POINT _dragStartCursor;
    private PointInt32 _dragStartPos;

    public WebcamOverlayWindow(WebcamOverlaySettings settings)
    {
        InitializeComponent();
        _settings = settings;
        ApplyAppearance(settings);

        Closed += async (_, _) =>
        {
            SparkAppHost.Instance.WebcamService.FrameArrived -= OnWebcamFrameArrived;
            await SparkAppHost.Instance.WebcamService.StopAsync();
        };
    }

    public async Task StartCameraAsync()
    {
        var devices = await SparkAppHost.Instance.WebcamService.GetDevicesAsync();
        if (devices.Count == 0)
        {
            DispatcherQueue.TryEnqueue(() => StatusText.Text = "No Webcam Detected");
            return;
        }

        SparkAppHost.Instance.WebcamService.FrameArrived -= OnWebcamFrameArrived;
        SparkAppHost.Instance.WebcamService.FrameArrived += OnWebcamFrameArrived;
        await SparkAppHost.Instance.WebcamService.StartAsync(_settings.DeviceId);
        if (!SparkAppHost.Instance.WebcamService.IsRunning)
        {
            DispatcherQueue.TryEnqueue(() => StatusText.Text = "Camera Unavailable");
        }
    }

    private void CloseWebcam_Click(object sender, RoutedEventArgs e)
    {
        SparkAppHost.Instance.ActiveConfig.Webcam.Enabled = false;
        Close();
    }

    public void ApplyAppearance(WebcamOverlaySettings settings)
    {
        _settings = settings;
        var width = Math.Clamp(settings.Width, 140, 640);
        var height = settings.Shape == WebcamShape.Circle ? width : Math.Clamp(settings.Height, 120, 480);

        var primary = DisplayAndWindowEnumerator.GetDisplays().FirstOrDefault(d => d.IsPrimary)?.Bounds
            ?? new CaptureRect(0, 0, 1920, 1080);

        var (x, y) = settings.Position switch
        {
            WebcamCorner.TopLeft => (primary.X + 24, primary.Y + 24),
            WebcamCorner.TopRight => (primary.Right - width - 24, primary.Y + 24),
            WebcamCorner.BottomLeft => (primary.X + 24, primary.Bottom - height - 64),
            WebcamCorner.Custom => (settings.CustomX, settings.CustomY),
            _ => (primary.Right - width - 24, primary.Bottom - height - 64)
        };

        WindowInterop.ConfigureFloatingOverlay(this, width, height, x, y, resizable: true);

        FrameBorder.CornerRadius = settings.Shape == WebcamShape.Circle
            ? new CornerRadius(width / 2.0)
            : new CornerRadius(18);
        FrameBorder.BorderThickness = new Thickness(Math.Clamp(settings.BorderThickness, 0, 12));
        if (SparkAppHost.TryParseHexColor(settings.BorderColorHex, out var borderCol))
            FrameBorder.BorderBrush = new SolidColorBrush(borderCol);

        CameraImage.RenderTransformOrigin = new global::Windows.Foundation.Point(0.5, 0.5);
        CameraImage.RenderTransform = settings.MirrorHorizontal
            ? new ScaleTransform { ScaleX = -1, ScaleY = 1 }
            : null;
    }

    private void OnWebcamFrameArrived(object? sender, PooledVideoFrame frame)
    {
        var enqueued = DispatcherQueue.TryEnqueue(() =>
        {
            using (frame)
            {
                if (_bitmap is null || _bitmap.PixelWidth != frame.Width || _bitmap.PixelHeight != frame.Height)
                {
                    _bitmap = new WriteableBitmap(frame.Width, frame.Height);
                    CameraImage.Source = _bitmap;
                    PlaceholderPanel.Visibility = Visibility.Collapsed;
                }

                using var stream = _bitmap.PixelBuffer.AsStream();
                stream.Write(frame.Buffer, 0, frame.DataLength);
                _bitmap.Invalidate();
            }
        });
        if (!enqueued) frame.Dispose();
    }

    private void RootGrid_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.GetCurrentPoint(RootGrid).Properties.IsLeftButtonPressed)
        {
            _isDragging = true;
            GetCursorPos(out _dragStartCursor);
            _dragStartPos = WindowInterop.GetAppWindow(this).Position;
            RootGrid.CapturePointer(e.Pointer);
        }
    }

    private void RootGrid_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging) return;
        GetCursorPos(out var cur);
        var pos = new PointInt32(_dragStartPos.X + (cur.X - _dragStartCursor.X), _dragStartPos.Y + (cur.Y - _dragStartCursor.Y));
        WindowInterop.GetAppWindow(this).Move(pos);
        _settings.Position = WebcamCorner.Custom;
        _settings.CustomX = pos.X;
        _settings.CustomY = pos.Y;
    }

    private void RootGrid_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_isDragging)
        {
            _isDragging = false;
            RootGrid.ReleasePointerCapture(e.Pointer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);
}
