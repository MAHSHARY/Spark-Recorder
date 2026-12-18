using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using SparkRecorder.App.Services;
using SparkRecorder.Core.Models;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Streams;

namespace SparkRecorder.App.Windows;

public sealed partial class ScreenshotPreviewWindow : Window
{
    private readonly ScreenshotResult _result;

    public ScreenshotPreviewWindow(ScreenshotResult result)
    {
        InitializeComponent();
        _result = result;
        WindowInterop.SetWindowIcon(this);
        WindowInterop.GetAppWindow(this).Resize(new SizeInt32(920, 620));

        InfoText.Text = $"{result.Width}×{result.Height} • Saved to {Path.GetFileName(result.FilePath)}";
        FormatCombo.SelectedIndex = result.Format switch
        {
            ScreenshotFormat.Jpg => 1,
            ScreenshotFormat.Bmp => 2,
            _ => 0
        };

        _ = LoadPreviewAsync();
    }

    private async Task LoadPreviewAsync()
    {
        if (_result.PngPreviewBytes is null) return;
        using var stream = new InMemoryRandomAccessStream();
        using var writer = new DataWriter(stream.GetOutputStreamAt(0));
        writer.WriteBytes(_result.PngPreviewBytes);
        await writer.StoreAsync();
        stream.Seek(0);

        var bmp = new BitmapImage();
        await bmp.SetSourceAsync(stream);
        PreviewImage.Source = bmp;
    }

    private async void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        if (_result.PngPreviewBytes is null) return;
        var fmt = FormatCombo.SelectedIndex switch
        {
            1 => ScreenshotFormat.Jpg,
            2 => ScreenshotFormat.Bmp,
            _ => ScreenshotFormat.Png
        };
        var ext = fmt.ToString().ToLowerInvariant();
        var dest = await WindowInterop.PickSaveFileAsync(this, Path.GetFileNameWithoutExtension(_result.FilePath), $"{ext.ToUpperInvariant()} Image", ext);
        if (!string.IsNullOrWhiteSpace(dest))
        {
            await SparkAppHost.Instance.ScreenshotService.SaveAsAsync(_result.PngPreviewBytes, dest, fmt);
            InfoText.Text = $"Saved copy to {Path.GetFileName(dest)}";
        }
    }

    private async void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(_result.FilePath);
            var dp = new DataPackage();
            dp.SetBitmap(RandomAccessStreamReference.CreateFromFile(file));
            Clipboard.SetContent(dp);
            InfoText.Text = "Copied screenshot to clipboard!";
        }
        catch (Exception ex)
        {
            InfoText.Text = $"Clipboard error: {ex.Message}";
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) =>
        WindowInterop.RevealInExplorer(_result.FilePath);

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
