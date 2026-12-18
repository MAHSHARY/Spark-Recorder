using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SparkRecorder.Capture;
using SparkRecorder.Core.Interfaces;
using SparkRecorder.Core.Models;
using SparkRecorder.Core.Services;

namespace SparkRecorder.Screenshots;

public sealed class ScreenshotService : IScreenshotService
{
    private readonly ILoggerService _logger;

    public ScreenshotService(ILoggerService logger)
    {
        _logger = logger;
    }

    public Task<ScreenshotResult> CaptureAsync(
        ScreenshotMode mode,
        ScreenshotFormat format,
        string outputDirectory,
        CaptureRect? customRegion = null,
        int monitorIndex = 0,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var bounds = ResolveBounds(mode, customRegion, monitorIndex);
            if (!bounds.IsValid)
                throw new InvalidOperationException("Could not resolve valid capture bounds for screenshot.");

            var dir = string.IsNullOrWhiteSpace(outputDirectory)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Spark Recorder")
                : outputDirectory;
            Directory.CreateDirectory(dir);

            var ext = SparkFormatters.GetScreenshotExtension(format);
            var fileName = $"SparkShot_{DateTime.Now:yyyy-MM-dd_HH-mm-ss-fff}{ext}";
            var outputPath = Path.Combine(dir, fileName);

            using var bitmap = CaptureScreenBitmap(bounds);
            SaveBitmap(bitmap, outputPath, format);

            byte[] previewBytes;
            using (var ms = new MemoryStream())
            {
                bitmap.Save(ms, ImageFormat.Png);
                previewBytes = ms.ToArray();
            }

            _logger.Info("Screenshots", $"Captured {mode} screenshot ({bounds.Width}x{bounds.Height}) -> {outputPath}");
            return new ScreenshotResult
            {
                FilePath = outputPath,
                Width = bounds.Width,
                Height = bounds.Height,
                Format = format,
                CapturedAtUtc = DateTime.UtcNow,
                PngPreviewBytes = previewBytes
            };
        }, ct);
    }

    public Task<string> SaveAsAsync(byte[] pngBytes, string destinationPath, ScreenshotFormat format, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

            using var ms = new MemoryStream(pngBytes);
            using var bitmap = new Bitmap(ms);
            SaveBitmap(bitmap, destinationPath, format);
            _logger.Info("Screenshots", $"Saved screenshot copy -> {destinationPath}");
            return destinationPath;
        }, ct);
    }

    private static CaptureRect ResolveBounds(ScreenshotMode mode, CaptureRect? customRegion, int monitorIndex)
    {
        switch (mode)
        {
            case ScreenshotMode.SelectedArea when customRegion is { IsValid: true }:
                return customRegion.Value;

            case ScreenshotMode.ActiveWindow:
                var fg = DisplayAndWindowEnumerator.GetForegroundWindowInfo();
                if (fg is not null && fg.Bounds.IsValid)
                    return fg.Bounds;
                break;
        }

        var displays = DisplayAndWindowEnumerator.GetDisplays();
        if (displays.Count == 0)
            return DisplayAndWindowEnumerator.GetVirtualScreenBounds();

        var idx = Math.Clamp(monitorIndex, 0, displays.Count - 1);
        return displays[idx].Bounds;
    }

    private static Bitmap CaptureScreenBitmap(CaptureRect bounds)
    {
        var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        var hdcDest = g.GetHdc();
        var hdcSrc = GetDC(nint.Zero);
        try
        {
            BitBlt(hdcDest, 0, 0, bounds.Width, bounds.Height, hdcSrc, bounds.X, bounds.Y, 0x00CC0020 | 0x40000000);
        }
        finally
        {
            g.ReleaseHdc(hdcDest);
            ReleaseDC(nint.Zero, hdcSrc);
        }
        return bmp;
    }

    private static void SaveBitmap(Bitmap bitmap, string path, ScreenshotFormat format)
    {
        switch (format)
        {
            case ScreenshotFormat.Jpg:
                var jpegCodec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
                if (jpegCodec is not null)
                {
                    using var ep = new EncoderParameters(1);
                    ep.Param[0] = new EncoderParameter(Encoder.Quality, 92L);
                    bitmap.Save(path, jpegCodec, ep);
                }
                else
                {
                    bitmap.Save(path, ImageFormat.Jpeg);
                }
                break;

            case ScreenshotFormat.Bmp:
                bitmap.Save(path, ImageFormat.Bmp);
                break;

            default:
                bitmap.Save(path, ImageFormat.Png);
                break;
        }
    }

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hWnd, nint hDC);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(nint hdcDest, int nXDest, int nYDest, int nWidth, int nHeight, nint hdcSrc, int nXSrc, int nYSrc, uint dwRop);
}
