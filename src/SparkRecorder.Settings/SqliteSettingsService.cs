using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using SparkRecorder.Core.Interfaces;
using SparkRecorder.Core.Models;
using SparkRecorder.Core.Services;

namespace SparkRecorder.Settings;

public sealed class SqliteSettingsService : ISettingsService
{
    private const string StartupRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "SparkRecorder";
    private const string SettingsKey = "app_settings_v1";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly ILoggerService _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public string DatabasePath { get; }
    public AppSettings Current { get; private set; } = new();
    public event EventHandler<AppSettings>? SettingsChanged;

    public SqliteSettingsService(ILoggerService logger, string? databasePath = null)
    {
        _logger = logger;
        DatabasePath = string.IsNullOrWhiteSpace(databasePath)
            ? Path.Combine(SparkFormatters.GetAppDataDirectory(), "spark_recorder.db")
            : databasePath;
    }

    public async Task<AppSettings> LoadAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            EnsureDatabaseDirectory();
            await using var conn = CreateConnection();
            await conn.OpenAsync(ct);
            await EnsureSchemaAsync(conn, ct);

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value_json FROM app_settings WHERE key = $key;";
            cmd.Parameters.AddWithValue("$key", SettingsKey);
            var raw = await cmd.ExecuteScalarAsync(ct) as string;

            if (!string.IsNullOrWhiteSpace(raw))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(raw, JsonOptions);
                if (loaded is not null)
                {
                    NormalizeSettings(loaded);
                    Current = loaded;
                    _logger.Info("Settings", $"Loaded settings from {DatabasePath}");
                    return Current;
                }
            }

            Current = new AppSettings();
            NormalizeSettings(Current);
            await SaveInternalAsync(conn, Current, ct);
            _logger.Info("Settings", "Initialized default Spark Recorder settings.");
            return Current;
        }
        catch (Exception ex)
        {
            _logger.Error("Settings", "Failed to load settings; using defaults.", ex);
            Current = new AppSettings();
            NormalizeSettings(Current);
            return Current;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await _lock.WaitAsync(ct);
        try
        {
            NormalizeSettings(settings);
            EnsureDatabaseDirectory();
            await using var conn = CreateConnection();
            await conn.OpenAsync(ct);
            await EnsureSchemaAsync(conn, ct);
            await SaveInternalAsync(conn, settings, ct);
            Current = settings;
            _logger.Info("Settings", "Saved application settings to SQLite.");
        }
        finally
        {
            _lock.Release();
        }

        SettingsChanged?.Invoke(this, Current);
    }

    public void ApplyStartupRegistration(bool enabled, string executablePath)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupRegistryPath, writable: true);
            if (key is null)
            {
                _logger.Warn("Settings", "Could not open Windows Run registry key.");
                return;
            }

            if (enabled)
            {
                if (!string.IsNullOrWhiteSpace(executablePath))
                {
                    key.SetValue(StartupValueName, $"\"{executablePath}\" --minimized");
                    _logger.Info("Settings", $"Enabled Launch at Windows Startup: {executablePath}");
                }
            }
            else
            {
                key.DeleteValue(StartupValueName, throwOnMissingValue: false);
                _logger.Info("Settings", "Disabled Launch at Windows Startup.");
            }
        }
        catch (Exception ex)
        {
            _logger.Error("Settings", "Failed to update Windows startup registration.", ex);
        }
    }

    private static void NormalizeSettings(AppSettings s)
    {
        if (string.IsNullOrWhiteSpace(s.OutputDirectory))
            s.OutputDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Spark Recorder");

        if (string.IsNullOrWhiteSpace(s.ScreenshotDirectory))
            s.ScreenshotDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Spark Recorder");

        if (string.IsNullOrWhiteSpace(s.FileNameTemplate))
            s.FileNameTemplate = "Spark_{yyyy-MM-dd}_{HH-mm-ss}";

        s.DefaultFps = Math.Clamp(s.DefaultFps, 15, 120);
        s.CustomBitrateKbps = Math.Clamp(s.CustomBitrateKbps, 500, 100000);
        s.MicrophoneVolume = Math.Clamp(s.MicrophoneVolume, 0f, 2.0f);
        s.AudioQualityBitrateKbps = Math.Clamp(s.AudioQualityBitrateKbps, 64, 512);
        s.Webcam ??= new WebcamOverlaySettings();
        s.StartStopHotkey ??= new HotkeyBinding { ActionName = "StartStop", VirtualKey = 0x78, Modifiers = 0, DisplayText = "F9" };
        s.PauseResumeHotkey ??= new HotkeyBinding { ActionName = "PauseResume", VirtualKey = 0x79, Modifiers = 0, DisplayText = "F10" };
        s.ScreenshotHotkey ??= new HotkeyBinding { ActionName = "Screenshot", VirtualKey = 0x7A, Modifiers = 0, DisplayText = "F11" };

        if (string.IsNullOrWhiteSpace(s.UpdateManifestUrl) ||
            s.UpdateManifestUrl.Contains("sparkrecorder.app/releases/latest.json", StringComparison.OrdinalIgnoreCase))
        {
            s.UpdateManifestUrl = "https://api.github.com/repos/MAHSHARY/Spark-Recorder/releases/latest";
        }
    }

    private void EnsureDatabaseDirectory()
    {
        var dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
    }

    private SqliteConnection CreateConnection() =>
        new($"Data Source={DatabasePath};Mode=ReadWriteCreate;Cache=Shared");

    private static async Task EnsureSchemaAsync(SqliteConnection conn, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS app_settings (
                key TEXT PRIMARY KEY,
                value_json TEXT NOT NULL,
                updated_at_utc TEXT NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task SaveInternalAsync(SqliteConnection conn, AppSettings settings, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO app_settings (key, value_json, updated_at_utc)
            VALUES ($key, $json, $updated)
            ON CONFLICT(key) DO UPDATE SET
                value_json = excluded.value_json,
                updated_at_utc = excluded.updated_at_utc;
            """;
        cmd.Parameters.AddWithValue("$key", SettingsKey);
        cmd.Parameters.AddWithValue("$json", json);
        cmd.Parameters.AddWithValue("$updated", DateTime.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
