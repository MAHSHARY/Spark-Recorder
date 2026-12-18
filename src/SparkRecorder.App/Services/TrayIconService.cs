using System.Runtime.InteropServices;
using SparkRecorder.Core.Interfaces;

namespace SparkRecorder.App.Services;

public sealed class TrayIconService : IDisposable
{
    public const uint WM_TRAYICON = 0x8001;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONUP = 0x0205;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;

    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint NIF_INFO = 0x00000010;

    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x00000010;
    private const uint MF_STRING = 0x00000000;
    private const uint MF_SEPARATOR = 0x00000800;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_NONOTIFY = 0x0080;

    private const uint CMD_OPEN = 1001;
    private const uint CMD_TOGGLE_RECORD = 1002;
    private const uint CMD_SCREENSHOT = 1003;
    private const uint CMD_EXIT = 1004;

    private readonly ILoggerService _logger;
    private nint _hwnd;
    private nint _hIcon;
    private bool _created;

    public event Action? OpenRequested;
    public event Action? ToggleRecordingRequested;
    public event Action? ScreenshotRequested;
    public event Action? ExitRequested;

    public TrayIconService(ILoggerService logger)
    {
        _logger = logger;
    }

    public void Initialize(nint hwnd)
    {
        if (_created || hwnd == nint.Zero) return;
        _hwnd = hwnd;

        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "SparkRecorder.ico");
        if (File.Exists(icoPath))
        {
            _hIcon = LoadImageW(nint.Zero, icoPath, IMAGE_ICON, 16, 16, LR_LOADFROMFILE);
        }

        var data = CreateBaseData("Spark Recorder");
        data.uFlags = NIF_MESSAGE | NIF_TIP | (_hIcon != nint.Zero ? NIF_ICON : 0);
        if (Shell_NotifyIconW(NIM_ADD, ref data))
        {
            _created = true;
            _logger.Info("Tray", "System tray icon initialized.");
        }
    }

    public void UpdateTooltip(string text)
    {
        if (!_created) return;
        var data = CreateBaseData(text);
        data.uFlags = NIF_TIP;
        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    public void ShowBalloon(string title, string message)
    {
        if (!_created) return;
        var data = CreateBaseData("Spark Recorder");
        data.uFlags = NIF_INFO;
        data.szInfoTitle = title.Length > 63 ? title[..63] : title;
        data.szInfo = message.Length > 255 ? message[..255] : message;
        data.dwInfoFlags = 1; // NIIF_INFO
        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    public bool HandleWindowMessage(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg != WM_TRAYICON) return false;
        var mouseMsg = (uint)(lParam.ToInt64() & 0xFFFF);

        if (mouseMsg == WM_LBUTTONDBLCLK)
        {
            OpenRequested?.Invoke();
            return true;
        }

        if (mouseMsg == WM_RBUTTONUP)
        {
            ShowContextMenu();
            return true;
        }

        return false;
    }

    private void ShowContextMenu()
    {
        var menu = CreatePopupMenu();
        try
        {
            AppendMenuW(menu, MF_STRING, CMD_OPEN, "Open Spark Recorder");
            AppendMenuW(menu, MF_STRING, CMD_TOGGLE_RECORD, "Start / Stop Recording (F9)");
            AppendMenuW(menu, MF_STRING, CMD_SCREENSHOT, "Take Screenshot (F11)");
            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING, CMD_EXIT, "Exit Spark Recorder");

            GetCursorPos(out var pt);
            SetForegroundWindow(_hwnd);
            var cmd = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_NONOTIFY, pt.X, pt.Y, 0, _hwnd, nint.Zero);
            switch (cmd)
            {
                case CMD_OPEN: OpenRequested?.Invoke(); break;
                case CMD_TOGGLE_RECORD: ToggleRecordingRequested?.Invoke(); break;
                case CMD_SCREENSHOT: ScreenshotRequested?.Invoke(); break;
                case CMD_EXIT: ExitRequested?.Invoke(); break;
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private NOTIFYICONDATA CreateBaseData(string tip) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = 1,
        uCallbackMessage = WM_TRAYICON,
        hIcon = _hIcon,
        szTip = tip.Length > 127 ? tip[..127] : tip,
        szInfo = string.Empty,
        szInfoTitle = string.Empty
    };

    public void Dispose()
    {
        if (_created)
        {
            var data = CreateBaseData(string.Empty);
            Shell_NotifyIconW(NIM_DELETE, ref data);
            _created = false;
        }
        if (_hIcon != nint.Zero)
        {
            DestroyIcon(_hIcon);
            _hIcon = nint.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATA lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint LoadImageW(nint hInst, string lpszName, uint uType, int cxDesired, int cyDesired, uint fuLoad);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint hIcon);

    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(nint hMenu, uint uFlags, uint uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenu(nint hMenu, uint uFlags, int x, int y, int nReserved, nint hWnd, nint prcRect);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(nint hMenu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);
}
