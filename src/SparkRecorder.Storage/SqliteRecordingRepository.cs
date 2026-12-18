using Microsoft.Data.Sqlite;
using SparkRecorder.Core.Interfaces;
using SparkRecorder.Core.Models;
using SparkRecorder.Core.Services;

namespace SparkRecorder.Storage;

public sealed class SqliteRecordingRepository : IRecordingRepository
{
    private readonly ILoggerService _logger;
    private readonly string _databasePath;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private bool _initialized;

    public SqliteRecordingRepository(ILoggerService logger, string? databasePath = null)
    {
        _logger = logger;
        _databasePath = string.IsNullOrWhiteSpace(databasePath)
            ? Path.Combine(SparkFormatters.GetAppDataDirectory(), "spark_recorder.db")
            : databasePath;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_initialized) return;
        await _lock.WaitAsync(ct);
        try
        {
            if (_initialized) return;
            var dir = Path.GetDirectoryName(_databasePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);

            await using var conn = CreateConnection();
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode = WAL;
                CREATE TABLE IF NOT EXISTS recordings (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    file_path TEXT NOT NULL,
                    thumbnail_path TEXT NOT NULL DEFAULT '',
                    duration_ms INTEGER NOT NULL DEFAULT 0,
                    width INTEGER NOT NULL DEFAULT 0,
                    height INTEGER NOT NULL DEFAULT 0,
                    fps INTEGER NOT NULL DEFAULT 0,
                    file_size_bytes INTEGER NOT NULL DEFAULT 0,
                    format TEXT NOT NULL DEFAULT 'MP4',
                    codec TEXT NOT NULL DEFAULT 'H.264',
                    mode TEXT NOT NULL DEFAULT 'FullScreen',
                    created_at_utc TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_recordings_created ON recordings(created_at_utc DESC);
                CREATE INDEX IF NOT EXISTS idx_recordings_name ON recordings(name);
                """;
            await cmd.ExecuteNonQueryAsync(ct);
            _initialized = true;
            _logger.Info("Storage", $"Initialized recordings SQLite store at {_databasePath}");
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task AddAsync(RecordingRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        await InitializeAsync(ct);
        await _lock.WaitAsync(ct);
        try
        {
            await using var conn = CreateConnection();
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT OR REPLACE INTO recordings
                (id, name, file_path, thumbnail_path, duration_ms, width, height, fps, file_size_bytes, format, codec, mode, created_at_utc)
                VALUES
                ($id, $name, $filePath, $thumbPath, $durationMs, $width, $height, $fps, $size, $format, $codec, $mode, $createdAt);
                """;
            cmd.Parameters.AddWithValue("$id", record.Id);
            cmd.Parameters.AddWithValue("$name", record.Name);
            cmd.Parameters.AddWithValue("$filePath", record.FilePath);
            cmd.Parameters.AddWithValue("$thumbPath", record.ThumbnailPath ?? string.Empty);
            cmd.Parameters.AddWithValue("$durationMs", record.DurationMs);
            cmd.Parameters.AddWithValue("$width", record.Width);
            cmd.Parameters.AddWithValue("$height", record.Height);
            cmd.Parameters.AddWithValue("$fps", record.Fps);
            cmd.Parameters.AddWithValue("$size", record.FileSizeBytes);
            cmd.Parameters.AddWithValue("$format", record.Format);
            cmd.Parameters.AddWithValue("$codec", record.Codec);
            cmd.Parameters.AddWithValue("$mode", record.Mode);
            cmd.Parameters.AddWithValue("$createdAt", record.CreatedAtUtc.ToString("O"));
            await cmd.ExecuteNonQueryAsync(ct);
            _logger.Info("Storage", $"Saved recording '{record.Name}' ({record.Id})");
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<IReadOnlyList<RecordingRecord>> QueryAsync(
        string? searchQuery = null,
        RecordingSortField sort = RecordingSortField.DateDescending,
        CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        await _lock.WaitAsync(ct);
        try
        {
            var results = new List<RecordingRecord>();
            await using var conn = CreateConnection();
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();

            var orderBy = sort switch
            {
                RecordingSortField.DateAscending => "created_at_utc ASC",
                RecordingSortField.NameAscending => "name COLLATE NOCASE ASC",
                RecordingSortField.NameDescending => "name COLLATE NOCASE DESC",
                RecordingSortField.DurationDescending => "duration_ms DESC",
                RecordingSortField.SizeDescending => "file_size_bytes DESC",
                _ => "created_at_utc DESC"
            };

            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                cmd.CommandText = $"""
                    SELECT id, name, file_path, thumbnail_path, duration_ms, width, height, fps, file_size_bytes, format, codec, mode, created_at_utc
                    FROM recordings
                    WHERE name LIKE $q OR format LIKE $q OR codec LIKE $q OR mode LIKE $q
                    ORDER BY {orderBy};
                    """;
                cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
            }
            else
            {
                cmd.CommandText = $"""
                    SELECT id, name, file_path, thumbnail_path, duration_ms, width, height, fps, file_size_bytes, format, codec, mode, created_at_utc
                    FROM recordings
                    ORDER BY {orderBy};
                    """;
            }

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                results.Add(ReadRecord(reader));
            }
            return results;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<RecordingRecord?> GetByIdAsync(string id, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        await _lock.WaitAsync(ct);
        try
        {
            await using var conn = CreateConnection();
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, name, file_path, thumbnail_path, duration_ms, width, height, fps, file_size_bytes, format, codec, mode, created_at_utc
                FROM recordings WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            return await reader.ReadAsync(ct) ? ReadRecord(reader) : null;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> RenameAsync(string id, string newName, bool renameFileOnDisk = true, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newName)) return false;
        var cleanName = newName.Trim();
        foreach (var ch in Path.GetInvalidFileNameChars())
            cleanName = cleanName.Replace(ch, '_');

        await InitializeAsync(ct);
        await _lock.WaitAsync(ct);
        try
        {
            await using var conn = CreateConnection();
            await conn.OpenAsync(ct);

            string? oldFilePath = null;
            await using (var selectCmd = conn.CreateCommand())
            {
                selectCmd.CommandText = "SELECT file_path FROM recordings WHERE id = $id;";
                selectCmd.Parameters.AddWithValue("$id", id);
                oldFilePath = await selectCmd.ExecuteScalarAsync(ct) as string;
            }

            if (oldFilePath is null) return false;

            var updatedPath = oldFilePath;
            if (renameFileOnDisk && File.Exists(oldFilePath))
            {
                var dir = Path.GetDirectoryName(oldFilePath) ?? string.Empty;
                var ext = Path.GetExtension(oldFilePath);
                var candidate = Path.Combine(dir, cleanName + ext);
                if (!string.Equals(candidate, oldFilePath, StringComparison.OrdinalIgnoreCase) && !File.Exists(candidate))
                {
                    File.Move(oldFilePath, candidate);
                    updatedPath = candidate;
                }
            }

            await using var updateCmd = conn.CreateCommand();
            updateCmd.CommandText = "UPDATE recordings SET name = $name, file_path = $path WHERE id = $id;";
            updateCmd.Parameters.AddWithValue("$name", cleanName);
            updateCmd.Parameters.AddWithValue("$path", updatedPath);
            updateCmd.Parameters.AddWithValue("$id", id);
            var rows = await updateCmd.ExecuteNonQueryAsync(ct);
            _logger.Info("Storage", $"Renamed recording {id} -> '{cleanName}'");
            return rows > 0;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> DeleteAsync(string id, bool deleteFileOnDisk = true, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        await _lock.WaitAsync(ct);
        try
        {
            await using var conn = CreateConnection();
            await conn.OpenAsync(ct);

            string? filePath = null;
            string? thumbPath = null;
            await using (var selectCmd = conn.CreateCommand())
            {
                selectCmd.CommandText = "SELECT file_path, thumbnail_path FROM recordings WHERE id = $id;";
                selectCmd.Parameters.AddWithValue("$id", id);
                await using var reader = await selectCmd.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    filePath = reader.GetString(0);
                    thumbPath = reader.GetString(1);
                }
            }

            await using var delCmd = conn.CreateCommand();
            delCmd.CommandText = "DELETE FROM recordings WHERE id = $id;";
            delCmd.Parameters.AddWithValue("$id", id);
            var rows = await delCmd.ExecuteNonQueryAsync(ct);

            if (deleteFileOnDisk)
            {
                TryDeleteFile(filePath);
                TryDeleteFile(thumbPath);
            }

            _logger.Info("Storage", $"Deleted recording {id} (deleted files={deleteFileOnDisk})");
            return rows > 0;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<RecordingLibraryStats> GetStatsAsync(CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        await _lock.WaitAsync(ct);
        try
        {
            await using var conn = CreateConnection();
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT COUNT(*), COALESCE(SUM(duration_ms), 0), COALESCE(SUM(file_size_bytes), 0), MAX(created_at_utc)
                FROM recordings;
                """;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                DateTime? last = null;
                if (!reader.IsDBNull(3) && DateTime.TryParse(reader.GetString(3), out var dt))
                    last = dt.ToUniversalTime();

                return new RecordingLibraryStats
                {
                    TotalRecordings = reader.GetInt32(0),
                    TotalDuration = TimeSpan.FromMilliseconds(reader.GetInt64(1)),
                    TotalSizeBytes = reader.GetInt64(2),
                    LastRecordingUtc = last
                };
            }
            return new RecordingLibraryStats();
        }
        finally
        {
            _lock.Release();
        }
    }

    public StorageInfo GetStorageInfo(string outputDirectory)
    {
        var dir = string.IsNullOrWhiteSpace(outputDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Spark Recorder")
            : outputDirectory;

        try
        {
            Directory.CreateDirectory(dir);
            var root = Path.GetPathRoot(Path.GetFullPath(dir)) ?? "C:\\";
            var drive = new DriveInfo(root);

            long recordingsBytes = 0;
            foreach (var file in Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    recordingsBytes += new FileInfo(file).Length;
                }
                catch
                {
                    // Skip locked files
                }
            }

            return new StorageInfo
            {
                DriveName = drive.Name,
                DirectoryPath = dir,
                TotalBytes = drive.TotalSize,
                FreeBytes = drive.AvailableFreeSpace,
                RecordingsBytes = recordingsBytes
            };
        }
        catch (Exception ex)
        {
            _logger.Warn("Storage", $"Could not inspect storage for '{dir}': {ex.Message}");
            return new StorageInfo { DirectoryPath = dir };
        }
    }

    private SqliteConnection CreateConnection() =>
        new($"Data Source={_databasePath};Mode=ReadWriteCreate;Cache=Shared");

    private static RecordingRecord ReadRecord(SqliteDataReader reader)
    {
        DateTime createdUtc = DateTime.UtcNow;
        if (DateTime.TryParse(reader.GetString(12), out var parsed))
            createdUtc = parsed.ToUniversalTime();

        return new RecordingRecord
        {
            Id = reader.GetString(0),
            Name = reader.GetString(1),
            FilePath = reader.GetString(2),
            ThumbnailPath = reader.GetString(3),
            DurationMs = reader.GetInt64(4),
            Width = reader.GetInt32(5),
            Height = reader.GetInt32(6),
            Fps = reader.GetInt32(7),
            FileSizeBytes = reader.GetInt64(8),
            Format = reader.GetString(9),
            Codec = reader.GetString(10),
            Mode = reader.GetString(11),
            CreatedAtUtc = createdUtc
        };
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Ignore locked file deletion errors
        }
    }
}
