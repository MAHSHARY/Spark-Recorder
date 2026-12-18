using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using SparkRecorder.Core.Models;

namespace SparkRecorder.Capture;

public static class DisplayAndWindowEnumerator
{
    public static IReadOnlyList<DisplayInfo> GetDisplays()
    {
        var displays = new List<DisplayInfo>();
        var idx = 0;

        NativeWin32.EnumDisplayMonitors(nint.Zero, nint.Zero, (nint hMonitor, nint _, ref NativeWin32.RECT _, nint _) =>
        {
            var mi = new NativeWin32.MONITORINFOEX
            {
                cbSize = Marshal.SizeOf<NativeWin32.MONITORINFOEX>()
            };

            if (NativeWin32.GetMonitorInfoW(hMonitor, ref mi))
            {
                var dm = new NativeWin32.DEVMODE
                {
                    dmSize = (short)Marshal.SizeOf<NativeWin32.DEVMODE>()
                };
                var refresh = 60;
                if (NativeWin32.EnumDisplaySettingsW(mi.szDevice, NativeWin32.ENUM_CURRENT_SETTINGS, ref dm) && dm.dmDisplayFrequency > 0)
                {
                    refresh = dm.dmDisplayFrequency;
                }

                var dpiScale = 1.0;
                if (NativeWin32.GetDpiForMonitor(hMonitor, 0, out var dpiX, out _) == 0 && dpiX > 0)
                {
                    dpiScale = dpiX / 96.0;
                }

                var isPrimary = (mi.dwFlags & 1) != 0;
                displays.Add(new DisplayInfo
                {
                    Index = idx++,
                    MonitorHandle = hMonitor,
                    DeviceName = mi.szDevice,
                    FriendlyName = isPrimary ? $"Primary Display ({mi.szDevice})" : $"Display {idx} ({mi.szDevice})",
                    Bounds = new CaptureRect(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Width, mi.rcMonitor.Height),
                    IsPrimary = isPrimary,
                    DpiScale = dpiScale,
                    RefreshRateHz = refresh
                });
            }
            return true;
        }, nint.Zero);

        // Sort primary first, then left-to-right
        displays.Sort((a, b) =>
        {
            if (a.IsPrimary != b.IsPrimary) return a.IsPrimary ? -1 : 1;
            return a.Bounds.X.CompareTo(b.Bounds.X);
        });
        for (var i = 0; i < displays.Count; i++)
            displays[i].Index = i;

        return displays;
    }

    public static CaptureRect GetVirtualScreenBounds()
    {
        var x = NativeWin32.GetSystemMetrics(NativeWin32.SM_XVIRTUALSCREEN);
        var y = NativeWin32.GetSystemMetrics(NativeWin32.SM_YVIRTUALSCREEN);
        var w = NativeWin32.GetSystemMetrics(NativeWin32.SM_CXVIRTUALSCREEN);
        var h = NativeWin32.GetSystemMetrics(NativeWin32.SM_CYVIRTUALSCREEN);
        return new CaptureRect(x, y, Math.Max(2, w), Math.Max(2, h));
    }

    public static IReadOnlyList<WindowInfo> GetCapturableWindows(int? excludeProcessId = null)
    {
        var list = new List<WindowInfo>();
        var currentPid = excludeProcessId ?? Environment.ProcessId;

        NativeWin32.EnumWindows((hWnd, _) =>
        {
            if (!NativeWin32.IsWindowVisible(hWnd)) return true;

            var len = NativeWin32.GetWindowTextLengthW(hWnd);
            if (len <= 0) return true;

            // Exclude DWM cloaked UWP background windows
            if (NativeWin32.DwmGetWindowAttribute(hWnd, NativeWin32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            var sb = new StringBuilder(len + 1);
            NativeWin32.GetWindowTextW(hWnd, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (string.IsNullOrWhiteSpace(title) || title == "Program Manager")
                return true;

            NativeWin32.GetWindowThreadProcessId(hWnd, out var pid);
            if ((int)pid == currentPid) return true;

            var rect = GetWindowBounds(hWnd);
            if (rect.Width < 50 || rect.Height < 50) return true;

            var procName = string.Empty;
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                procName = proc.ProcessName;
            }
            catch
            {
                // Process may have exited or require elevation
            }

            list.Add(new WindowInfo
            {
                Handle = hWnd,
                Title = title,
                ProcessName = procName,
                ProcessId = (int)pid,
                Bounds = rect,
                IsMinimized = NativeWin32.IsIconic(hWnd)
            });

            return true;
        }, nint.Zero);

        list.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    public static CaptureRect GetWindowBounds(nint hWnd)
    {
        if (NativeWin32.DwmGetWindowAttribute(hWnd, NativeWin32.DWMWA_EXTENDED_FRAME_BOUNDS, out NativeWin32.RECT dwmRect, Marshal.SizeOf<NativeWin32.RECT>()) == 0 &&
            dwmRect.Width > 0 && dwmRect.Height > 0)
        {
            return new CaptureRect(dwmRect.Left, dwmRect.Top, dwmRect.Width, dwmRect.Height);
        }

        if (NativeWin32.GetWindowRect(hWnd, out var rect))
        {
            return new CaptureRect(rect.Left, rect.Top, rect.Width, rect.Height);
        }

        return new CaptureRect(0, 0, 0, 0);
    }

    public static WindowInfo? GetForegroundWindowInfo()
    {
        var hWnd = NativeWin32.GetForegroundWindow();
        if (hWnd == nint.Zero) return null;

        var len = NativeWin32.GetWindowTextLengthW(hWnd);
        var sb = new StringBuilder(Math.Max(1, len + 1));
        if (len > 0) NativeWin32.GetWindowTextW(hWnd, sb, sb.Capacity);

        NativeWin32.GetWindowThreadProcessId(hWnd, out var pid);
        var procName = string.Empty;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            procName = p.ProcessName;
        }
        catch { }

        return new WindowInfo
        {
            Handle = hWnd,
            Title = sb.ToString().Trim(),
            ProcessName = procName,
            ProcessId = (int)pid,
            Bounds = GetWindowBounds(hWnd),
            IsMinimized = NativeWin32.IsIconic(hWnd)
        };
    }
}
