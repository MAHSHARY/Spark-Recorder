using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace SparkRecorder.App.Services;

public static class WindowInterop
{
    public const uint WDA_NONE = 0x00000000;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    private const int GWL_EXSTYLE = -20;
    private const int GWL_STYLE = -16;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_CAPTION = 0x00C00000;
    private const int WS_THICKFRAME = 0x00040000;
    private const int WS_BORDER = 0x00800000;
    private const int WS_DLGFRAME = 0x00400000;
    private const int WS_SYSMENU = 0x00080000;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const uint LWA_COLORKEY = 0x00000001;
    private const uint LWA_ALPHA = 0x00000002;
    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;
    private const int SW_SHOW = 5;
    private const int SW_RESTORE = 9;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const int DWMWA_NCRENDERING_POLICY = 2;
    private const int DWMNCRP_DISABLED = 1;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWCP_ROUND = 2;
    private const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;

    public static nint GetHwnd(Window window) => WindowNative.GetWindowHandle(window);

    public static AppWindow GetAppWindow(Window window)
    {
        var hwnd = GetHwnd(window);
        var id = Win32Interop.GetWindowIdFromWindow(hwnd);
        return AppWindow.GetFromWindowId(id);
    }

    public static void SetExcludeFromCapture(Window window, bool exclude)
    {
        try
        {
            var hwnd = GetHwnd(window);
            SetWindowDisplayAffinity(hwnd, exclude ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
        }
        catch { }
    }

    public static void SetWindowIcon(Window window)
    {
        try
        {
            var ico = Path.Combine(AppContext.BaseDirectory, "Assets", "SparkRecorder.ico");
            if (File.Exists(ico))
            {
                GetAppWindow(window).SetIcon(ico);
            }
        }
        catch { }
    }

    public static void ApplyRoundedCorners(Window window)
    {
        try
        {
            var hwnd = GetHwnd(window);
            int pref = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
            uint noBorder = DWMWA_COLOR_NONE;
            DwmSetWindowAttributeUint(hwnd, DWMWA_BORDER_COLOR, ref noBorder, sizeof(uint));
        }
        catch { }
    }

    public static void ApplyRoundedWindowRegion(Window window, int physWidth, int physHeight, int physCornerRadius)
    {
        try
        {
            var hwnd = GetHwnd(window);

            // Disable DWM rectangular frame, border, and shadow so NO outer box EVER shows outside rounded corners!
            int ncrp = DWMNCRP_DISABLED;
            DwmSetWindowAttribute(hwnd, DWMWA_NCRENDERING_POLICY, ref ncrp, sizeof(int));

            int cornerPref = DWMWCP_DONOTROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

            uint noBorder = DWMWA_COLOR_NONE;
            DwmSetWindowAttributeUint(hwnd, DWMWA_BORDER_COLOR, ref noBorder, sizeof(uint));

            var diameter = Math.Max(2, physCornerRadius * 2);
            var hRgn = CreateRoundRectRgn(0, 0, physWidth + 1, physHeight + 1, diameter, diameter);
            if (hRgn != nint.Zero)
            {
                // OS takes ownership of hRgn on success; only delete on failure
                if (SetWindowRgn(hwnd, hRgn, true) == 0)
                    DeleteObject(hRgn);
            }
        }
        catch { }
    }

    public static void ConfigureFloatingOverlay(Window window, int width, int height, int x, int y, bool resizable = false, int physCornerRadius = 0)
    {
        var hwnd = GetHwnd(window);
        var appWin = GetAppWindow(window);
        appWin.IsShownInSwitchers = false;

        if (appWin.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsResizable = resizable;
            presenter.SetBorderAndTitleBar(false, false);
        }

        // Strip all Win32 non-client frame/border bits for a pure borderless popup
        if (!resizable)
        {
            var style = GetWindowLongW(hwnd, GWL_STYLE);
            style &= ~(WS_CAPTION | WS_THICKFRAME | WS_BORDER | WS_DLGFRAME | WS_SYSMENU);
            style |= WS_POPUP;
            SetWindowLongW(hwnd, GWL_STYLE, style);

            var exStyle = GetWindowLongW(hwnd, GWL_EXSTYLE);
            exStyle |= WS_EX_TOOLWINDOW;
            SetWindowLongW(hwnd, GWL_EXSTYLE, exStyle);

            SetWindowPos(hwnd, nint.Zero, x, y, width, height, SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }
        else
        {
            appWin.MoveAndResize(new RectInt32(x, y, width, height));
        }

        if (physCornerRadius > 0)
            ApplyRoundedWindowRegion(window, width, height, physCornerRadius);
        else
            ApplyRoundedCorners(window);
    }

    public static void ConfigureFullScreenOverlay(Window window, int x, int y, int width, int height, byte alpha = 255, uint? colorKeyRgb = null)
    {
        var hwnd = GetHwnd(window);
        var appWin = GetAppWindow(window);
        appWin.IsShownInSwitchers = false;

        if (appWin.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsResizable = false;
            presenter.SetBorderAndTitleBar(false, false);
        }

        var style = GetWindowLongW(hwnd, GWL_STYLE);
        style &= ~(WS_CAPTION | WS_THICKFRAME);
        SetWindowLongW(hwnd, GWL_STYLE, style);

        var exStyle = GetWindowLongW(hwnd, GWL_EXSTYLE);
        exStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW;
        SetWindowLongW(hwnd, GWL_EXSTYLE, exStyle);

        if (colorKeyRgb.HasValue)
        {
            SetLayeredWindowAttributes(hwnd, colorKeyRgb.Value, alpha, LWA_COLORKEY | (alpha < 255 ? LWA_ALPHA : 0));
        }
        else
        {
            SetLayeredWindowAttributes(hwnd, 0, alpha, LWA_ALPHA);
        }

        appWin.MoveAndResize(new RectInt32(x, y, width, height));
    }

    public static void SetClickThrough(Window window, bool clickThrough)
    {
        var hwnd = GetHwnd(window);
        var exStyle = GetWindowLongW(hwnd, GWL_EXSTYLE);
        if (clickThrough)
            exStyle |= WS_EX_TRANSPARENT | WS_EX_LAYERED;
        else
            exStyle &= ~WS_EX_TRANSPARENT;
        SetWindowLongW(hwnd, GWL_EXSTYLE, exStyle);
    }

    public static void HideWindow(Window window) => ShowWindow(GetHwnd(window), SW_HIDE);

    public static void ShowWindowNoActivate(Window window) => ShowWindow(GetHwnd(window), SW_SHOWNOACTIVATE);

    public static void ShowAndFocusWindow(Window window)
    {
        var hwnd = GetHwnd(window);
        ShowWindow(hwnd, SW_SHOW);
        ShowWindow(hwnd, SW_RESTORE);
        SetForegroundWindow(hwnd);
    }

    public static void OpenFileWithDefaultApp(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;
        try
        {
            Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
        }
        catch { }
    }

    public static void RevealInExplorer(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path))
                Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Directory.Exists(path))
                Process.Start("explorer.exe", $"\"{path}\"");
        }
        catch { }
    }

    public static async Task<string?> PickFolderAsync(Window owner)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, GetHwnd(owner));
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    public static async Task<string?> PickSingleFileAsync(Window owner, params string[] extensions)
    {
        var picker = new FileOpenPicker();
        foreach (var ext in extensions)
            picker.FileTypeFilter.Add(ext.StartsWith('.') ? ext : "." + ext);
        InitializeWithWindow.Initialize(picker, GetHwnd(owner));
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    public static async Task<IReadOnlyList<string>> PickMultipleFilesAsync(Window owner, params string[] extensions)
    {
        var picker = new FileOpenPicker();
        foreach (var ext in extensions)
            picker.FileTypeFilter.Add(ext.StartsWith('.') ? ext : "." + ext);
        InitializeWithWindow.Initialize(picker, GetHwnd(owner));
        var files = await picker.PickMultipleFilesAsync();
        return files?.Select(f => f.Path).ToList() ?? [];
    }

    public static async Task<string?> PickSaveFileAsync(Window owner, string suggestedName, string fileTypeLabel, string extension)
    {
        var picker = new FileSavePicker
        {
            SuggestedFileName = suggestedName
        };
        var normalizedExt = extension.StartsWith('.') ? extension : "." + extension;
        picker.FileTypeChoices.Add(fileTypeLabel, new List<string> { normalizedExt });
        InitializeWithWindow.Initialize(picker, GetHwnd(owner));
        var file = await picker.PickSaveFileAsync();
        return file?.Path;
    }

    public static string FormatHotkey(uint modifiers, uint vk)
    {
        var parts = new List<string>();
        if ((modifiers & 2) != 0) parts.Add("Ctrl");
        if ((modifiers & 1) != 0) parts.Add("Alt");
        if ((modifiers & 4) != 0) parts.Add("Shift");
        if ((modifiers & 8) != 0) parts.Add("Win");
        parts.Add(VirtualKeyToName(vk));
        return string.Join("+", parts);
    }

    public static string VirtualKeyToName(uint vk) => vk switch
    {
        >= 0x70 and <= 0x7B => $"F{vk - 0x6F}",
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        0x20 => "Space",
        0x2C => "PrintScreen",
        0x13 => "Pause",
        0x2D => "Insert",
        0x2E => "Delete",
        _ => $"Key(0x{vk:X2})"
    };

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(nint hWnd, uint dwAffinity);

    [DllImport("user32.dll")]
    private static extern int GetWindowLongW(nint hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLongW(nint hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(nint hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
    private static extern int DwmSetWindowAttributeUint(nint hwnd, int attr, ref uint attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("gdi32.dll")]
    private static extern nint CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(nint hWnd, nint hRgn, bool bRedraw);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint hObject);
}
