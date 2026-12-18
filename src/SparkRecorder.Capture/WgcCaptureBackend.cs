using System.Diagnostics;
using System.Runtime.InteropServices;
using SparkRecorder.Core.Interfaces;
using SparkRecorder.Core.Models;
using Vortice.Direct3D11;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using WinRT;

namespace SparkRecorder.Capture;

public sealed class WgcCaptureBackend : IScreenCaptureBackend
{
    private static readonly Guid GraphicsCaptureItemIid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid GraphicsCaptureItemInteropIid = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid D3D11Texture2DIid = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

    private readonly ILoggerService _logger;
    private D3D11DeviceManager? _d3d;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private CaptureRect _outputBounds;
    private int _cropOffsetX;
    private int _cropOffsetY;
    private SizeInt32 _lastSize;

    private readonly object _swapLock = new();
    private byte[]? _frontPixels;
    private byte[]? _backPixels;
    private int _latestWidth;
    private int _latestHeight;
    private volatile bool _hasFrame;
    private bool _stopped;

    public string Name => "Windows Graphics Capture (WGC)";
    public bool IsSupported => GraphicsCaptureSession.IsSupported();

    public WgcCaptureBackend(ILoggerService logger)
    {
        _logger = logger;
    }

    public Task InitializeAsync(RecordingConfiguration config, CaptureRect captureBounds, CancellationToken ct = default)
    {
        if (!IsSupported)
            throw new PlatformNotSupportedException("Windows Graphics Capture is not supported on this OS version.");

        _d3d = new D3D11DeviceManager();
        _outputBounds = captureBounds.EnsureEvenDimensions();

        if (config.Mode is RecordingMode.SpecificWindow or RecordingMode.ApplicationWindow && config.TargetWindowHandle != nint.Zero)
        {
            _item = CreateItemForWindow(config.TargetWindowHandle);
            _cropOffsetX = 0;
            _cropOffsetY = 0;
        }
        else
        {
            var displays = DisplayAndWindowEnumerator.GetDisplays();
            var targetDisplay = ResolveMonitorForBounds(displays, config, _outputBounds);
            _item = CreateItemForMonitor(targetDisplay.MonitorHandle);
            _cropOffsetX = Math.Max(0, _outputBounds.X - targetDisplay.Bounds.X);
            _cropOffsetY = Math.Max(0, _outputBounds.Y - targetDisplay.Bounds.Y);
        }

        _lastSize = _item.Size;
        _latestWidth = _outputBounds.Width;
        _latestHeight = _outputBounds.Height;
        var byteLen = _latestWidth * _latestHeight * 4;
        _frontPixels = new byte[byteLen];
        _backPixels = new byte[byteLen];

        _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            _d3d.WinRtDevice,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            2,
            _lastSize);

        _framePool.FrameArrived += OnFrameArrived;
        _session = _framePool.CreateCaptureSession(_item);

        try
        {
            _session.IsCursorCaptureEnabled = config.CaptureCursor;
        }
        catch { /* Older Win10 builds may not expose cursor toggle */ }

        try
        {
            // Hide yellow WGC border on Windows 11 when supported (reflection-safe on 19041 TFM)
            var prop = typeof(GraphicsCaptureSession).GetProperty("IsBorderRequired");
            prop?.SetValue(_session, false);
        }
        catch { /* Optional Win11 API */ }

        _stopped = false;
        _session.StartCapture();
        _logger.Info("WGC", $"Started WGC capture: item='{_item.DisplayName}' ({_lastSize.Width}x{_lastSize.Height}), output={_outputBounds}, crop=({_cropOffsetX},{_cropOffsetY})");
        return Task.CompletedTask;
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        if (_stopped || _d3d is null) return;

        using var frame = sender.TryGetNextFrame();
        if (frame is null) return;

        try
        {
            var contentSize = frame.ContentSize;
            if (contentSize.Width != _lastSize.Width || contentSize.Height != _lastSize.Height)
            {
                _lastSize = contentSize;
                sender.Recreate(_d3d.WinRtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _lastSize);
            }

            var access = frame.Surface.As<NativeWin32.IDirect3DDxgiInterfaceAccess>();
            var iid = D3D11Texture2DIid;
            var hr = access.GetInterface(ref iid, out var texPtr);
            if (hr < 0 || texPtr == nint.Zero) return;

            using var texture = new ID3D11Texture2D(texPtr);
            var back = _backPixels;
            if (back is null) return;

            // Perform GPU->CPU staging copy into back buffer outside the lock for zero contention
            _d3d.CopyTextureRegionToBuffer(texture, _cropOffsetX, _cropOffsetY, _latestWidth, _latestHeight, back);
            lock (_swapLock)
            {
                (_frontPixels, _backPixels) = (_backPixels, _frontPixels);
                _hasFrame = true;
            }
        }
        catch (Exception ex)
        {
            _logger.Debug("WGC", $"Frame processing notice: {ex.Message}");
        }
    }

    public async Task<PooledVideoFrame?> CaptureFrameAsync(CancellationToken ct = default)
    {
        // Wait briefly for first frame on startup
        if (!_hasFrame)
        {
            var sw = Stopwatch.StartNew();
            while (!_hasFrame && sw.ElapsedMilliseconds < 1500 && !ct.IsCancellationRequested && !_stopped)
            {
                await Task.Delay(10, ct);
            }
            if (!_hasFrame) return null;
        }

        var pooled = PooledVideoFrame.Rent(_latestWidth, _latestHeight, Stopwatch.GetTimestamp());
        lock (_swapLock)
        {
            if (_frontPixels is null)
            {
                pooled.Dispose();
                return null;
            }
            Buffer.BlockCopy(_frontPixels, 0, pooled.Buffer, 0, pooled.DataLength);
        }
        return pooled;
    }

    public void Stop()
    {
        _stopped = true;
        if (_framePool is not null)
        {
            _framePool.FrameArrived -= OnFrameArrived;
        }
        try { _session?.Dispose(); } catch { }
        try { _framePool?.Dispose(); } catch { }
        _session = null;
        _framePool = null;
        _item = null;
    }

    public void Dispose()
    {
        Stop();
        _d3d?.Dispose();
        _d3d = null;
    }

    private static DisplayInfo ResolveMonitorForBounds(IReadOnlyList<DisplayInfo> displays, RecordingConfiguration config, CaptureRect bounds)
    {
        if (config.TargetMonitorHandle != nint.Zero)
        {
            var byHandle = displays.FirstOrDefault(d => d.MonitorHandle == config.TargetMonitorHandle);
            if (byHandle is not null) return byHandle;
        }

        if (config.Mode is RecordingMode.SelectArea or RecordingMode.CustomRegion)
        {
            var cx = bounds.X + bounds.Width / 2;
            var cy = bounds.Y + bounds.Height / 2;
            var containing = displays.FirstOrDefault(d =>
                cx >= d.Bounds.X && cx < d.Bounds.Right && cy >= d.Bounds.Y && cy < d.Bounds.Bottom);
            if (containing is not null) return containing;
        }

        if (config.MonitorIndex >= 0 && config.MonitorIndex < displays.Count)
            return displays[config.MonitorIndex];

        return displays.FirstOrDefault(d => d.IsPrimary) ?? displays[0];
    }

    private static GraphicsCaptureItem CreateItemForWindow(nint hwnd)
    {
        var interop = GetCaptureItemInterop();
        var iid = GraphicsCaptureItemIid;
        var hr = interop.CreateForWindow(hwnd, ref iid, out var itemPtr);
        if (hr < 0 || itemPtr == nint.Zero) Marshal.ThrowExceptionForHR(hr);
        try
        {
            return MarshalInterface<GraphicsCaptureItem>.FromAbi(itemPtr);
        }
        finally
        {
            Marshal.Release(itemPtr);
        }
    }

    private static GraphicsCaptureItem CreateItemForMonitor(nint hMonitor)
    {
        var interop = GetCaptureItemInterop();
        var iid = GraphicsCaptureItemIid;
        var hr = interop.CreateForMonitor(hMonitor, ref iid, out var itemPtr);
        if (hr < 0 || itemPtr == nint.Zero) Marshal.ThrowExceptionForHR(hr);
        try
        {
            return MarshalInterface<GraphicsCaptureItem>.FromAbi(itemPtr);
        }
        finally
        {
            Marshal.Release(itemPtr);
        }
    }

    private static NativeWin32.IGraphicsCaptureItemInterop GetCaptureItemInterop()
    {
        const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
        var hrStr = NativeWin32.WindowsCreateString(className, className.Length, out var hstr);
        if (hrStr < 0) Marshal.ThrowExceptionForHR(hrStr);
        try
        {
            var iid = GraphicsCaptureItemInteropIid;
            var hr = NativeWin32.RoGetActivationFactory(hstr, ref iid, out var factoryPtr);
            if (hr < 0 || factoryPtr == nint.Zero) Marshal.ThrowExceptionForHR(hr);
            try
            {
                return (NativeWin32.IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(factoryPtr);
            }
            finally
            {
                Marshal.Release(factoryPtr);
            }
        }
        finally
        {
            NativeWin32.WindowsDeleteString(hstr);
        }
    }
}
