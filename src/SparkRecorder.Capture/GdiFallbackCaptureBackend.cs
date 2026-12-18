using System.Diagnostics;
using System.Runtime.InteropServices;
using SparkRecorder.Core.Interfaces;
using SparkRecorder.Core.Models;

namespace SparkRecorder.Capture;

public sealed class GdiFallbackCaptureBackend : IScreenCaptureBackend
{
    private readonly ILoggerService _logger;
    private CaptureRect _bounds;
    private bool _captureCursor;
    private nint _screenDc;
    private nint _memDc;
    private nint _bitmap;
    private nint _oldObj;
    private NativeWin32.BITMAPINFO _bmi;
    private bool _initialized;

    public string Name => "GDI Multi-Display / Fallback";
    public bool IsSupported => true;

    public GdiFallbackCaptureBackend(ILoggerService logger)
    {
        _logger = logger;
    }

    public Task InitializeAsync(RecordingConfiguration config, CaptureRect captureBounds, CancellationToken ct = default)
    {
        _bounds = captureBounds.EnsureEvenDimensions();
        _captureCursor = config.CaptureCursor;

        _screenDc = NativeWin32.GetDC(nint.Zero);
        _memDc = NativeWin32.CreateCompatibleDC(_screenDc);
        _bitmap = NativeWin32.CreateCompatibleBitmap(_screenDc, _bounds.Width, _bounds.Height);
        _oldObj = NativeWin32.SelectObject(_memDc, _bitmap);

        _bmi = new NativeWin32.BITMAPINFO
        {
            bmiHeader = new NativeWin32.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<NativeWin32.BITMAPINFOHEADER>(),
                biWidth = _bounds.Width,
                biHeight = -_bounds.Height, // Top-down BGRA
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0 // BI_RGB
            }
        };

        _initialized = true;
        _logger.Info("GDI", $"Initialized GDI capture backend for {_bounds}");
        return Task.CompletedTask;
    }

    public unsafe Task<PooledVideoFrame?> CaptureFrameAsync(CancellationToken ct = default)
    {
        if (!_initialized) return Task.FromResult<PooledVideoFrame?>(null);

        NativeWin32.BitBlt(
            _memDc, 0, 0, _bounds.Width, _bounds.Height,
            _screenDc, _bounds.X, _bounds.Y,
            NativeWin32.SRCCOPY | NativeWin32.CAPTUREBLT);

        if (_captureCursor)
        {
            DrawCursorOntoDc(_memDc, _bounds.X, _bounds.Y);
        }

        var frame = PooledVideoFrame.Rent(_bounds.Width, _bounds.Height, Stopwatch.GetTimestamp());
        fixed (byte* ptr = frame.Buffer)
        {
            NativeWin32.GetDIBits(_memDc, _bitmap, 0, (uint)_bounds.Height, (nint)ptr, ref _bmi, 0);
        }

        return Task.FromResult<PooledVideoFrame?>(frame);
    }

    private static void DrawCursorOntoDc(nint hdc, int originX, int originY)
    {
        var ci = new NativeWin32.CURSORINFO { cbSize = Marshal.SizeOf<NativeWin32.CURSORINFO>() };
        if (!NativeWin32.GetCursorInfo(ref ci) || (ci.flags & NativeWin32.CURSOR_SHOWING) == 0 || ci.hCursor == nint.Zero)
            return;

        var x = ci.ptScreenPos.X - originX;
        var y = ci.ptScreenPos.Y - originY;
        if (NativeWin32.GetIconInfo(ci.hCursor, out var ii))
        {
            x -= ii.xHotspot;
            y -= ii.yHotspot;
            if (ii.hbmMask != nint.Zero) NativeWin32.DeleteObject(ii.hbmMask);
            if (ii.hbmColor != nint.Zero) NativeWin32.DeleteObject(ii.hbmColor);
        }

        NativeWin32.DrawIconEx(hdc, x, y, ci.hCursor, 0, 0, 0, nint.Zero, NativeWin32.DI_NORMAL);
    }

    public void Stop()
    {
        if (!_initialized) return;
        _initialized = false;
        if (_memDc != nint.Zero && _oldObj != nint.Zero)
            NativeWin32.SelectObject(_memDc, _oldObj);
        if (_bitmap != nint.Zero) NativeWin32.DeleteObject(_bitmap);
        if (_memDc != nint.Zero) NativeWin32.DeleteDC(_memDc);
        if (_screenDc != nint.Zero) NativeWin32.ReleaseDC(nint.Zero, _screenDc);
        _bitmap = nint.Zero;
        _memDc = nint.Zero;
        _screenDc = nint.Zero;
        _oldObj = nint.Zero;
    }

    public void Dispose() => Stop();
}
