using System.Text.Json;
using AndroidXYD.SharedContracts;
using AndroidXYD.SharedContracts.Models;
using AndroidXYD.SharedContracts.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace AndroidXYD.ConfigurationService;

public sealed class JsonConfigurationService : IConfigurationService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ILogger<JsonConfigurationService> _logger;
    private readonly string _configFilePath;
    private readonly string _databasePath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AppSettings Current { get; private set; } = new();
    public event EventHandler<AppSettings>? SettingsChanged;

    public JsonConfigurationService(
        ILogger<JsonConfigurationService> logger,
        string? configDirectory = null,
        string? databasePath = null)
    {
        _logger = logger;
        var configDir = configDirectory ?? ProductConstants.DefaultConfigDirectory;
        _configFilePath = Path.Combine(configDir, "settings.json");
        _databasePath = databasePath ?? ProductConstants.DefaultDatabasePath;
    }

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureDirectories();
            await EnsureDatabaseSchemaAsync(cancellationToken);

            if (File.Exists(_configFilePath))
            {
                try
                {
                    await using var stream = File.OpenRead(_configFilePath);
                    var loaded = await JsonSerializer.DeserializeAsync<AppSettings>(stream, JsonOptions, cancellationToken);
                    if (loaded is not null)
                    {
                        Current = loaded;
                        _logger.LogInformation("Loaded application settings from {ConfigPath}", _configFilePath);
                        return Current;
                    }
                }
                catch (JsonException ex)
                {
                    _logger.LogWarning(ex, "Corrupt configuration file detected at {ConfigPath}; backing up and resetting to defaults.", _configFilePath);
                    TryBackupCorruptConfig();
                }
            }

            Current = new AppSettings();
            await SaveInternalAsync(Current, cancellationToken);
            return Current;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureDirectories();
            await SaveInternalAsync(settings, cancellationToken);
            Current = settings;
        }
        finally
        {
            _gate.Release();
        }

        SettingsChanged?.Invoke(this, settings);
    }

    public async Task ResetToDefaultsAsync(CancellationToken cancellationToken = default)
    {
        await SaveAsync(new AppSettings(), cancellationToken);
    }

    private async Task SaveInternalAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        var tempPath = _configFilePath + ".tmp";
        await using (var stream = File.Create(tempPath))
        {
            await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, cancellationToken);
        }
        File.Move(tempPath, _configFilePath, overwrite: true);
        _logger.LogInformation("Saved application settings to {ConfigPath}", _configFilePath);
    }

    private void TryBackupCorruptConfig()
    {
        try
        {
            var backupPath = _configFilePath + ".corrupt";
            File.Copy(_configFilePath, backupPath, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to back up corrupt configuration file at {ConfigPath}.", _configFilePath);
        }
    }

    private void EnsureDirectories()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_configFilePath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
    }

    private async Task EnsureDatabaseSchemaAsync(CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection($"Data Source={_databasePath}");
        await connection.OpenAsync(cancellationToken);

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS Metadata (
                Key TEXT PRIMARY KEY,
                Value TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS VirtualDevices (
                Id TEXT PRIMARY KEY,
                Name TEXT NOT NULL,
                ProfileName TEXT NOT NULL,
                AndroidVersion TEXT NOT NULL,
                ApiLevel INTEGER NOT NULL,
                CpuCores INTEGER NOT NULL,
                RamMb INTEGER NOT NULL,
                StorageGb INTEGER NOT NULL,
                ScreenWidth INTEGER NOT NULL,
                ScreenHeight INTEGER NOT NULL,
                Dpi INTEGER NOT NULL,
                Orientation TEXT NOT NULL,
                GraphicsRenderer TEXT NOT NULL,
                AvdPath TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                LastStartedAtUtc TEXT NULL
            );
            CREATE TABLE IF NOT EXISTS TransferHistory (
                Id TEXT PRIMARY KEY,
                DeviceId TEXT NOT NULL,
                Direction TEXT NOT NULL,
                SourcePath TEXT NOT NULL,
                DestinationPath TEXT NOT NULL,
                BytesTransferred INTEGER NOT NULL,
                Status TEXT NOT NULL,
                TimestampUtc TEXT NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
