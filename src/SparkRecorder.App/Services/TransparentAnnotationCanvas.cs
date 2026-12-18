using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SparkRecorder.Core.Models;

namespace SparkRecorder.App.Services;

/// <summary>
/// True per-pixel alpha transparent screen annotation surface backed by Win32 UpdateLayeredWindow + cached DIB/GDI+.
/// Zero pink/magenta color-key artifacts, stays strictly behind the Annotation Toolbar and Floating Control Bar,
/// and supports low-latency 60Hz+ anti-aliased drawing over live desktops.
/// </summary>
public sealed class TransparentAnnotationCanvas : IDisposable
{
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_VISIBLE = 0x10000000;
    private const uint WS_EX_TOPMOST = 0x00000008;
    private const uint WS_EX_TRANSPARENT = 0x00000020;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_LAYERED = 0x00080000;
    private const uint WS_EX_NOACTIVATE = 0x08000000;

    private const int GWL_EXSTYLE = -20;
    private const uint WM_NCHITTEST = 0x0084;
    private const uint WM_WINDOWPOSCHANGING = 0x0046;
    private const uint WM_KEYDOWN = 0x0100;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint ULW_ALPHA = 0x00000002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const int HTTRANSPARENT = -1;
    private const int HTCLIENT = 1;
    private const int VK_ESCAPE = 0x1B;
    private const byte AC_SRC_OVER = 0x00;
    private const byte AC_SRC_ALPHA = 0x01;
    private const uint DIB_RGB_COLORS = 0;

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    private sealed class AnnotationItem
    {
        public AnnotationToolType Tool { get; init; }
        public Color Color { get; init; }
        public float Thickness { get; init; }
        public List<PointF> Points { get; } = [];
        public PointF Start { get; set; }
        public PointF End { get; set; }
        public string Text { get; set; } = string.Empty;
        public long CreatedTickMs { get; init; } = Environment.TickCount64;
    }

    private readonly CaptureRect _bounds;
    private readonly nint _toolbarHwnd;
    private readonly nint _controlBarHwnd;
    private readonly List<AnnotationItem> _items = [];
    private readonly List<AnnotationItem> _laserTrails = [];
    private readonly object _renderLock = new();

    private WndProcDelegate? _wndProc;
    private nint _hwnd;
    private string _className = string.Empty;
    private bool _isDrawing;
    private AnnotationItem? _activeItem;
    private Timer? _laserTimer;
    private bool _disposed;

    // Persistent reusable DIB surface (avoids allocating 8–33 MB Bitmap on every mouse move)
    private nint _screenDc;
    private nint _memDc;
    private nint _dibBitmap;
    private nint _oldBitmap;
    private nint _dibBits;
    private Bitmap? _surfaceBitmap;
    private Graphics? _surfaceGraphics;

    public AnnotationToolType ActiveTool { get; set; } = AnnotationToolType.Pen;
    public Color ActiveColor { get; set; } = Color.FromArgb(255, 239, 68, 68);
    public float StrokeThickness { get; set; } = 4f;
    public string PendingText { get; set; } = "Note";
    public bool IsPassThrough { get; private set; }
    public event Action? CloseRequested;

    public TransparentAnnotationCanvas(CaptureRect bounds, nint toolbarHwnd, nint controlBarHwnd = 0)
    {
        _bounds = bounds;
        _toolbarHwnd = toolbarHwnd;
        _controlBarHwnd = controlBarHwnd;

        InitializeReusableSurface();
        CreateLayeredWindow();
        KeepBelowToolbar();
        Render();

        _laserTimer = new Timer(_ =>
        {
            if (_disposed) return;
            bool changed;
            lock (_renderLock)
            {
                var now = Environment.TickCount64;
                var before = _laserTrails.Count;
                _laserTrails.RemoveAll(t => now - t.CreatedTickMs > 1100);
                changed = before > 0;
            }
            if (changed) Render();
        }, null, 33, 33);
    }

    private void InitializeReusableSurface()
    {
        _screenDc = GetDC(nint.Zero);
        _memDc = CreateCompatibleDC(_screenDc);

        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = _bounds.Width,
                biHeight = -_bounds.Height, // Top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0 // BI_RGB
            }
        };

        _dibBitmap = CreateDIBSection(_memDc, ref bmi, DIB_RGB_COLORS, out _dibBits, nint.Zero, 0);
        if (_dibBitmap != nint.Zero && _dibBits != nint.Zero)
        {
            _oldBitmap = SelectObject(_memDc, _dibBitmap);
            _surfaceBitmap = new Bitmap(_bounds.Width, _bounds.Height, _bounds.Width * 4, PixelFormat.Format32bppPArgb, _dibBits);
            _surfaceGraphics = Graphics.FromImage(_surfaceBitmap);
            _surfaceGraphics.SmoothingMode = SmoothingMode.AntiAlias;
            _surfaceGraphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            _surfaceGraphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        }
    }

    public void KeepBelowToolbar()
    {
        if (_hwnd == nint.Zero) return;
        // Keep the drawing canvas strictly below BOTH the Annotation Toolbar and Floating Control Bar
        if (_toolbarHwnd != nint.Zero && IsWindow(_toolbarHwnd))
        {
            SetWindowPos(_hwnd, _toolbarHwnd, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
        if (_controlBarHwnd != nint.Zero && IsWindow(_controlBarHwnd) && IsWindowVisible(_controlBarHwnd))
        {
            SetWindowPos(_controlBarHwnd, _toolbarHwnd != nint.Zero ? _toolbarHwnd : nint.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
    }

    public void SetPassThrough(bool passThrough)
    {
        if (_hwnd == nint.Zero || IsPassThrough == passThrough) return;
        IsPassThrough = passThrough;
        var ex = GetWindowLongW(_hwnd, GWL_EXSTYLE);
        if (passThrough) ex |= (int)WS_EX_TRANSPARENT;
        else ex &= ~(int)WS_EX_TRANSPARENT;
        SetWindowLongW(_hwnd, GWL_EXSTYLE, ex);
        KeepBelowToolbar();
        Render();
    }

    public void Undo()
    {
        lock (_renderLock)
        {
            if (_items.Count > 0) _items.RemoveAt(_items.Count - 1);
        }
        Render();
    }

    public void Clear()
    {
        lock (_renderLock)
        {
            _items.Clear();
            _laserTrails.Clear();
        }
        Render();
    }

    private void CreateLayeredWindow()
    {
        _className = "SparkAnnotationCanvas_" + Guid.NewGuid().ToString("N");
        _wndProc = WindowProc;

        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandleW(null),
            hCursor = LoadCursorW(nint.Zero, (nint)32515), // IDC_CROSS
            lpszClassName = _className
        };

        RegisterClassExW(ref wc);

        _hwnd = CreateWindowExW(
            WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            _className,
            "Spark Annotation Surface",
            WS_POPUP | WS_VISIBLE,
            _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height,
            nint.Zero, nint.Zero, wc.hInstance, nint.Zero);
    }

    private nint WindowProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        // Never allow the drawing canvas to rise above the Annotation Toolbar
        if (msg == WM_WINDOWPOSCHANGING && _toolbarHwnd != nint.Zero && IsWindow(_toolbarHwnd))
        {
            var wp = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            if ((wp.flags & SWP_NOZORDER) == 0 && wp.hwndInsertAfter != _toolbarHwnd)
            {
                wp.hwndInsertAfter = _toolbarHwnd;
                Marshal.StructureToPtr(wp, lParam, false);
            }
        }

        // Always pass pointer clicks through when over the Annotation Toolbar OR Floating Recording Overlay
        if (msg == WM_NCHITTEST)
        {
            if (IsPassThrough) return (nint)HTTRANSPARENT;

            var sx = (short)(lParam.ToInt64() & 0xFFFF);
            var sy = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
            if (IsPointInHwnd(sx, sy, _toolbarHwnd) || IsPointInHwnd(sx, sy, _controlBarHwnd))
                return (nint)HTTRANSPARENT;

            return (nint)HTCLIENT;
        }

        if (msg == WM_KEYDOWN && (int)wParam == VK_ESCAPE)
        {
            CloseRequested?.Invoke();
            return nint.Zero;
        }

        if (IsPassThrough) return DefWindowProcW(hWnd, msg, wParam, lParam);

        var x = (short)(lParam.ToInt64() & 0xFFFF);
        var y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
        var pt = new PointF(x, y);

        switch (msg)
        {
            case WM_LBUTTONDOWN:
                KeepBelowToolbar();
                SetCapture(hWnd);
                HandlePointerDown(pt);
                return nint.Zero;

            case WM_MOUSEMOVE:
                if (_isDrawing) HandlePointerMove(pt);
                return nint.Zero;

            case WM_LBUTTONUP:
                if (_isDrawing) HandlePointerUp(pt);
                ReleaseCapture();
                KeepBelowToolbar();
                return nint.Zero;
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private static bool IsPointInHwnd(int screenX, int screenY, nint hwnd)
    {
        if (hwnd == nint.Zero || !IsWindow(hwnd) || !IsWindowVisible(hwnd)) return false;
        if (!GetWindowRect(hwnd, out var rect)) return false;
        return screenX >= rect.Left && screenX <= rect.Right && screenY >= rect.Top && screenY <= rect.Bottom;
    }

    private void HandlePointerDown(PointF pt)
    {
        if (ActiveTool == AnnotationToolType.None) return;

        if (ActiveTool == AnnotationToolType.Eraser)
        {
            _isDrawing = true;
            EraseNear(pt);
            return;
        }

        if (ActiveTool == AnnotationToolType.Text)
        {
            var label = string.IsNullOrWhiteSpace(PendingText) ? "Note" : PendingText.Trim();
            lock (_renderLock)
            {
                _items.Add(new AnnotationItem
                {
                    Tool = AnnotationToolType.Text,
                    Color = ActiveColor,
                    Thickness = StrokeThickness,
                    Start = pt,
                    End = pt,
                    Text = label
                });
            }
            Render();
            return;
        }

        _isDrawing = true;
        _activeItem = new AnnotationItem
        {
            Tool = ActiveTool,
            Color = ActiveTool == AnnotationToolType.LaserPointer ? Color.FromArgb(255, 255, 42, 68) : ActiveColor,
            Thickness = StrokeThickness,
            Start = pt,
            End = pt
        };
        _activeItem.Points.Add(pt);

        lock (_renderLock)
        {
            if (ActiveTool == AnnotationToolType.LaserPointer)
                _laserTrails.Add(_activeItem);
            else
                _items.Add(_activeItem);
        }
        Render();
    }

    private void HandlePointerMove(PointF pt)
    {
        if (ActiveTool == AnnotationToolType.Eraser)
        {
            EraseNear(pt);
            return;
        }

        if (_activeItem is null) return;
        lock (_renderLock)
        {
            _activeItem.End = pt;
            if (_activeItem.Tool is AnnotationToolType.Pen or AnnotationToolType.Highlighter or AnnotationToolType.LaserPointer)
            {
                // Skip redundant micro-jitter points for smoother curves & lower CPU
                var last = _activeItem.Points[^1];
                var dx = pt.X - last.X;
                var dy = pt.Y - last.Y;
                if (dx * dx + dy * dy >= 2.25f)
                {
                    _activeItem.Points.Add(pt);
                }
            }
        }
        Render();
    }

    private void HandlePointerUp(PointF pt)
    {
        if (_activeItem is not null)
        {
            lock (_renderLock) { _activeItem.End = pt; }
        }
        _isDrawing = false;
        _activeItem = null;
        Render();
    }

    private void EraseNear(PointF pt)
    {
        const float r = 24f;
        bool removed;
        lock (_renderLock)
        {
            var before = _items.Count;
            _items.RemoveAll(item => HitTest(item, pt, r));
            removed = _items.Count != before;
        }
        if (removed) Render();
    }

    private static bool HitTest(AnnotationItem item, PointF pt, float radius)
    {
        if (item.Points.Count > 0)
        {
            foreach (var p in item.Points)
            {
                var dx = p.X - pt.X;
                var dy = p.Y - pt.Y;
                if (dx * dx + dy * dy <= radius * radius) return true;
            }
        }

        var minX = Math.Min(item.Start.X, item.End.X) - radius;
        var maxX = Math.Max(item.Start.X, item.End.X) + radius;
        var minY = Math.Min(item.Start.Y, item.End.Y) - radius;
        var maxY = Math.Max(item.Start.Y, item.End.Y) + radius;
        return pt.X >= minX && pt.X <= maxX && pt.Y >= minY && pt.Y <= maxY;
    }

    public void Render()
    {
        if (_disposed || _hwnd == nint.Zero || _surfaceGraphics is null) return;

        lock (_renderLock)
        {
            if (_disposed || _surfaceGraphics is null) return;

            // Alpha=1 is visually invisible (0.4% black) while still capturing mouse clicks for drawing;
            // Alpha=0 in Pass-Through mode lets every click go directly to underlying desktop apps.
            _surfaceGraphics.Clear(IsPassThrough ? Color.FromArgb(0, 0, 0, 0) : Color.FromArgb(1, 0, 0, 0));

            foreach (var item in _items)
                DrawItem(_surfaceGraphics, item, 1.0f);

            var now = Environment.TickCount64;
            foreach (var laser in _laserTrails)
            {
                var age = (now - laser.CreatedTickMs) / 1100.0f;
                var alphaScale = Math.Clamp(1.0f - age, 0f, 1f);
                DrawItem(_surfaceGraphics, laser, alphaScale);
            }

            var size = new SIZE { cx = _bounds.Width, cy = _bounds.Height };
            var srcPt = new POINT { x = 0, y = 0 };
            var dstPt = new POINT { x = _bounds.X, y = _bounds.Y };
            var blend = new BLENDFUNCTION
            {
                BlendOp = AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AC_SRC_ALPHA
            };

            UpdateLayeredWindow(_hwnd, _screenDc, ref dstPt, ref size, _memDc, ref srcPt, 0, ref blend, ULW_ALPHA);
        }
    }

    private static void DrawItem(Graphics g, AnnotationItem item, float alphaScale)
    {
        switch (item.Tool)
        {
            case AnnotationToolType.Pen:
                if (item.Points.Count >= 2)
                {
                    using var pen = new Pen(item.Color, item.Thickness)
                    {
                        StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
                    };
                    g.DrawLines(pen, item.Points.ToArray());
                }
                break;

            case AnnotationToolType.Highlighter:
                if (item.Points.Count >= 2)
                {
                    var col = Color.FromArgb(115, item.Color.R, item.Color.G, item.Color.B);
                    using var pen = new Pen(col, item.Thickness * 4.5f)
                    {
                        StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
                    };
                    g.DrawLines(pen, item.Points.ToArray());
                }
                break;

            case AnnotationToolType.LaserPointer:
                if (item.Points.Count >= 2 && alphaScale > 0.02f)
                {
                    var glowCol = Color.FromArgb((int)(130 * alphaScale), 255, 38, 70);
                    var coreCol = Color.FromArgb((int)(255 * alphaScale), 255, 235, 240);
                    using var glowPen = new Pen(glowCol, item.Thickness * 3.2f)
                    {
                        StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
                    };
                    using var corePen = new Pen(coreCol, Math.Max(2f, item.Thickness * 0.9f))
                    {
                        StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
                    };
                    var pts = item.Points.ToArray();
                    g.DrawLines(glowPen, pts);
                    g.DrawLines(corePen, pts);
                }
                break;

            case AnnotationToolType.Rectangle:
                {
                    var x = Math.Min(item.Start.X, item.End.X);
                    var y = Math.Min(item.Start.Y, item.End.Y);
                    var w = Math.Abs(item.End.X - item.Start.X);
                    var h = Math.Abs(item.End.Y - item.Start.Y);
                    if (w > 2 && h > 2)
                    {
                        using var pen = new Pen(item.Color, item.Thickness);
                        g.DrawRectangle(pen, x, y, w, h);
                    }
                }
                break;

            case AnnotationToolType.Circle:
                {
                    var x = Math.Min(item.Start.X, item.End.X);
                    var y = Math.Min(item.Start.Y, item.End.Y);
                    var w = Math.Abs(item.End.X - item.Start.X);
                    var h = Math.Abs(item.End.Y - item.Start.Y);
                    if (w > 2 && h > 2)
                    {
                        using var pen = new Pen(item.Color, item.Thickness);
                        g.DrawEllipse(pen, x, y, w, h);
                    }
                }
                break;

            case AnnotationToolType.Arrow:
                {
                    using var pen = new Pen(item.Color, item.Thickness)
                    {
                        StartCap = LineCap.Round, EndCap = LineCap.Round
                    };
                    g.DrawLine(pen, item.Start, item.End);
                    var angle = Math.Atan2(item.End.Y - item.Start.Y, item.End.X - item.Start.X);
                    var head = 14f + item.Thickness * 1.4f;
                    var p1 = item.End;
                    var p2 = new PointF((float)(item.End.X - head * Math.Cos(angle - Math.PI / 6)), (float)(item.End.Y - head * Math.Sin(angle - Math.PI / 6)));
                    var p3 = new PointF((float)(item.End.X - head * Math.Cos(angle + Math.PI / 6)), (float)(item.End.Y - head * Math.Sin(angle + Math.PI / 6)));
                    using var brush = new SolidBrush(item.Color);
                    g.FillPolygon(brush, [p1, p2, p3]);
                }
                break;

            case AnnotationToolType.Text:
                {
                    using var font = new Font("Segoe UI", 16f + item.Thickness, FontStyle.Bold);
                    var size = g.MeasureString(item.Text, font);
                    var bgRect = new RectangleF(item.Start.X - 6, item.Start.Y - 4, size.Width + 12, size.Height + 8);
                    using var bgBrush = new SolidBrush(Color.FromArgb(205, 13, 17, 30));
                    using var borderPen = new Pen(item.Color, 1.5f);
                    using var textBrush = new SolidBrush(item.Color);
                    g.FillRectangle(bgBrush, bgRect);
                    g.DrawRectangle(borderPen, bgRect.X, bgRect.Y, bgRect.Width, bgRect.Height);
                    g.DrawString(item.Text, font, textBrush, item.Start.X, item.Start.Y);
                }
                break;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _laserTimer?.Dispose();
        _laserTimer = null;

        lock (_renderLock)
        {
            if (_hwnd != nint.Zero)
            {
                DestroyWindow(_hwnd);
                _hwnd = nint.Zero;
            }
            _surfaceGraphics?.Dispose();
            _surfaceGraphics = null;
            _surfaceBitmap?.Dispose();
            _surfaceBitmap = null;
            if (_memDc != nint.Zero && _oldBitmap != nint.Zero)
                SelectObject(_memDc, _oldBitmap);
            if (_dibBitmap != nint.Zero)
            {
                DeleteObject(_dibBitmap);
                _dibBitmap = nint.Zero;
            }
            if (_memDc != nint.Zero)
            {
                DeleteDC(_memDc);
                _memDc = nint.Zero;
            }
            if (_screenDc != nint.Zero)
            {
                ReleaseDC(nint.Zero, _screenDc);
                _screenDc = nint.Zero;
            }
        }

        if (!string.IsNullOrEmpty(_className))
        {
            UnregisterClassW(_className, GetModuleHandleW(null));
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int x; public int y; }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx; public int cy; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public nint hwnd;
        public nint hwndInsertAfter;
        public int x, y, cx, cy;
        public uint flags;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public nint hIconSm;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? lpModuleName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEX lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool UnregisterClassW(string lpClassName, nint hInstance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, nint hWndParent, nint hMenu, nint hInstance, nint lpParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hWnd);
    [DllImport("user32.dll")] private static extern nint DefWindowProcW(nint hWnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint LoadCursorW(nint hInstance, nint lpCursorName);
    [DllImport("user32.dll")] private static extern nint SetCapture(nint hWnd);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLongW(nint hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hWnd, nint hDC);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint hdc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint hdc, ref BITMAPINFO pbmi, uint usage, out nint ppvBits, nint hSection, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint hdc, nint h);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint ho);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UpdateLayeredWindow(nint hwnd, nint hdcDst, ref POINT pptDst, ref SIZE psize, nint hdcSrc, ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);
}
