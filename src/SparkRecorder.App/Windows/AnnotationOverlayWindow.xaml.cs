using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SparkRecorder.App.Services;
using SparkRecorder.Capture;
using SparkRecorder.Core.Models;
using Windows.Graphics;
using Windows.System;

namespace SparkRecorder.App.Windows;

public sealed partial class AnnotationOverlayWindow : Window
{
    private const int CompactToolbarDipWidth = 824;
    private const int TextToolbarDipWidth = 930;
    private const int ToolbarDipHeight = 52;
    private const int ToolbarCornerRadiusDip = 12;
    private const int EscapeHotkeyId = 9101;
    private const uint WM_HOTKEY = 0x0312;
    private const uint VK_ESCAPE = 0x1B;
    private const int GWLP_WNDPROC = -4;

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    private readonly TransparentAnnotationCanvas _canvas;
    private readonly CaptureRect _screenBounds;
    private readonly double _dpi;
    private readonly nint _hwnd;
    private nint _oldWndProc;
    private WndProcDelegate? _wndProc;
    private bool _hotkeyRegistered;
    private bool _isDragging;
    private POINT _dragStartCursor;
    private PointInt32 _dragStartPos;

    private static readonly SolidColorBrush ActiveBg = new(global::Windows.UI.Color.FromArgb(255, 29, 99, 255));
    private static readonly SolidColorBrush ActiveBorder = new(global::Windows.UI.Color.FromArgb(255, 56, 189, 248));
    private static readonly SolidColorBrush IdleBg = new(global::Windows.UI.Color.FromArgb(255, 27, 35, 61));
    private static readonly SolidColorBrush IdleBorder = new(global::Windows.UI.Color.FromArgb(255, 51, 65, 85));
    private static readonly SolidColorBrush SelectedSwatchBorder = new(Colors.White);
    private static readonly SolidColorBrush UnselectedSwatchBorder = new(Colors.Transparent);

    public AnnotationOverlayWindow(nint controlBarHwnd = 0)
    {
        InitializeComponent();

        var primary = DisplayAndWindowEnumerator.GetDisplays().FirstOrDefault(d => d.IsPrimary);
        _screenBounds = primary?.Bounds ?? new CaptureRect(0, 0, 1920, 1080);
        _dpi = primary is { DpiScale: > 0 } ? primary.DpiScale : 1.0;

        var physW = (int)Math.Round(CompactToolbarDipWidth * _dpi);
        var physH = (int)Math.Round(ToolbarDipHeight * _dpi);
        var physRad = (int)Math.Round(ToolbarCornerRadiusDip * _dpi);
        var x = _screenBounds.X + (_screenBounds.Width - physW) / 2;
        var y = _screenBounds.Bottom - physH - (int)Math.Round(64 * _dpi);
        WindowInterop.ConfigureFloatingOverlay(this, physW, physH, x, y, resizable: false, physCornerRadius: physRad);
        WindowInterop.SetExcludeFromCapture(this, SparkAppHost.Instance.SettingsService.Current.ExcludeControlBarFromCapture);

        _hwnd = WindowInterop.GetHwnd(this);
        HookEscapeHotkey();

        _canvas = new TransparentAnnotationCanvas(_screenBounds, _hwnd, controlBarHwnd);
        _canvas.CloseRequested += () => DispatcherQueue.TryEnqueue(Close);

        Closed += (_, _) =>
        {
            UnhookEscapeHotkey();
            _canvas.Dispose();
        };
    }

    private void HookEscapeHotkey()
    {
        try
        {
            _wndProc = LocalWndProc;
            _oldWndProc = SetWindowLongPtrW(_hwnd, GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(_wndProc));
            _hotkeyRegistered = RegisterHotKey(_hwnd, EscapeHotkeyId, 0, VK_ESCAPE);
        }
        catch { }
    }

    private void UnhookEscapeHotkey()
    {
        try
        {
            if (_hotkeyRegistered && _hwnd != nint.Zero)
            {
                UnregisterHotKey(_hwnd, EscapeHotkeyId);
                _hotkeyRegistered = false;
            }
            if (_oldWndProc != nint.Zero && _hwnd != nint.Zero)
            {
                SetWindowLongPtrW(_hwnd, GWLP_WNDPROC, _oldWndProc);
                _oldWndProc = nint.Zero;
            }
        }
        catch { }
    }

    private nint LocalWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_HOTKEY && (int)wParam == EscapeHotkeyId)
        {
            DispatcherQueue.TryEnqueue(Close);
            return nint.Zero;
        }
        return CallWindowProcW(_oldWndProc, hWnd, msg, wParam, lParam);
    }

    private void ToolBtn_Click(object sender, RoutedEventArgs e)
    {
        Button[] all = [CursorBtn, PenBtn, HighlightBtn, ArrowBtn, RectBtn, CircleBtn, TextBtn, LaserBtn, EraserBtn];
        foreach (var b in all)
        {
            var selected = ReferenceEquals(b, sender);
            b.Background = selected ? ActiveBg : IdleBg;
            b.BorderBrush = selected ? ActiveBorder : IdleBorder;
        }

        if (sender is Button btn && btn.Tag is string tag && Enum.TryParse<AnnotationToolType>(tag, out var tool))
        {
            _canvas.ActiveTool = tool;
            _canvas.SetPassThrough(tool == AnnotationToolType.None);
            var showText = tool == AnnotationToolType.Text;
            InlineTextBox.Visibility = showText ? Visibility.Visible : Visibility.Collapsed;

            // Keep toolbar centered and clamped on screen when resizing for Text input
            var appWin = WindowInterop.GetAppWindow(this);
            var oldPos = appWin.Position;
            var oldW = appWin.Size.Width;
            var targetW = (int)Math.Round((showText ? TextToolbarDipWidth : CompactToolbarDipWidth) * _dpi);
            var targetH = (int)Math.Round(ToolbarDipHeight * _dpi);
            var targetRad = (int)Math.Round(ToolbarCornerRadiusDip * _dpi);
            var newX = Math.Clamp(oldPos.X + (oldW - targetW) / 2, _screenBounds.X + 8, Math.Max(_screenBounds.X + 8, _screenBounds.Right - targetW - 8));
            appWin.MoveAndResize(new RectInt32(newX, oldPos.Y, targetW, targetH));
            WindowInterop.ApplyRoundedWindowRegion(this, targetW, targetH, targetRad);
            _canvas.KeepBelowToolbar();

            if (showText) InlineTextBox.Focus(FocusState.Programmatic);
        }
    }

    private void InlineTextBox_TextChanged(object sender, TextChangedEventArgs e) =>
        _canvas.PendingText = InlineTextBox.Text;

    private void ColorSwatch_Click(object sender, RoutedEventArgs e)
    {
        Button[] swatches = [SwatchRed, SwatchBlue, SwatchGreen, SwatchYellow, SwatchWhite];
        foreach (var s in swatches)
            s.BorderBrush = ReferenceEquals(s, sender) ? SelectedSwatchBorder : UnselectedSwatchBorder;

        if (sender is Button btn && btn.Tag is string hex && SparkAppHost.TryParseHexColor(hex, out var col))
        {
            _canvas.ActiveColor = System.Drawing.Color.FromArgb(col.A, col.R, col.G, col.B);
        }
    }

    private void StrokeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_canvas is not null)
            _canvas.StrokeThickness = (float)e.NewValue;
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => _canvas.Undo();

    private void Clear_Click(object sender, RoutedEventArgs e) => _canvas.Clear();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ToolbarPill_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void ToolbarPill_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.GetCurrentPoint(ToolbarPill).Properties.IsLeftButtonPressed)
        {
            _isDragging = true;
            GetCursorPos(out _dragStartCursor);
            _dragStartPos = WindowInterop.GetAppWindow(this).Position;
            ToolbarPill.CapturePointer(e.Pointer);
        }
    }

    private void ToolbarPill_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging) return;
        GetCursorPos(out var cur);
        WindowInterop.GetAppWindow(this).Move(new PointInt32(_dragStartPos.X + (cur.X - _dragStartCursor.X), _dragStartPos.Y + (cur.Y - _dragStartCursor.Y)));
    }

    private void ToolbarPill_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_isDragging)
        {
            _isDragging = false;
            ToolbarPill.ReleasePointerCapture(e.Pointer);
            _canvas.KeepBelowToolbar();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint hWnd, int id);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll")]
    private static extern nint CallWindowProcW(nint lpPrevWndFunc, nint hWnd, uint msg, nint wParam, nint lParam);
}
