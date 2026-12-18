using System.Diagnostics;
using SparkRecorder.Core.Interfaces;
using SparkRecorder.Core.Models;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace SparkRecorder.Capture;

public sealed class DxgiDuplicationBackend : IScreenCaptureBackend
{
    private readonly ILoggerService _logger;
    private IDXGIFactory1? _factory;
    private IDXGIAdapter1? _adapter;
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDXGIOutput1? _output1;
    private IDXGIOutputDuplication? _duplication;
    private ID3D11Texture2D? _stagingTexture;

    private CaptureRect _outputBounds;
    private int _cropOffsetX;
    private int _cropOffsetY;
    private byte[]? _lastFramePixels;
    private bool _hasLastFrame;
    private bool _stopped;

    public string Name => "DXGI Desktop Duplication";
    public bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763);

    public DxgiDuplicationBackend(ILoggerService logger)
    {
        _logger = logger;
    }

    public Task InitializeAsync(RecordingConfiguration config, CaptureRect captureBounds, CancellationToken ct = default)
    {
        _outputBounds = captureBounds.EnsureEvenDimensions();
        _factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();

        var displays = DisplayAndWindowEnumerator.GetDisplays();
        var targetDisplay = config.MonitorIndex >= 0 && config.MonitorIndex < displays.Count
            ? displays[config.MonitorIndex]
            : displays.FirstOrDefault(d => d.IsPrimary) ?? displays[0];

        if (config.Mode is RecordingMode.SelectArea or RecordingMode.CustomRegion)
        {
            var cx = _outputBounds.X + _outputBounds.Width / 2;
            var cy = _outputBounds.Y + _outputBounds.Height / 2;
            var containing = displays.FirstOrDefault(d =>
                cx >= d.Bounds.X && cx < d.Bounds.Right && cy >= d.Bounds.Y && cy < d.Bounds.Bottom);
            if (containing is not null) targetDisplay = containing;
        }

        _cropOffsetX = Math.Max(0, _outputBounds.X - targetDisplay.Bounds.X);
        _cropOffsetY = Math.Max(0, _outputBounds.Y - targetDisplay.Bounds.Y);

        IDXGIOutput? matchedOutput = null;
        IDXGIAdapter1? matchedAdapter = null;

        for (int a = 0; _factory.EnumAdapters1(a, out var adapter).Success; a++)
        {
            for (int o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
            {
                var desc = output.Description;
                if (string.Equals(desc.DeviceName, targetDisplay.DeviceName, StringComparison.OrdinalIgnoreCase) ||
                    desc.Monitor == targetDisplay.MonitorHandle)
                {
                    matchedOutput = output;
                    matchedAdapter = adapter;
                    break;
                }
                output.Dispose();
            }

            if (matchedOutput is not null) break;
            adapter.Dispose();
        }

        if (matchedOutput is null || matchedAdapter is null)
            throw new InvalidOperationException($"Could not locate DXGI output for display '{targetDisplay.DeviceName}'.");

        _adapter = matchedAdapter;
        _output1 = matchedOutput.QueryInterface<IDXGIOutput1>();
        matchedOutput.Dispose();

        D3D11.D3D11CreateDevice(
            _adapter,
            DriverType.Unknown,
            DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0],
            out ID3D11Device? dev,
            out ID3D11DeviceContext? ctx).CheckError();

        _device = dev!;
        _context = ctx!;
        _duplication = _output1.DuplicateOutput(_device);

        _stagingTexture = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = _outputBounds.Width,
            Height = _outputBounds.Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read
        });

        _lastFramePixels = new byte[_outputBounds.Width * _outputBounds.Height * 4];
        _hasLastFrame = false;
        _stopped = false;
        _logger.Info("DXGI", $"Initialized Desktop Duplication on '{targetDisplay.DeviceName}' -> {_outputBounds} (crop {_cropOffsetX},{_cropOffsetY})");
        return Task.CompletedTask;
    }

    public unsafe Task<PooledVideoFrame?> CaptureFrameAsync(CancellationToken ct = default)
    {
        if (_stopped || _duplication is null || _device is null || _context is null || _stagingTexture is null || _lastFramePixels is null)
            return Task.FromResult<PooledVideoFrame?>(null);

        try
        {
            var result = _duplication.AcquireNextFrame(16, out _, out var desktopResource);
            if (result.Success && desktopResource is not null)
            {
                try
                {
                    using var desktopTex = desktopResource.QueryInterface<ID3D11Texture2D>();
                    var desc = desktopTex.Description;
                    var sx = Math.Clamp(_cropOffsetX, 0, Math.Max(0, (int)desc.Width - 1));
                    var sy = Math.Clamp(_cropOffsetY, 0, Math.Max(0, (int)desc.Height - 1));
                    var cw = Math.Min(_outputBounds.Width, (int)desc.Width - sx);
                    var ch = Math.Min(_outputBounds.Height, (int)desc.Height - sy);

                    var box = new Vortice.Mathematics.Box(sx, sy, 0, sx + cw, sy + ch, 1);
                    _context.CopySubresourceRegion(_stagingTexture, 0, 0, 0, 0, desktopTex, 0, box);

                    var mapped = _context.Map(_stagingTexture, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                    try
                    {
                        var destStride = _outputBounds.Width * 4;
                        var copyBytes = cw * 4;
                        fixed (byte* dstBase = _lastFramePixels)
                        {
                            var srcBase = (byte*)mapped.DataPointer;
                            for (var r = 0; r < ch; r++)
                            {
                                Buffer.MemoryCopy(srcBase + r * mapped.RowPitch, dstBase + r * destStride, destStride, copyBytes);
                            }
                        }
                        _hasLastFrame = true;
                    }
                    finally
                    {
                        _context.Unmap(_stagingTexture, 0);
                    }
                }
                finally
                {
                    desktopResource.Dispose();
                    _duplication.ReleaseFrame();
                }
            }
            else if (result == Vortice.DXGI.ResultCode.AccessLost)
            {
                _logger.Warn("DXGI", "Desktop duplication access lost; reinitializing output duplication.");
                RecreateDuplication();
            }
        }
        catch (Exception ex)
        {
            _logger.Debug("DXGI", $"AcquireNextFrame notice: {ex.Message}");
        }

        if (!_hasLastFrame) return Task.FromResult<PooledVideoFrame?>(null);

        var pooled = PooledVideoFrame.Rent(_outputBounds.Width, _outputBounds.Height, Stopwatch.GetTimestamp());
        Buffer.BlockCopy(_lastFramePixels, 0, pooled.Buffer, 0, pooled.DataLength);
        return Task.FromResult<PooledVideoFrame?>(pooled);
    }

    private void RecreateDuplication()
    {
        try
        {
            _duplication?.Dispose();
            if (_output1 is not null && _device is not null)
                _duplication = _output1.DuplicateOutput(_device);
        }
        catch (Exception ex)
        {
            _logger.Error("DXGI", "Failed to recreate DXGI output duplication.", ex);
        }
    }

    public void Stop()
    {
        _stopped = true;
    }

    public void Dispose()
    {
        Stop();
        _stagingTexture?.Dispose();
        _duplication?.Dispose();
        _output1?.Dispose();
        _context?.Dispose();
        _device?.Dispose();
        _adapter?.Dispose();
        _factory?.Dispose();
        _stagingTexture = null;
        _duplication = null;
        _output1 = null;
        _context = null;
        _device = null;
        _adapter = null;
        _factory = null;
    }
}
