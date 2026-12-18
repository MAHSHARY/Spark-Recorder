using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;
using SparkRecorder.App.Services;
using SparkRecorder.Core.Models;

namespace SparkRecorder.App.Pages;

public sealed partial class AudioRecordingPage : Page
{
    private bool _loading;
    private IReadOnlyList<AudioDeviceInfo> _renderDevices = [];
    private IReadOnlyList<AudioDeviceInfo> _captureDevices = [];

    public AudioRecordingPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Enabled;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        SparkAppHost.Instance.AudioService.LevelsUpdated += OnLevelsUpdated;
        SparkAppHost.Instance.Orchestrator.StateChanged += OnOrchestratorStateChanged;
        await LoadAudioDevicesAndStateAsync();
        UpdateAudioRecordButton();
        if (LiveMeterToggle.IsOn)
            await StartMeterPreviewAsync();
    }

    protected override async void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        SparkAppHost.Instance.AudioService.LevelsUpdated -= OnLevelsUpdated;
        SparkAppHost.Instance.Orchestrator.StateChanged -= OnOrchestratorStateChanged;
        await SparkAppHost.Instance.AudioService.StopMonitoringPreviewAsync();
    }

    private void OnOrchestratorStateChanged(object? sender, RecordingState state) =>
        DispatcherQueue.TryEnqueue(UpdateAudioRecordButton);

    private void UpdateAudioRecordButton()
    {
        var active = SparkAppHost.Instance.Orchestrator.State is RecordingState.Recording or RecordingState.Paused;
        AudioRecordBtn.Content = active ? "Stop Audio Recording" : "Record Audio Only";
    }

    private async Task LoadAudioDevicesAndStateAsync()
    {
        _loading = true;
        var host = SparkAppHost.Instance;
        var cfg = host.ActiveConfig;

        var (renders, captures) = await Task.Run(() => (
            host.AudioService.GetRenderDevices(),
            host.AudioService.GetCaptureDevices()));

        _renderDevices = renders;
        _captureDevices = captures;

        SystemDeviceCombo.ItemsSource = _renderDevices.Count > 0
            ? _renderDevices.Select(d => d.DisplayLabel).ToList()
            : new List<string> { "No render device detected" };
        OutputDeviceCombo.ItemsSource = SystemDeviceCombo.ItemsSource;

        MicDeviceCombo.ItemsSource = _captureDevices.Count > 0
            ? _captureDevices.Select(d => d.DisplayLabel).ToList()
            : new List<string> { "No microphone detected" };

        SystemDeviceCombo.SelectedIndex = FindDeviceIndex(_renderDevices, cfg.SystemAudioDeviceId);
        OutputDeviceCombo.SelectedIndex = FindDeviceIndex(_renderDevices, cfg.OutputMonitorDeviceId);
        MicDeviceCombo.SelectedIndex = FindDeviceIndex(_captureDevices, cfg.MicrophoneDeviceId);

        SelectByTag(AudioModeCombo, cfg.AudioMode.ToString());
        SelectByTag(AudioQualityCombo, cfg.AudioBitrateKbps.ToString());

        MicVolumeSlider.Value = Math.Round(cfg.MicrophoneVolume * 100);
        MicVolumeLabel.Text = $"Microphone Input Volume: {(int)MicVolumeSlider.Value}%";
        SeparateTracksToggle.IsOn = cfg.SeparateAudioTracks;
        MicMonitorToggle.IsOn = cfg.EnableMicrophoneMonitoring;
        MuteSystemBtn.IsChecked = host.AudioService.IsSystemMuted;
        MuteSystemBtn.Content = host.AudioService.IsSystemMuted ? "Unmute System" : "Mute System";
        MuteMicBtn.IsChecked = host.AudioService.IsMicrophoneMuted;
        MuteMicBtn.Content = host.AudioService.IsMicrophoneMuted ? "Unmute Mic" : "Mute Mic";

        _loading = false;
    }

    private void OnLevelsUpdated(object? sender, AudioLevelSample sample)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            SystemMeterBar.Value = Math.Clamp(sample.SystemPeak * 100.0, 0, 100);
            MicMeterBar.Value = Math.Clamp(sample.MicrophonePeak * 100.0, 0, 100);
        });
    }

    private async Task StartMeterPreviewAsync()
    {
        var cfg = SparkAppHost.Instance.ActiveConfig;
        await SparkAppHost.Instance.AudioService.StartMonitoringPreviewAsync(
            cfg.SystemAudioDeviceId,
            cfg.MicrophoneDeviceId,
            cfg.OutputMonitorDeviceId,
            cfg.EnableMicrophoneMonitoring);
    }

    private async void AudioControl_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var cfg = SparkAppHost.Instance.ActiveConfig;

        if ((AudioModeCombo.SelectedItem as ComboBoxItem)?.Tag is string m && Enum.TryParse<AudioCaptureMode>(m, out var mode))
            cfg.AudioMode = mode;

        if ((AudioQualityCombo.SelectedItem as ComboBoxItem)?.Tag is string b && int.TryParse(b, out var kbps))
            cfg.AudioBitrateKbps = kbps;

        if (SystemDeviceCombo.SelectedIndex >= 0 && SystemDeviceCombo.SelectedIndex < _renderDevices.Count)
            cfg.SystemAudioDeviceId = _renderDevices[SystemDeviceCombo.SelectedIndex].Id;

        if (OutputDeviceCombo.SelectedIndex >= 0 && OutputDeviceCombo.SelectedIndex < _renderDevices.Count)
            cfg.OutputMonitorDeviceId = _renderDevices[OutputDeviceCombo.SelectedIndex].Id;

        if (MicDeviceCombo.SelectedIndex >= 0 && MicDeviceCombo.SelectedIndex < _captureDevices.Count)
            cfg.MicrophoneDeviceId = _captureDevices[MicDeviceCombo.SelectedIndex].Id;

        if (LiveMeterToggle.IsOn)
            await StartMeterPreviewAsync();
    }

    private void MicVolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loading) return;
        var vol = (float)(e.NewValue / 100.0);
        SparkAppHost.Instance.ActiveConfig.MicrophoneVolume = vol;
        SparkAppHost.Instance.AudioService.MicrophoneVolume = vol;
        MicVolumeLabel.Text = $"Microphone Input Volume: {(int)e.NewValue}%";
    }

    private async void AudioToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SparkAppHost.Instance.ActiveConfig.SeparateAudioTracks = SeparateTracksToggle.IsOn;
        SparkAppHost.Instance.ActiveConfig.EnableMicrophoneMonitoring = MicMonitorToggle.IsOn;
        SparkAppHost.Instance.AudioService.IsMonitoringEnabled = MicMonitorToggle.IsOn;
        if (LiveMeterToggle.IsOn)
            await StartMeterPreviewAsync();
    }

    private async void LiveMeterToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (LiveMeterToggle.IsOn) await StartMeterPreviewAsync();
        else await SparkAppHost.Instance.AudioService.StopMonitoringPreviewAsync();
    }

    private void MuteSystemBtn_Click(object sender, RoutedEventArgs e)
    {
        SparkAppHost.Instance.AudioService.IsSystemMuted = MuteSystemBtn.IsChecked == true;
        MuteSystemBtn.Content = SparkAppHost.Instance.AudioService.IsSystemMuted ? "Unmute System" : "Mute System";
    }

    private void MuteMicBtn_Click(object sender, RoutedEventArgs e)
    {
        SparkAppHost.Instance.AudioService.IsMicrophoneMuted = MuteMicBtn.IsChecked == true;
        MuteMicBtn.Content = SparkAppHost.Instance.AudioService.IsMicrophoneMuted ? "Unmute Mic" : "Mute Mic";
    }

    private async void RefreshDevices_Click(object sender, RoutedEventArgs e) => await LoadAudioDevicesAndStateAsync();

    private async void AudioRecordBtn_Click(object sender, RoutedEventArgs e)
    {
        var host = SparkAppHost.Instance;
        if (host.Orchestrator.State is RecordingState.Recording or RecordingState.Paused)
        {
            if (host.MainWindow is { } mwStop) await mwStop.StopRecordingFromUiAsync();
            AudioRecordBtn.Content = "Record Audio Only";
            return;
        }

        var audioCfg = new RecordingConfiguration
        {
            AudioOnly = true,
            AudioMode = host.ActiveConfig.AudioMode == AudioCaptureMode.None
                ? AudioCaptureMode.SystemAndMicrophone
                : host.ActiveConfig.AudioMode,
            SystemAudioDeviceId = host.ActiveConfig.SystemAudioDeviceId,
            MicrophoneDeviceId = host.ActiveConfig.MicrophoneDeviceId,
            OutputMonitorDeviceId = host.ActiveConfig.OutputMonitorDeviceId,
            MicrophoneVolume = host.ActiveConfig.MicrophoneVolume,
            AudioBitrateKbps = host.ActiveConfig.AudioBitrateKbps,
            SeparateAudioTracks = host.ActiveConfig.SeparateAudioTracks,
            EnableMicrophoneMonitoring = host.ActiveConfig.EnableMicrophoneMonitoring,
            OutputDirectory = host.SettingsService.Current.OutputDirectory,
            FileNameTemplate = "SparkAudio_{yyyy-MM-dd}_{HH-mm-ss}"
        };

        if (host.MainWindow is { } mw)
        {
            await mw.StartRecordingFromUiAsync(audioCfg);
            AudioRecordBtn.Content = "Stop Audio Recording";
        }
    }

    private static int FindDeviceIndex(IReadOnlyList<AudioDeviceInfo> list, string? id)
    {
        if (list.Count == 0) return 0;
        if (!string.IsNullOrWhiteSpace(id))
        {
            for (var i = 0; i < list.Count; i++)
                if (string.Equals(list[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    return i;
        }
        return 0;
    }

    private static void SelectByTag(ComboBox cb, string tag)
    {
        for (var i = 0; i < cb.Items.Count; i++)
        {
            if (cb.Items[i] is ComboBoxItem item && string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                cb.SelectedIndex = i;
                return;
            }
        }
        if (cb.Items.Count > 0) cb.SelectedIndex = 0;
    }
}
