using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using SparkRecorder.App.Services;
using SparkRecorder.Core.Models;
using SparkRecorder.Core.Services;

namespace SparkRecorder.App.Pages;

public sealed partial class RecordingHistoryPage : Page
{
    public sealed class RecordingItemVm
    {
        public string Id { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string FilePath { get; init; } = string.Empty;
        public string? ThumbnailUri { get; init; }
        public string DurationText { get; init; } = "00:00";
        public string ResolutionText { get; init; } = string.Empty;
        public string SizeText { get; init; } = string.Empty;
        public string FormatCodec { get; init; } = string.Empty;
        public string DateText { get; init; } = string.Empty;
    }

    private List<RecordingItemVm> _items = [];

    public RecordingHistoryPage()
    {
        InitializeComponent();
    }

    private void OnRecordingCompleted(object? sender, RecordingRecord record)
    {
        DispatcherQueue.TryEnqueue(() => _ = LoadRecordingsAsync());
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        SparkAppHost.Instance.Orchestrator.RecordingCompleted += OnRecordingCompleted;
        await LoadRecordingsAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        SparkAppHost.Instance.Orchestrator.RecordingCompleted -= OnRecordingCompleted;
    }

    private async Task LoadRecordingsAsync()
    {
        var sortTag = (SortCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        var sort = Enum.TryParse<RecordingSortField>(sortTag, out var parsed)
            ? parsed
            : RecordingSortField.DateDescending;

        var records = await SparkAppHost.Instance.Repository.QueryAsync(SearchBox.Text, sort);
        _items = records.Select(r => new RecordingItemVm
        {
            Id = r.Id,
            Name = r.Name,
            FilePath = r.FilePath,
            ThumbnailUri = !string.IsNullOrWhiteSpace(r.ThumbnailPath) && File.Exists(r.ThumbnailPath)
                ? new Uri(r.ThumbnailPath).AbsoluteUri
                : null,
            DurationText = SparkFormatters.FormatDuration(r.Duration),
            ResolutionText = r.ResolutionText,
            SizeText = SparkFormatters.FormatFileSize(r.FileSizeBytes),
            FormatCodec = $"{r.Format} • {r.Codec}",
            DateText = r.CreatedAtUtc.ToLocalTime().ToString("MMM dd, yyyy  HH:mm")
        }).ToList();

        RecordingsList.ItemsSource = _items;
        EmptyStateText.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LibrarySummaryText.Text = $"{_items.Count} recording(s) • Double-click any clip to play.";
    }

    private async void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => await LoadRecordingsAsync();

    private async void SortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) await LoadRecordingsAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadRecordingsAsync();

    private void OpenOutputFolder_Click(object sender, RoutedEventArgs e) =>
        WindowInterop.RevealInExplorer(SparkAppHost.Instance.SettingsService.Current.OutputDirectory);

    private void RecordingsList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (RecordingsList.SelectedItem is RecordingItemVm vm)
            WindowInterop.OpenFileWithDefaultApp(vm.FilePath);
    }

    private void PlayBtn_Click(object sender, RoutedEventArgs e)
    {
        if (FindItem(sender) is { } vm)
            WindowInterop.OpenFileWithDefaultApp(vm.FilePath);
    }

    private void FolderBtn_Click(object sender, RoutedEventArgs e)
    {
        if (FindItem(sender) is { } vm)
            WindowInterop.RevealInExplorer(vm.FilePath);
    }

    private async void RenameBtn_Click(object sender, RoutedEventArgs e)
    {
        if (FindItem(sender) is not { } vm) return;

        var input = new TextBox { Text = vm.Name, PlaceholderText = "Enter new recording name" };
        var dialog = new ContentDialog
        {
            Title = "Rename Recording",
            Content = input,
            PrimaryButtonText = "Rename",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(input.Text))
        {
            await SparkAppHost.Instance.Repository.RenameAsync(vm.Id, input.Text, renameFileOnDisk: true);
            await LoadRecordingsAsync();
        }
    }

    private async void DeleteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (FindItem(sender) is not { } vm) return;

        var dialog = new ContentDialog
        {
            Title = "Delete Recording?",
            Content = $"Permanently delete '{vm.Name}' from your library and disk?",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            XamlRoot = XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await SparkAppHost.Instance.Repository.DeleteAsync(vm.Id, deleteFileOnDisk: true);
            await LoadRecordingsAsync();
        }
    }

    private RecordingItemVm? FindItem(object sender) =>
        sender is Button b && b.Tag is string id ? _items.FirstOrDefault(x => x.Id == id) : null;
}
