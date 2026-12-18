using System.Diagnostics;
using System.Runtime.InteropServices;
using SparkRecorder.Core.Interfaces;
using SparkRecorder.Core.Models;

namespace SparkRecorder.Capture;

public sealed class ScreenCaptureEngine : IScreenCaptureEngine
{
    private readonly ILoggerService _logger;
    private IScreenCaptureBackend? _backend;
    private CancellationTokenSource? _cts;
    private Task? _captureTask;
    private volatile bool _isPaused;

    public string ActiveBackendName => _backend?.Name ?? "None";

    public ScreenCaptureEngine(ILoggerService logger)
    {
        _logger = logger;
    }

    public IReadOnlyList<DisplayInfo> GetDisplays() => DisplayAndWindowEnumerator.GetDisplays();

    public IReadOnlyList<WindowInfo> GetWindows() => DisplayAndWindowEnumerator.GetCapturableWindows();

    public CaptureRect ResolveCaptureBounds(RecordingConfiguration config)
    {
        switch (config.Mode)
        {
            case RecordingMode.MultipleDisplay:
                return DisplayAndWindowEnumerator.GetVirtualScreenBounds().EnsureEvenDimensions();

            case RecordingMode.SelectArea:
            case RecordingMode.CustomRegion:
                if (config.CustomRegion.IsValid)
                    return config.CustomRegion.EnsureEvenDimensions();
                break;

            case RecordingMode.SpecificWindow:
            case RecordingMode.ApplicationWindow:
                if (config.TargetWindowHandle != nint.Zero && NativeWin32.IsWindow(config.TargetWindowHandle))
                {
                    var wBounds = DisplayAndWindowEnumerator.GetWindowBounds(config.TargetWindowHandle);
                    if (wBounds.IsValid)
                        return wBounds.EnsureEvenDimensions();
                }
                break;
        }

        var displays = GetDisplays();
        if (displays.Count == 0)
            return new CaptureRect(0, 0, 1920, 1080);

        if (config.TargetMonitorHandle != nint.Zero)
        {
            var matched = displays.FirstOrDefault(d => d.MonitorHandle == config.TargetMonitorHandle);
            if (matched is not null) return matched.Bounds.EnsureEvenDimensions();
        }

        var idx = Math.Clamp(config.MonitorIndex, 0, displays.Count - 1);
        return displays[idx].Bounds.EnsureEvenDimensions();
    }

    public async Task StartAsync(
        RecordingConfiguration config,
        Func<PooledVideoFrame, ValueTask> onFrameCaptured,
        CancellationToken ct = default)
    {
        await StopAsync();

        var bounds = ResolveCaptureBounds(config);
        _backend = await CreateAndInitializeBackendAsync(config, bounds, ct);
        _isPaused = false;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var targetFps = Math.Clamp(config.Fps, 15, 120);
        var token = _cts.Token;

        _captureTask = Task.Run(async () =>
        {
            // Enable 1ms Windows multimedia timer resolution for smooth 60/90/120 FPS pacing
            timeBeginPeriod(1);
            try
            {
                var frameIntervalTicks = (long)(Stopwatch.Frequency / (double)targetFps);
                var nextFrameTicks = Stopwatch.GetTimestamp();

                while (!token.IsCancellationRequested)
                {
                    if (_isPaused)
                    {
                        await Task.Delay(20, token).ConfigureAwait(false);
                        nextFrameTicks = Stopwatch.GetTimestamp();
                        continue;
                    }

                    try
                    {
                        var frame = await _backend.CaptureFrameAsync(token).ConfigureAwait(false);
                        if (frame is not null)
                        {
                            await onFrameCaptured(frame).ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.Warn("CaptureEngine", $"Frame capture error: {ex.Message}");
                    }

                    nextFrameTicks += frameIntervalTicks;
                    var now = Stopwatch.GetTimestamp();
                    var remainingMs = (nextFrameTicks - now) * 1000.0 / Stopwatch.Frequency;
                    if (remainingMs > 2.0)
                    {
                        try
                        {
                            await Task.Delay((int)(remainingMs - 1.5), token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                    }
                    else if (remainingMs < -80.0)
                    {
                        nextFrameTicks = Stopwatch.GetTimestamp();
                    }

                    // Precision spin for the final ~1ms to lock smoothly onto target FPS
                    while (!token.IsCancellationRequested && Stopwatch.GetTimestamp() < nextFrameTicks)
                    {
                        Thread.SpinWait(20);
                    }
                }
            }
            finally
            {
                timeEndPeriod(1);
            }
        }, token);
    }

    private async Task<IScreenCaptureBackend> CreateAndInitializeBackendAsync(
        RecordingConfiguration config,
        CaptureRect bounds,
        CancellationToken ct)
    {
        var candidates = new List<Func<IScreenCaptureBackend>>();

        // Multiple display spanning uses virtual screen GDI compositor directly
        if (config.Mode == RecordingMode.MultipleDisplay)
        {
            candidates.Add(() => new GdiFallbackCaptureBackend(_logger));
        }
        else if (config.Mode is RecordingMode.SpecificWindow or RecordingMode.ApplicationWindow)
        {
            candidates.Add(() => new WgcCaptureBackend(_logger));
            candidates.Add(() => new GdiFallbackCaptureBackend(_logger));
        }
        else
        {
            switch (config.BackendPreference)
            {
                case CaptureBackendPreference.WindowsGraphicsCapture:
                    candidates.Add(() => new WgcCaptureBackend(_logger));
                    candidates.Add(() => new DxgiDuplicationBackend(_logger));
                    candidates.Add(() => new GdiFallbackCaptureBackend(_logger));
                    break;
                case CaptureBackendPreference.DesktopDuplication:
                    candidates.Add(() => new DxgiDuplicationBackend(_logger));
                    candidates.Add(() => new WgcCaptureBackend(_logger));
                    candidates.Add(() => new GdiFallbackCaptureBackend(_logger));
                    break;
                case CaptureBackendPreference.GdiFallback:
                    candidates.Add(() => new GdiFallbackCaptureBackend(_logger));
                    break;
                default:
                    // Auto: Prefer WGC -> DXGI Desktop Duplication -> GDI Fallback
                    candidates.Add(() => new WgcCaptureBackend(_logger));
                    candidates.Add(() => new DxgiDuplicationBackend(_logger));
                    candidates.Add(() => new GdiFallbackCaptureBackend(_logger));
                    break;
            }
        }

        Exception? lastException = null;
        foreach (var factory in candidates)
        {
            var candidate = factory();
            try
            {
                if (!candidate.IsSupported)
                {
                    candidate.Dispose();
                    continue;
                }

                await candidate.InitializeAsync(config, bounds, ct);
                _logger.Info("CaptureEngine", $"Selected capture backend: {candidate.Name}");
                return candidate;
            }
            catch (Exception ex)
            {
                lastException = ex;
                _logger.Warn("CaptureEngine", $"Backend '{candidate.Name}' unavailable ({ex.Message}); trying fallback.");
                candidate.Dispose();
            }
        }

        throw new InvalidOperationException("No screen capture backend could be initialized.", lastException);
    }

    public void Pause() => _isPaused = true;
    public void Resume() => _isPaused = false;

    public async Task StopAsync()
    {
        if (_cts is not null)
        {
            await _cts.CancelAsync();
            if (_captureTask is not null)
            {
                try { await _captureTask.WaitAsync(TimeSpan.FromSeconds(3)); }
                catch { /* ignore cancellation/timeout */ }
            }
            _cts.Dispose();
            _cts = null;
            _captureTask = null;
        }

        if (_backend is not null)
        {
            _backend.Stop();
            _backend.Dispose();
            _backend = null;
        }
    }

    public void Dispose()
    {
        StopAsync().GetAwaiter().GetResult();
    }

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);
}
