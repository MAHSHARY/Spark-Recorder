using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using SparkRecorder.Core.Interfaces;
using SparkRecorder.Core.Models;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace SparkRecorder.Capture;

public sealed class WebcamCaptureService : IWebcamCaptureService
{
    private readonly ILoggerService _logger;
    private MediaCapture? _mediaCapture;
    private MediaFrameReader? _frameReader;
    private volatile bool _isRunning;

    public bool IsRunning => _isRunning;
    public event EventHandler<PooledVideoFrame>? FrameArrived;

    public WebcamCaptureService(ILoggerService logger)
    {
        _logger = logger;
    }

    public async Task<IReadOnlyList<WebcamDeviceInfo>> GetDevicesAsync(CancellationToken ct = default)
    {
        var results = new List<WebcamDeviceInfo>();
        try
        {
            var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
            for (var i = 0; i < devices.Count; i++)
            {
                var d = devices[i];
                results.Add(new WebcamDeviceInfo
                {
                    Id = d.Id,
                    Name = string.IsNullOrWhiteSpace(d.Name) ? $"Camera {i + 1}" : d.Name,
                    IsDefault = i == 0 || d.IsDefault
                });
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("Webcam", $"Could not enumerate webcams: {ex.Message}");
        }
        return results;
    }

    public async Task StartAsync(string? deviceId, int width = 640, int height = 480, CancellationToken ct = default)
    {
        await StopAsync();

        var devices = await GetDevicesAsync(ct);
        if (devices.Count == 0)
        {
            _logger.Warn("Webcam", "No webcam devices detected.");
            return;
        }

        var selectedId = !string.IsNullOrWhiteSpace(deviceId) && devices.Any(d => d.Id == deviceId)
            ? deviceId
            : devices[0].Id;

        try
        {
            _mediaCapture = new MediaCapture();
            var settings = new MediaCaptureInitializationSettings
            {
                VideoDeviceId = selectedId,
                StreamingCaptureMode = StreamingCaptureMode.Video,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                SharingMode = MediaCaptureSharingMode.SharedReadOnly
            };
            await _mediaCapture.InitializeAsync(settings);

            var colorSource = _mediaCapture.FrameSources.Values
                .FirstOrDefault(s => s.Info.SourceKind == MediaFrameSourceKind.Color);

            if (colorSource is null)
            {
                _logger.Warn("Webcam", "No color frame source found on selected camera.");
                await StopAsync();
                return;
            }

            // Pick closest resolution <= requested
            var preferredFormat = colorSource.SupportedFormats
                .OrderBy(f => Math.Abs((int)f.VideoFormat.Width - width) + Math.Abs((int)f.VideoFormat.Height - height))
                .FirstOrDefault();

            if (preferredFormat is not null)
            {
                try { await colorSource.SetFormatAsync(preferredFormat); } catch { }
            }

            _frameReader = await _mediaCapture.CreateFrameReaderAsync(colorSource, MediaEncodingSubtypes.Bgra8);
            _frameReader.FrameArrived += OnWebcamFrameArrived;
            var status = await _frameReader.StartAsync();
            if (status != MediaFrameReaderStartStatus.Success)
            {
                _logger.Warn("Webcam", $"MediaFrameReader failed to start: {status}");
                await StopAsync();
                return;
            }

            _isRunning = true;
            _logger.Info("Webcam", $"Started webcam stream on device '{selectedId}'");
        }
        catch (Exception ex)
        {
            _logger.Error("Webcam", "Failed to start webcam capture.", ex);
            await StopAsync();
        }
    }

    private void OnWebcamFrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        if (!_isRunning) return;
        using var frameRef = sender.TryAcquireLatestFrame();
        var sb = frameRef?.VideoMediaFrame?.SoftwareBitmap;
        if (sb is null) return;

        SoftwareBitmap? bgra = null;
        try
        {
            bgra = sb.BitmapPixelFormat == BitmapPixelFormat.Bgra8 && sb.BitmapAlphaMode == BitmapAlphaMode.Premultiplied
                ? sb
                : SoftwareBitmap.Convert(sb, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);

            var pooled = PooledVideoFrame.Rent(bgra.PixelWidth, bgra.PixelHeight, Stopwatch.GetTimestamp());
            bgra.CopyToBuffer(pooled.Buffer.AsBuffer(0, pooled.DataLength));
            FrameArrived?.Invoke(this, pooled);
        }
        catch (Exception ex)
        {
            _logger.Debug("Webcam", $"Webcam frame notice: {ex.Message}");
        }
        finally
        {
            if (bgra is not null && !ReferenceEquals(bgra, sb))
                bgra.Dispose();
            sb.Dispose();
        }
    }

    public async Task StopAsync()
    {
        _isRunning = false;
        if (_frameReader is not null)
        {
            _frameReader.FrameArrived -= OnWebcamFrameArrived;
            try { await _frameReader.StopAsync(); } catch { }
            _frameReader.Dispose();
            _frameReader = null;
        }

        if (_mediaCapture is not null)
        {
            _mediaCapture.Dispose();
            _mediaCapture = null;
        }
    }

    public void Dispose()
    {
        StopAsync().GetAwaiter().GetResult();
    }
}
