using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using SparkRecorder.App.Services;
using SparkRecorder.Core.Models;

namespace SparkRecorder.App.Pages;

public sealed partial class AboutPage : Page
{
    private UpdateCheckResult? _pendingUpdate;

    public AboutPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Enabled;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        VersionText.Text = $"Version {SparkAppHost.Instance.UpdateService.CurrentVersion}";
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        var host = SparkAppHost.Instance;

        if (_pendingUpdate is { IsUpdateAvailable: true } pending && !string.IsNullOrWhiteSpace(pending.DownloadUrl))
        {
            await DownloadAndInstallUpdateAsync(pending);
            return;
        }

        CheckUpdatesBtn.IsEnabled = false;
        UpdateProgressBar.Visibility = Visibility.Visible;
        UpdateProgressBar.IsIndeterminate = true;
        UpdateStatusText.Text = "Checking for updates...";

        try
        {
            var res = await host.UpdateService.CheckForUpdatesAsync(host.SettingsService.Current.UpdateManifestUrl);
            UpdateStatusText.Text = res.StatusMessage;

            if (res.IsUpdateAvailable && !string.IsNullOrWhiteSpace(res.DownloadUrl))
            {
                _pendingUpdate = res;
                UpdateBtnLabel.Text = $"Download & Install v{res.LatestVersion}";
                UpdateBtnIcon.Glyph = "\uE896";
            }
            else
            {
                _pendingUpdate = null;
                UpdateBtnLabel.Text = "Check for Updates";
                UpdateBtnIcon.Glyph = "\uE72C";
            }
        }
        finally
        {
            UpdateProgressBar.IsIndeterminate = false;
            UpdateProgressBar.Visibility = Visibility.Collapsed;
            CheckUpdatesBtn.IsEnabled = true;
        }
    }

    private async Task DownloadAndInstallUpdateAsync(UpdateCheckResult update)
    {
        var host = SparkAppHost.Instance;
        CheckUpdatesBtn.IsEnabled = false;
        UpdateProgressBar.IsIndeterminate = false;
        UpdateProgressBar.Value = 0;
        UpdateProgressBar.Visibility = Visibility.Visible;
        UpdateStatusText.Text = $"Downloading Spark Recorder v{update.LatestVersion}...";

        try
        {
            var progress = new Progress<double>(pct =>
            {
                UpdateProgressBar.Value = pct;
                UpdateStatusText.Text = $"Downloading Spark Recorder v{update.LatestVersion}... {pct:0}%";
            });

            var msiPath = await host.UpdateService.DownloadUpdateAsync(update.DownloadUrl, update.LatestVersion, progress);
            UpdateStatusText.Text = "Launching Windows Installer to update Spark Recorder...";

            if (host.UpdateService.LaunchMsiInstaller(msiPath, out var err))
            {
                await Task.Delay(350);
                host.MainWindow?.ExitApplication();
            }
            else
            {
                UpdateStatusText.Text = $"Could not start installer: {err}";
            }
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = $"Update download failed: {ex.Message}";
            _pendingUpdate = null;
            UpdateBtnLabel.Text = "Check for Updates";
            UpdateBtnIcon.Glyph = "\uE72C";
        }
        finally
        {
            CheckUpdatesBtn.IsEnabled = true;
        }
    }
}
