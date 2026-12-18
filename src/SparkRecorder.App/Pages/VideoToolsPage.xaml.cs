using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using SparkRecorder.App.Services;
using SparkRecorder.Core.Models;

namespace SparkRecorder.App.Pages;

public sealed partial class VideoToolsPage : Page
{
    private readonly ObservableCollection<string> _mergeFiles = [];
    private CancellationTokenSource? _cts;
    private string? _lastOutputPath;

    public VideoToolsPage()
    {
        InitializeComponent();
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Enabled;
        MergeFilesList.ItemsSource = _mergeFiles;

        CropXBox.Minimum = 0;
        CropXBox.Value = 0;
        CropYBox.Minimum = 0;
        CropYBox.Value = 0;
        CropWBox.Minimum = 64;
        CropWBox.Value = 1280;
        CropHBox.Minimum = 64;
        CropHBox.Value = 720;
    }

    private async Task<string?> PickVideoAsync()
    {
        if (SparkAppHost.Instance.MainWindow is not { } mw) return null;
        return await WindowInterop.PickSingleFileAsync(mw, ".mp4", ".mkv", ".mov", ".avi", ".webm");
    }

    private async void BrowseTrim_Click(object sender, RoutedEventArgs e)
    {
        if (await PickVideoAsync() is { } p) TrimInputBox.Text = p;
    }

    private async void BrowseCrop_Click(object sender, RoutedEventArgs e)
    {
        if (await PickVideoAsync() is { } p) CropInputBox.Text = p;
    }

    private async void BrowseAudio_Click(object sender, RoutedEventArgs e)
    {
        if (await PickVideoAsync() is { } p) AudioInputBox.Text = p;
    }

    private async void BrowseConvert_Click(object sender, RoutedEventArgs e)
    {
        if (await PickVideoAsync() is { } p) ConvertInputBox.Text = p;
    }

    private async void BrowseCompress_Click(object sender, RoutedEventArgs e)
    {
        if (await PickVideoAsync() is { } p) CompressInputBox.Text = p;
    }

    private async void AddMergeFiles_Click(object sender, RoutedEventArgs e)
    {
        if (SparkAppHost.Instance.MainWindow is not { } mw) return;
        var files = await WindowInterop.PickMultipleFilesAsync(mw, ".mp4", ".mkv", ".mov", ".avi");
        foreach (var f in files) _mergeFiles.Add(f);
    }

    private void ClearMergeFiles_Click(object sender, RoutedEventArgs e) => _mergeFiles.Clear();

    private void CrfSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (CrfLabel is null) return;
        var crf = (int)e.NewValue;
        var desc = crf <= 21 ? "High Quality" : crf <= 27 ? "Balanced" : "Small Size";
        CrfLabel.Text = $"Compression Level (CRF {crf} – {desc})";
    }

    private async void RunTrim_Click(object sender, RoutedEventArgs e)
    {
        if (!TimeSpan.TryParse(TrimStartBox.Text, out var start) || !TimeSpan.TryParse(TrimEndBox.Text, out var end))
        {
            ToolStatusText.Text = "Invalid start/end time format. Use hh:mm:ss.";
            return;
        }
        var input = TrimInputBox.Text;
        var output = DeriveOutputPath(input, "_trimmed", Path.GetExtension(input));
        await ExecuteToolAsync("Trimming video...", (prog, ct) =>
            SparkAppHost.Instance.VideoToolsService.TrimAsync(input, output, start, end, TrimCopyCheck.IsChecked == true, prog, ct));
    }

    private async void RunCrop_Click(object sender, RoutedEventArgs e)
    {
        var input = CropInputBox.Text;
        var rect = new CaptureRect((int)CropXBox.Value, (int)CropYBox.Value, (int)CropWBox.Value, (int)CropHBox.Value);
        var output = DeriveOutputPath(input, "_cropped", ".mp4");
        await ExecuteToolAsync("Cropping video...", (prog, ct) =>
            SparkAppHost.Instance.VideoToolsService.CropAsync(input, output, rect, prog, ct));
    }

    private async void RunExtractAudio_Click(object sender, RoutedEventArgs e)
    {
        var input = AudioInputBox.Text;
        var fmtTag = (ExtractFormatCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "Mp3";
        var fmt = Enum.Parse<AudioExtractFormat>(fmtTag);
        var bitrate = int.Parse(((ExtractBitrateCombo.SelectedItem as ComboBoxItem)?.Tag as string) ?? "192");
        var ext = fmt switch { AudioExtractFormat.Wav => ".wav", AudioExtractFormat.Aac => ".m4a", AudioExtractFormat.Flac => ".flac", _ => ".mp3" };
        var output = DeriveOutputPath(input, "_audio", ext);
        await ExecuteToolAsync("Extracting audio...", (prog, ct) =>
            SparkAppHost.Instance.VideoToolsService.ExtractAudioAsync(input, output, fmt, bitrate, prog, ct));
    }

    private async void RunConvert_Click(object sender, RoutedEventArgs e)
    {
        var input = ConvertInputBox.Text;
        var fmtTag = (ConvertFormatCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "Mp4";
        var codecTag = (ConvertCodecCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "H264";
        var fmt = Enum.Parse<VideoContainerFormat>(fmtTag);
        var codec = Enum.Parse<VideoCodec>(codecTag);
        var output = DeriveOutputPath(input, "_converted", "." + fmtTag.ToLowerInvariant());
        await ExecuteToolAsync($"Converting to {fmtTag} ({codecTag})...", (prog, ct) =>
            SparkAppHost.Instance.VideoToolsService.ConvertFormatAsync(input, output, fmt, codec, prog, ct));
    }

    private async void RunCompress_Click(object sender, RoutedEventArgs e)
    {
        var input = CompressInputBox.Text;
        var crf = (int)CrfSlider.Value;
        var scaleVal = int.Parse(((CompressScaleCombo.SelectedItem as ComboBoxItem)?.Tag as string) ?? "0");
        var output = DeriveOutputPath(input, "_compressed", ".mp4");
        await ExecuteToolAsync("Compressing video...", (prog, ct) =>
            SparkAppHost.Instance.VideoToolsService.CompressVideoAsync(input, output, crf, scaleVal > 0 ? scaleVal : null, prog, ct));
    }

    private async void RunMerge_Click(object sender, RoutedEventArgs e)
    {
        if (_mergeFiles.Count < 2)
        {
            ToolStatusText.Text = "Please add at least 2 recordings to merge.";
            return;
        }
        var outDir = SparkAppHost.Instance.SettingsService.Current.OutputDirectory;
        Directory.CreateDirectory(outDir);
        var output = Path.Combine(outDir, $"SparkMerged_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.mp4");
        await ExecuteToolAsync($"Merging {_mergeFiles.Count} clips...", (prog, ct) =>
            SparkAppHost.Instance.VideoToolsService.MergeVideosAsync(_mergeFiles.ToList(), output, prog, ct));
    }

    private async Task ExecuteToolAsync(string label, Func<IProgress<double>, CancellationToken, Task<string>> action)
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        CancelToolBtn.IsEnabled = true;
        OpenOutputBtn.IsEnabled = false;
        ToolProgressBar.Value = 0;
        ToolStatusText.Text = label;

        var progress = new Progress<double>(pct =>
        {
            ToolProgressBar.Value = pct;
            ToolStatusText.Text = $"{label} ({pct:0}%)";
        });

        try
        {
            var resultPath = await action(progress, _cts.Token);
            _lastOutputPath = resultPath;
            ToolProgressBar.Value = 100;
            ToolStatusText.Text = $"Completed: {Path.GetFileName(resultPath)}";
            OpenOutputBtn.IsEnabled = true;
            SparkAppHost.Instance.Notify("Video Tool Finished", $"Saved {Path.GetFileName(resultPath)}");
        }
        catch (OperationCanceledException)
        {
            ToolStatusText.Text = "Operation canceled.";
            ToolProgressBar.Value = 0;
        }
        catch (Exception ex)
        {
            ToolStatusText.Text = $"Error: {ex.Message}";
        }
        finally
        {
            CancelToolBtn.IsEnabled = false;
        }
    }

    private void CancelToolBtn_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private void OpenOutputBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_lastOutputPath))
            WindowInterop.RevealInExplorer(_lastOutputPath);
    }

    private static string DeriveOutputPath(string inputPath, string suffix, string ext)
    {
        if (string.IsNullOrWhiteSpace(inputPath)) return string.Empty;
        var dir = Path.GetDirectoryName(inputPath) ?? SparkAppHost.Instance.SettingsService.Current.OutputDirectory;
        var stem = Path.GetFileNameWithoutExtension(inputPath);
        return Path.Combine(dir, $"{stem}{suffix}{ext}");
    }
}
