using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Shapes;
using SparkRecorder.App.Services;
using SparkRecorder.Capture;
using SparkRecorder.Core.Models;
using Windows.Foundation;
using Windows.System;

namespace SparkRecorder.App.Windows;

public sealed partial class RegionSelectorWindow : Window
{
    private readonly CaptureRect _virtualBounds;
    private readonly TaskCompletionSource<CaptureRect?> _tcs = new();
    private double _selX;
    private double _selY;
    private double _selW;
    private double _selH;

    private string? _activeHandle;
    private bool _isDraggingSelection;
    private bool _isDrawingNew;
    private Point _dragOrigin;
    private double _origX, _origY, _origW, _origH;

    public RegionSelectorWindow(CaptureRect initialRegion)
    {
        InitializeComponent();
        _virtualBounds = DisplayAndWindowEnumerator.GetVirtualScreenBounds();
        WindowInterop.ConfigureFullScreenOverlay(
            this,
            _virtualBounds.X, _virtualBounds.Y,
            _virtualBounds.Width, _virtualBounds.Height,
            alpha: 195);

        if (initialRegion.IsValid)
        {
            var dpi = GetDpiScale();
            _selX = Math.Clamp((initialRegion.X - _virtualBounds.X) / dpi, 20, Math.Max(20, _virtualBounds.Width / dpi - 200));
            _selY = Math.Clamp((initialRegion.Y - _virtualBounds.Y) / dpi, 20, Math.Max(20, _virtualBounds.Height / dpi - 200));
            _selW = Math.Clamp(initialRegion.Width / dpi, 120, _virtualBounds.Width / dpi - _selX);
            _selH = Math.Clamp(initialRegion.Height / dpi, 120, _virtualBounds.Height / dpi - _selY);
        }
        else
        {
            var dpi = GetDpiScale();
            _selW = Math.Min(1280 / dpi, (_virtualBounds.Width / dpi) * 0.65);
            _selH = Math.Min(720 / dpi, (_virtualBounds.Height / dpi) * 0.65);
            _selX = ((_virtualBounds.Width / dpi) - _selW) / 2;
            _selY = ((_virtualBounds.Height / dpi) - _selH) / 2;
        }

        UpdateVisuals();
        Closed += (_, _) => _tcs.TrySetResult(null);
    }

    public Task<CaptureRect?> PickRegionAsync()
    {
        Activate();
        return _tcs.Task;
    }

    private void UpdateVisuals()
    {
        _selW = Math.Max(64, _selW);
        _selH = Math.Max(64, _selH);

        Canvas.SetLeft(SelectionBorder, _selX);
        Canvas.SetTop(SelectionBorder, _selY);
        SelectionBorder.Width = _selW;
        SelectionBorder.Height = _selH;

        var dpi = GetDpiScale();
        var absX = (int)Math.Round(_virtualBounds.X + _selX * dpi);
        var absY = (int)Math.Round(_virtualBounds.Y + _selY * dpi);
        var w = (int)Math.Round(_selW * dpi) & ~1;
        var h = (int)Math.Round(_selH * dpi) & ~1;
        DimensionLabel.Text = $"{w} × {h}  @ ({absX}, {absY})";

        PositionHandle(HandleNW, _selX, _selY);
        PositionHandle(HandleN, _selX + _selW / 2, _selY);
        PositionHandle(HandleNE, _selX + _selW, _selY);
        PositionHandle(HandleE, _selX + _selW, _selY + _selH / 2);
        PositionHandle(HandleSE, _selX + _selW, _selY + _selH);
        PositionHandle(HandleS, _selX + _selW / 2, _selY + _selH);
        PositionHandle(HandleSW, _selX, _selY + _selH);
        PositionHandle(HandleW, _selX, _selY + _selH / 2);

        var virtW = _virtualBounds.Width / dpi;
        var virtH = _virtualBounds.Height / dpi;
        var barY = _selY + _selH + 14;
        if (barY + 56 > virtH) barY = Math.Max(12, _selY - 56);
        Canvas.SetLeft(ActionBar, Math.Clamp(_selX, 12, Math.Max(12, virtW - 420)));
        Canvas.SetTop(ActionBar, barY);
    }

    private static void PositionHandle(Rectangle handle, double cx, double cy)
    {
        Canvas.SetLeft(handle, cx - handle.Width / 2);
        Canvas.SetTop(handle, cy - handle.Height / 2);
    }

    private void Handle_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Rectangle r && r.Tag is string tag)
        {
            _activeHandle = tag;
            _dragOrigin = e.GetCurrentPoint(OverlayCanvas).Position;
            _origX = _selX; _origY = _selY; _origW = _selW; _origH = _selH;
            OverlayCanvas.CapturePointer(e.Pointer);
            e.Handled = true;
        }
    }

    private void ActionBar_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
    }

    private void OverlayCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_activeHandle is not null) return;
        var pt = e.GetCurrentPoint(OverlayCanvas).Position;
        _dragOrigin = pt;
        _origX = _selX; _origY = _selY; _origW = _selW; _origH = _selH;

        if (pt.X >= _selX && pt.X <= _selX + _selW && pt.Y >= _selY && pt.Y <= _selY + _selH)
        {
            _isDraggingSelection = true;
        }
        else
        {
            _isDrawingNew = true;
            _selX = pt.X;
            _selY = pt.Y;
            _selW = 64;
            _selH = 64;
        }

        OverlayCanvas.CapturePointer(e.Pointer);
    }

    private void OverlayCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(OverlayCanvas).Position;
        var dx = pt.X - _dragOrigin.X;
        var dy = pt.Y - _dragOrigin.Y;

        if (_activeHandle is not null)
        {
            if (_activeHandle.Contains('W'))
            {
                var newX = Math.Min(_origX + _origW - 64, _origX + dx);
                _selW = _origW + (_origX - newX);
                _selX = newX;
            }
            if (_activeHandle.Contains('E'))
            {
                _selW = Math.Max(64, _origW + dx);
            }
            if (_activeHandle.Contains('N'))
            {
                var newY = Math.Min(_origY + _origH - 64, _origY + dy);
                _selH = _origH + (_origY - newY);
                _selY = newY;
            }
            if (_activeHandle.Contains('S'))
            {
                _selH = Math.Max(64, _origH + dy);
            }
            UpdateVisuals();
        }
        else if (_isDraggingSelection)
        {
            var dpi = GetDpiScale();
            var virtW = _virtualBounds.Width / dpi;
            var virtH = _virtualBounds.Height / dpi;
            _selX = Math.Clamp(_origX + dx, 0, Math.Max(0, virtW - _selW));
            _selY = Math.Clamp(_origY + dy, 0, Math.Max(0, virtH - _selH));
            UpdateVisuals();
        }
        else if (_isDrawingNew)
        {
            _selX = Math.Min(_dragOrigin.X, pt.X);
            _selY = Math.Min(_dragOrigin.Y, pt.Y);
            _selW = Math.Max(64, Math.Abs(pt.X - _dragOrigin.X));
            _selH = Math.Max(64, Math.Abs(pt.Y - _dragOrigin.Y));
            UpdateVisuals();
        }
    }

    private void OverlayCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _activeHandle = null;
        _isDraggingSelection = false;
        _isDrawingNew = false;
        OverlayCanvas.ReleasePointerCapture(e.Pointer);
    }

    private void Preset720_Click(object sender, RoutedEventArgs e)
    {
        var dpi = GetDpiScale();
        _selW = 1280 / dpi; _selH = 720 / dpi;
        UpdateVisuals();
    }

    private void Preset1080_Click(object sender, RoutedEventArgs e)
    {
        var dpi = GetDpiScale();
        _selW = Math.Min(1920, _virtualBounds.Width) / dpi;
        _selH = Math.Min(1080, _virtualBounds.Height) / dpi;
        UpdateVisuals();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        var dpi = GetDpiScale();
        var result = new CaptureRect(
            (int)Math.Round(_virtualBounds.X + _selX * dpi),
            (int)Math.Round(_virtualBounds.Y + _selY * dpi),
            (int)Math.Round(_selW * dpi),
            (int)Math.Round(_selH * dpi)).EnsureEvenDimensions();

        _tcs.TrySetResult(result);
        Close();
    }

    private double GetDpiScale()
    {
        if (RootGrid.XamlRoot is { RasterizationScale: > 0 } xr)
            return xr.RasterizationScale;
        var primary = DisplayAndWindowEnumerator.GetDisplays().FirstOrDefault(d => d.IsPrimary);
        return primary is { DpiScale: > 0 } ? primary.DpiScale : 1.0;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _tcs.TrySetResult(null);
        Close();
    }

    private void RootGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            _tcs.TrySetResult(null);
            Close();
        }
        else if (e.Key == VirtualKey.Enter)
        {
            Confirm_Click(sender, e);
        }
    }
}
