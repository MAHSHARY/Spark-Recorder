using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using SparkRecorder.App.Services;
using SparkRecorder.Core.Models;
using SparkRecorder.Core.Services;
using Windows.System;
using Windows.UI.Core;

namespace SparkRecorder.App.Pages;

public sealed partial class SettingsPage : Page
{
    private IReadOnlyList<AudioDeviceInfo> _mics = [];
    private IReadOnlyList<AudioDeviceInfo> _renders = [];
    private HotkeyBinding _startStop = new();
    private HotkeyBinding _pauseResume = new();
    private HotkeyBinding _screenshot = new();
    private string _selectedAccentHex = "#2563EB";

    public SettingsPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Enabled;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await LoadSettingsIntoUiAsync();
    }

    private async Task LoadSettingsIntoUiAsync()
    {
        var host = SparkAppHost.Instance;
        var s = host.SettingsService.Current;

        LaunchStartupToggle.IsOn = s.LaunchAtStartup;
        MinimizeTrayToggle.IsOn = s.MinimizeToSystemTray;
        StartOnLaunchToggle.IsOn = s.StartRecordingOnLaunch;
        NotificationsToggle.IsOn = s.ShowNotifications;

        SelectByTag(DefResCombo, s.DefaultResolution.ToString());
        SelectByTag(DefFpsCombo, s.DefaultFps.ToString());
        SelectByTag(DefFmtCombo, s.DefaultFormat.ToString());
        SelectByTag(DefQualityCombo, s.DefaultQuality.ToString());
        OutputDirBox.Text = s.OutputDirectory;
        FileNameTemplateBox.Text = s.FileNameTemplate;
        UpdateTemplatePreview();

        var (mics, renders) = await Task.Run(() => (
            host.AudioService.GetCaptureDevices(),
            host.AudioService.GetRenderDevices()));
        _mics = mics;
        _renders = renders;
        DefMicCombo.ItemsSource = _mics.Count > 0 ? _mics.Select(d => d.DisplayLabel).ToList() : new List<string> { "Default Microphone" };
        DefSysAudioCombo.ItemsSource = _renders.Count > 0 ? _renders.Select(d => d.DisplayLabel).ToList() : new List<string> { "Default System Audio" };
        DefMicCombo.SelectedIndex = FindIndex(_mics, s.DefaultMicrophoneId);
        DefSysAudioCombo.SelectedIndex = FindIndex(_renders, s.DefaultSystemAudioId);
        SelectByTag(DefAudioQualityCombo, s.AudioQualityBitrateKbps.ToString());

        SelectByTag(ThemeCombo, s.Theme.ToString());
        _selectedAccentHex = s.AccentColorHex;
        AccentHexText.Text = _selectedAccentHex;

        _startStop = CloneHotkey(s.StartStopHotkey);
        _pauseResume = CloneHotkey(s.PauseResumeHotkey);
        _screenshot = CloneHotkey(s.ScreenshotHotkey);
        RefreshHotkeyTexts();
        UpdateUrlBox.Text = s.UpdateManifestUrl;
    }

    private void FileNameTemplateBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateTemplatePreview();

    private void UpdateTemplatePreview()
    {
        var sample = SparkFormatters.ExpandFileNameTemplate(FileNameTemplateBox.Text, RecordingMode.FullScreen);
        TemplatePreviewText.Text = sample + ".mp4";
    }

    private async void BrowseOutputDir_Click(object sender, RoutedEventArgs e)
    {
        if (SparkAppHost.Instance.MainWindow is not { } mw) return;
        var folder = await WindowInterop.PickFolderAsync(mw);
        if (!string.IsNullOrWhiteSpace(folder))
            OutputDirBox.Text = folder;
    }

    private void AccentSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string hex)
        {
            _selectedAccentHex = hex;
            AccentHexText.Text = hex;
        }
    }

    private void HotkeyBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not TextBox tb || tb.Tag is not string action) return;
        if (e.Key is VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl
            or VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift
            or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu
            or VirtualKey.LeftWindows or VirtualKey.RightWindows)
        {
            return;
        }

        e.Handled = true;
        uint mods = 0;
        if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down)) mods |= 2;
        if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(CoreVirtualKeyStates.Down)) mods |= 1;
        if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down)) mods |= 4;

        var vk = (uint)e.Key;
        var display = WindowInterop.FormatHotkey(mods, vk);
        var updated = new HotkeyBinding { ActionName = action, VirtualKey = vk, Modifiers = mods, DisplayText = display };

        switch (action)
        {
            case "StartStop": _startStop = updated; break;
            case "PauseResume": _pauseResume = updated; break;
            case "Screenshot": _screenshot = updated; break;
        }
        RefreshHotkeyTexts();
    }

    private void ResetHotkeys_Click(object sender, RoutedEventArgs e)
    {
        _startStop = new HotkeyBinding { ActionName = "StartStop", VirtualKey = 0x78, Modifiers = 0, DisplayText = "F9" };
        _pauseResume = new HotkeyBinding { ActionName = "PauseResume", VirtualKey = 0x79, Modifiers = 0, DisplayText = "F10" };
        _screenshot = new HotkeyBinding { ActionName = "Screenshot", VirtualKey = 0x7A, Modifiers = 0, DisplayText = "F11" };
        RefreshHotkeyTexts();
    }

    private void RefreshHotkeyTexts()
    {
        HotkeyStartStopBox.Text = _startStop.DisplayText;
        HotkeyPauseBox.Text = _pauseResume.DisplayText;
        HotkeyShotBox.Text = _screenshot.DisplayText;
    }

    private async void SaveAllBtn_Click(object sender, RoutedEventArgs e)
    {
        var host = SparkAppHost.Instance;
        var s = host.SettingsService.Current;

        s.LaunchAtStartup = LaunchStartupToggle.IsOn;
        s.MinimizeToSystemTray = MinimizeTrayToggle.IsOn;
        s.StartRecordingOnLaunch = StartOnLaunchToggle.IsOn;
        s.ShowNotifications = NotificationsToggle.IsOn;

        if (GetTag(DefResCombo) is string res && Enum.TryParse<VideoResolutionPreset>(res, out var r)) s.DefaultResolution = r;
        if (GetTag(DefFpsCombo) is string fps && int.TryParse(fps, out var f)) s.DefaultFps = f;
        if (GetTag(DefFmtCombo) is string fmt && Enum.TryParse<VideoContainerFormat>(fmt, out var c)) s.DefaultFormat = c;
        if (GetTag(DefQualityCombo) is string q && Enum.TryParse<QualityPreset>(q, out var qp)) s.DefaultQuality = qp;

        s.OutputDirectory = OutputDirBox.Text.Trim();
        s.FileNameTemplate = FileNameTemplateBox.Text.Trim();

        if (DefMicCombo.SelectedIndex >= 0 && DefMicCombo.SelectedIndex < _mics.Count)
            s.DefaultMicrophoneId = _mics[DefMicCombo.SelectedIndex].Id;
        if (DefSysAudioCombo.SelectedIndex >= 0 && DefSysAudioCombo.SelectedIndex < _renders.Count)
            s.DefaultSystemAudioId = _renders[DefSysAudioCombo.SelectedIndex].Id;
        if (GetTag(DefAudioQualityCombo) is string aq && int.TryParse(aq, out var aqb))
            s.AudioQualityBitrateKbps = aqb;

        if (GetTag(ThemeCombo) is string th && Enum.TryParse<AppThemeMode>(th, out var tm))
            s.Theme = tm;
        s.AccentColorHex = _selectedAccentHex;

        s.StartStopHotkey = _startStop;
        s.PauseResumeHotkey = _pauseResume;
        s.ScreenshotHotkey = _screenshot;
        s.UpdateManifestUrl = UpdateUrlBox.Text.Trim();

        await host.SettingsService.SaveAsync(s);
        host.SyncConfigFromSettings(s);
        host.ApplyThemeAndAccent(s);
        host.HotkeyService.ApplyBindings(s);

        var exePath = Environment.ProcessPath ?? string.Empty;
        host.SettingsService.ApplyStartupRegistration(s.LaunchAtStartup, exePath);

        host.MainWindow?.ShowToast("Settings Saved", "Spark Recorder preferences and global hotkeys have been updated.");
    }

    private static HotkeyBinding CloneHotkey(HotkeyBinding b) => new()
    {
        ActionName = b.ActionName,
        VirtualKey = b.VirtualKey,
        Modifiers = b.Modifiers,
        DisplayText = b.DisplayText
    };

    private static string? GetTag(ComboBox cb) => (cb.SelectedItem as ComboBoxItem)?.Tag as string;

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

    private static int FindIndex(IReadOnlyList<AudioDeviceInfo> list, string? id)
    {
        if (list.Count == 0 || string.IsNullOrWhiteSpace(id)) return 0;
        for (var i = 0; i < list.Count; i++)
            if (string.Equals(list[i].Id, id, StringComparison.OrdinalIgnoreCase))
                return i;
        return 0;
    }
}
