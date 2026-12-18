using Microsoft.UI.Xaml;
using SparkRecorder.App.Services;

namespace SparkRecorder.App;

public partial class App : Application
{
    private MainWindow? _mainWindow;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        SparkAppHost.Instance.Logger.Error("UnhandledUI", e.Message, e.Exception);
        e.Handled = true;
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        await SparkAppHost.Instance.InitializeAsync();
        _mainWindow = new MainWindow();
        SparkAppHost.Instance.MainWindow = _mainWindow;
        SparkAppHost.Instance.ApplyThemeAndAccent(SparkAppHost.Instance.SettingsService.Current);

        var cmdArgs = Environment.GetCommandLineArgs();
        var startMinimized = cmdArgs.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

        if (!startMinimized)
        {
            _mainWindow.Activate();
        }
        else
        {
            _mainWindow.Activate();
            WindowInterop.HideWindow(_mainWindow);
        }

        if (cmdArgs.Any(a => a.Equals("--show-overlay", StringComparison.OrdinalIgnoreCase)))
        {
            _mainWindow.ShowFloatingControls();
        }
        if (cmdArgs.Any(a => a.Equals("--show-annotate", StringComparison.OrdinalIgnoreCase)))
        {
            _mainWindow.ToggleAnnotationOverlay();
        }

        if (SparkAppHost.Instance.SettingsService.Current.StartRecordingOnLaunch)
        {
            _ = _mainWindow.StartRecordingFromUiAsync();
        }
    }
}
