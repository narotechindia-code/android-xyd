using System.Diagnostics;
using AndroidXYD.SharedContracts;
using AndroidXYD.SharedContracts.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace AndroidXYD.FileTransferService;

public sealed class AdbFileTransferService : IFileTransferService
{
    private readonly ISdkManager _sdkManager;
    private readonly IConfigurationService _configurationService;
    private readonly ILogger<AdbFileTransferService> _logger;
    private readonly string _databasePath;

    public AdbFileTransferService(
        ISdkManager sdkManager,
        IConfigurationService configurationService,
        ILogger<AdbFileTransferService> logger,
        string? databasePath = null)
    {
        _sdkManager = sdkManager;
        _configurationService = configurationService;
        _logger = logger;
        _databasePath = databasePath ?? ProductConstants.DefaultDatabasePath;
    }

    public async Task PushFileAsync(
        string serial,
        string localPath,
        string remotePath,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);

        if (!File.Exists(localPath) && !Directory.Exists(localPath))
        {
            throw new FileNotFoundException("Local source path does not exist.", localPath);
        }

        ValidateRemotePath(remotePath);
        var adbPath = EnsureAdbExists();

        progress?.Report(0.05);
        try
        {
            await ExecuteWithRetryAsync(async ct =>
            {
                var (exitCode, _, stderr) = await RunAdbAsync(adbPath, $"-s {serial} push \"{localPath}\" \"{remotePath}\"", ct);
                if (exitCode != 0)
                {
                    throw new IOException($"ADB push failed: {stderr}".Trim());
                }
            }, cancellationToken);
        }
        catch
        {
            progress?.Report(0);
            throw;
        }

        progress?.Report(1.0);
        var bytes = File.Exists(localPath) ? new FileInfo(localPath).Length : 0L;
        await RecordHistoryAsync(serial, "PC -> Android", localPath, remotePath, bytes, "Completed", cancellationToken);
    }

    public async Task PullFileAsync(
        string serial,
        string remotePath,
        string localPath,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        ValidateRemotePath(remotePath);
        if (remotePath.EndsWith('/'))
        {
            throw new ArgumentException("Remote pull path must specify a file or non-trailing directory path.", nameof(remotePath));
        }

        var adbPath = EnsureAdbExists();

        var fullLocalPath = Path.GetFullPath(localPath);
        var resolvedLocal = ResolveNonOverwritingPath(fullLocalPath);
        var targetDir = Path.GetDirectoryName(resolvedLocal);
        if (!string.IsNullOrWhiteSpace(targetDir))
        {
            Directory.CreateDirectory(targetDir);
        }

        progress?.Report(0.05);
        try
        {
            await ExecuteWithRetryAsync(async ct =>
            {
                var (exitCode, _, stderr) = await RunAdbAsync(adbPath, $"-s {serial} pull \"{remotePath}\" \"{resolvedLocal}\"", ct);
                if (exitCode != 0)
                {
                    TryDeletePartialFile(resolvedLocal);
                    throw new IOException($"ADB pull failed: {stderr}".Trim());
                }
            }, cancellationToken);
        }
        catch
        {
            TryDeletePartialFile(resolvedLocal);
            progress?.Report(0);
            throw;
        }

        progress?.Report(1.0);
        var bytes = File.Exists(resolvedLocal) ? new FileInfo(resolvedLocal).Length : 0L;
        await RecordHistoryAsync(serial, "Android -> PC", remotePath, resolvedLocal, bytes, "Completed", cancellationToken);
    }

    public void EnsureSharedDirectories()
    {
        var settings = _configurationService.Current;
        Directory.CreateDirectory(settings.SharedFolderPath);
        Directory.CreateDirectory(settings.BackupsPath);
        Directory.CreateDirectory(settings.ExportsPath);
        Directory.CreateDirectory(settings.DevicesPath);
        Directory.CreateDirectory(Path.Combine(settings.SharedFolderPath, "Imports"));
        Directory.CreateDirectory(Path.Combine(settings.SharedFolderPath, "Screenshots"));
    }

    private static void TryDeletePartialFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch { }
    }

    private static string ResolveNonOverwritingPath(string targetPath)
    {
        if (!File.Exists(targetPath))
        {
            return targetPath;
        }

        var dir = Path.GetDirectoryName(targetPath) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(targetPath);
        var ext = Path.GetExtension(targetPath);
        int counter = 1;
        string candidate;
        do
        {
            candidate = Path.Combine(dir, $"{name} ({counter}){ext}");
            counter++;
        }
        while (File.Exists(candidate));
        return candidate;
    }

    private static void ValidateRemotePath(string remotePath)
    {
        if (string.IsNullOrWhiteSpace(remotePath) || remotePath.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException("Invalid or unsafe remote path.", nameof(remotePath));
        }
    }

    private async Task ExecuteWithRetryAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        const int maxAttempts = 3;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                await operation(cancellationToken);
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts && ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Transfer attempt {Attempt}/{Max} failed, retrying...", attempt, maxAttempts);
                await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), cancellationToken);
            }
        }
    }

    private async Task RecordHistoryAsync(
        string deviceId,
        string direction,
        string sourcePath,
        string destinationPath,
        long bytes,
        string status,
        CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
            await using var connection = new SqliteConnection($"Data Source={_databasePath}");
            await connection.OpenAsync(cancellationToken);
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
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
                INSERT INTO TransferHistory (Id, DeviceId, Direction, SourcePath, DestinationPath, BytesTransferred, Status, TimestampUtc)
                VALUES ($id, $deviceId, $direction, $src, $dst, $bytes, $status, $ts);
                """;
            cmd.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
            cmd.Parameters.AddWithValue("$deviceId", deviceId);
            cmd.Parameters.AddWithValue("$direction", direction);
            cmd.Parameters.AddWithValue("$src", sourcePath);
            cmd.Parameters.AddWithValue("$dst", destinationPath);
            cmd.Parameters.AddWithValue("$bytes", bytes);
            cmd.Parameters.AddWithValue("$status", status);
            cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to record transfer history.");
        }
    }

    private string EnsureAdbExists()
    {
        var adb = Path.Combine(_sdkManager.GetSdkRoot(), "platform-tools", "adb.exe");
        if (!File.Exists(adb))
        {
            throw new FileNotFoundException("Bundled ADB executable not found.", adb);
        }
        return adb;
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunAdbAsync(
        string adbPath, string arguments, CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = adbPath,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
            return (process.ExitCode, await stdoutTask, await stderrTask);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch { }
            throw;
        }
    }
}
