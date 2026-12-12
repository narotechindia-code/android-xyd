using AndroidXYD.SharedContracts.Services;
using Microsoft.Extensions.Logging;

namespace AndroidXYD.SnapshotService;

public sealed class AvdSnapshotService : ISnapshotService
{
    private readonly IConfigurationService _configurationService;
    private readonly IAdbService _adbService;
    private readonly ILogger<AvdSnapshotService> _logger;

    public AvdSnapshotService(
        IConfigurationService configurationService,
        IAdbService adbService,
        ILogger<AvdSnapshotService> logger)
    {
        _configurationService = configurationService;
        _adbService = adbService;
        _logger = logger;
    }

    public Task<IReadOnlyList<string>> ListSnapshotsAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var snapshotsDir = Path.Combine(_configurationService.Current.DevicesPath, $"{deviceId}.avd", "snapshots");
        if (!Directory.Exists(snapshotsDir))
        {
            return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        }

        var names = Directory.EnumerateDirectories(snapshotsDir)
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Cast<string>()
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Task.FromResult<IReadOnlyList<string>>(names);
    }

    public async Task CreateSnapshotAsync(string serial, string snapshotName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotName);
        var sanitizedName = snapshotName.Trim();
        _logger.LogInformation("Saving snapshot {SnapshotName} on {Serial}", sanitizedName, serial);
        await _adbService.ExecuteEmuAsync(serial, $"avd snapshot save {sanitizedName}", cancellationToken);
    }

    public async Task RestoreSnapshotAsync(string serial, string snapshotName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotName);
        var sanitizedName = snapshotName.Trim();
        _logger.LogInformation("Restoring snapshot {SnapshotName} on {Serial}", sanitizedName, serial);
        await _adbService.ExecuteEmuAsync(serial, $"avd snapshot load {sanitizedName}", cancellationToken);
    }

    public async Task DeleteSnapshotAsync(string serial, string snapshotName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotName);
        var sanitizedName = snapshotName.Trim();
        _logger.LogInformation("Deleting snapshot {SnapshotName} on {Serial}", sanitizedName, serial);
        await _adbService.ExecuteEmuAsync(serial, $"avd snapshot delete {sanitizedName}", cancellationToken);
    }
}
