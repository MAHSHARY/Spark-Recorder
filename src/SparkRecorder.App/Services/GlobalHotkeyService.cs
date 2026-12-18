using System.Runtime.InteropServices;
using SparkRecorder.Core.Interfaces;
using SparkRecorder.Core.Models;

namespace SparkRecorder.App.Services;

public sealed class GlobalHotkeyService : IDisposable
{
    public const int HotkeyIdStartStop = 9001;
    public const int HotkeyIdPauseResume = 9002;
    public const int HotkeyIdScreenshot = 9003;

    private const uint WM_HOTKEY = 0x0312;
    private const int GWLP_WNDPROC = -4;

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    private readonly ILoggerService _logger;
    private nint _hwnd;
    private nint _oldWndProc;
    private WndProcDelegate? _newWndProc;
    private bool _attached;

    public event Action? StartStopTriggered;
    public event Action? PauseResumeTriggered;
    public event Action? ScreenshotTriggered;

    // Optional external message handler (e.g. for TrayIcon callback message)
    public Func<nint, uint, nint, nint, bool>? CustomMessageHandler { get; set; }

    public GlobalHotkeyService(ILoggerService logger)
    {
        _logger = logger;
    }

    public void Attach(nint hwnd)
    {
        if (_attached || hwnd == nint.Zero) return;
        _hwnd = hwnd;
        _newWndProc = CustomWndProc;
        _oldWndProc = SetWindowLongPtrW(_hwnd, GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(_newWndProc));
        _attached = true;
    }

    public void ApplyBindings(AppSettings settings)
    {
        if (!_attached) return;
        UnregisterAll();

        RegisterBinding(HotkeyIdStartStop, settings.StartStopHotkey);
        RegisterBinding(HotkeyIdPauseResume, settings.PauseResumeHotkey);
        RegisterBinding(HotkeyIdScreenshot, settings.ScreenshotHotkey);
    }

    private void RegisterBinding(int id, HotkeyBinding binding)
    {
        if (binding.VirtualKey == 0) return;
        var ok = RegisterHotKey(_hwnd, id, binding.Modifiers, binding.VirtualKey);
        if (ok)
        {
            _logger.Info("Hotkeys", $"Registered global hotkey '{binding.DisplayText}' for {binding.ActionName}");
        }
        else
        {
            _logger.Warn("Hotkeys", $"Could not register hotkey '{binding.DisplayText}' for {binding.ActionName} (may be in use by another app).");
        }
    }

    public void UnregisterAll()
    {
        if (_hwnd == nint.Zero) return;
        UnregisterHotKey(_hwnd, HotkeyIdStartStop);
        UnregisterHotKey(_hwnd, HotkeyIdPauseResume);
        UnregisterHotKey(_hwnd, HotkeyIdScreenshot);
    }

    private nint CustomWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_HOTKEY)
        {
            var id = (int)wParam;
            switch (id)
            {
                case HotkeyIdStartStop:
                    StartStopTriggered?.Invoke();
                    return nint.Zero;
                case HotkeyIdPauseResume:
                    PauseResumeTriggered?.Invoke();
                    return nint.Zero;
                case HotkeyIdScreenshot:
                    ScreenshotTriggered?.Invoke();
                    return nint.Zero;
            }
        }

        if (CustomMessageHandler is not null && CustomMessageHandler(hWnd, msg, wParam, lParam))
            return nint.Zero;

        return CallWindowProcW(_oldWndProc, hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        UnregisterAll();
        if (_attached && _hwnd != nint.Zero && _oldWndProc != nint.Zero)
        {
            SetWindowLongPtrW(_hwnd, GWLP_WNDPROC, _oldWndProc);
            _attached = false;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint hWnd, int id);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll")]
    private static extern nint CallWindowProcW(nint lpPrevWndFunc, nint hWnd, uint msg, nint wParam, nint lParam);
}
