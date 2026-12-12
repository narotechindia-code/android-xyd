using System.Globalization;
using System.Text;
using AndroidXYD.SharedContracts;
using AndroidXYD.SharedContracts.Models;
using AndroidXYD.SharedContracts.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace AndroidXYD.DeviceManager;

public sealed class AvdDeviceManager : IDeviceManager
{
    private readonly IConfigurationService _configurationService;
    private readonly ISdkManager _sdkManager;
    private readonly ILogger<AvdDeviceManager> _logger;
    private readonly string _databasePath;

    public AvdDeviceManager(
        IConfigurationService configurationService,
        ISdkManager sdkManager,
        ILogger<AvdDeviceManager> logger,
        string? databasePath = null)
    {
        _configurationService = configurationService;
        _sdkManager = sdkManager;
        _logger = logger;
        _databasePath = databasePath ?? ProductConstants.DefaultDatabasePath;
    }

    public async Task<IReadOnlyList<VirtualDevice>> GetDevicesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var devices = new List<VirtualDevice>();

        if (!File.Exists(_databasePath))
        {
            return devices;
        }

        await using var connection = new SqliteConnection($"Data Source={_databasePath}");
        await connection.OpenAsync(cancellationToken);

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Id, Name, ProfileName, AndroidVersion, ApiLevel, CpuCores, RamMb, StorageGb,
                   ScreenWidth, ScreenHeight, Dpi, Orientation, GraphicsRenderer, AvdPath,
                   CreatedAtUtc, LastStartedAtUtc
            FROM VirtualDevices
            ORDER BY CreatedAtUtc ASC
            """;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = reader.GetString(0);
            var avdPath = reader.GetString(13);
            if (!Directory.Exists(avdPath))
            {
                continue;
            }

            var dev = new VirtualDevice(
                Id: id,
                Name: reader.GetString(1),
                ProfileName: reader.GetString(2),
                AndroidVersion: reader.GetString(3),
                ApiLevel: reader.GetInt32(4),
                CpuCores: reader.GetInt32(5),
                RamMb: reader.GetInt32(6),
                StorageGb: reader.GetInt32(7),
                ScreenWidth: reader.GetInt32(8),
                ScreenHeight: reader.GetInt32(9),
                Dpi: reader.GetInt32(10),
                Orientation: reader.GetString(11),
                GraphicsRenderer: reader.GetString(12),
                AvdPath: avdPath,
                State: DeviceState.Stopped,
                CreatedAtUtc: DateTimeOffset.Parse(reader.GetString(14), CultureInfo.InvariantCulture),
                LastStartedAtUtc: reader.IsDBNull(15) ? null : DateTimeOffset.Parse(reader.GetString(15), CultureInfo.InvariantCulture));

            await EnsureConfigIniValidAsync(dev, cancellationToken);
            devices.Add(dev);
        }

        return devices;
    }

    private async Task EnsureConfigIniValidAsync(VirtualDevice device, CancellationToken cancellationToken)
    {
        var configPath = Path.Combine(device.AvdPath, "config.ini");
        if (File.Exists(configPath))
        {
            var content = await File.ReadAllTextAsync(configPath, cancellationToken);
            if (content.Contains("hw.cpu.arch=x86_64", StringComparison.OrdinalIgnoreCase) &&
                content.Contains("image.sysdir.1=", StringComparison.OrdinalIgnoreCase) &&
                content.Contains("hw.mainKeys=no", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        var images = await _sdkManager.GetAvailableSystemImagesAsync(cancellationToken);
        var image = images.FirstOrDefault(i => !i.IsPreviewOrBeta && i.ApiLevel == device.ApiLevel && i.Abi == "x86_64")
            ?? images.FirstOrDefault(i => !i.IsPreviewOrBeta && i.Abi == "x86_64");
        if (image is null) return;

        var sdkRoot = _sdkManager.GetSdkRoot();
        var relativeSysDir = Path.GetRelativePath(sdkRoot, image.InstallPath);
        if (!relativeSysDir.EndsWith(Path.DirectorySeparatorChar)) relativeSysDir += Path.DirectorySeparatorChar;

        var trimmedAvdPath = device.AvdPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var devicesRoot = Path.GetDirectoryName(trimmedAvdPath) ?? _configurationService.Current.DevicesPath;
        var iniFile = Path.Combine(devicesRoot, $"{device.Id}.ini");
        await File.WriteAllTextAsync(iniFile,
            $"avd.ini.encoding=UTF-8\npath={trimmedAvdPath}\npath.rel=avd\\{device.Id}.avd\ntarget=android-{image.ApiLevel}\n",
            Encoding.UTF8,
            cancellationToken);

        var configIni = $"""
            AvdId={device.Id}
            avd.ini.displayname={device.Name}
            avd.ini.encoding=UTF-8
            abi.type={image.Abi}
            hw.cpu.arch=x86_64
            hw.cpu.ncore={device.CpuCores}
            hw.ramSize={device.RamMb}
            disk.dataPartition.size={device.StorageGb}G
            hw.lcd.width={device.ScreenWidth}
            hw.lcd.height={device.ScreenHeight}
            hw.lcd.density={device.Dpi}
            hw.initialOrientation={device.Orientation}
            hw.gpu.enabled=yes
            hw.gpu.mode={device.GraphicsRenderer}
            hw.keyboard=yes
            hw.mainKeys=no
            fastboot.forceColdBoot=no
            fastboot.forceFastBoot=yes
            image.sysdir.1={relativeSysDir}
            tag.display={image.Variant}
            tag.id={image.Variant}
            """;

        await File.WriteAllTextAsync(configPath, configIni, Encoding.UTF8, cancellationToken);
        _logger.LogInformation("Repaired missing or legacy config.ini for {DeviceId}", device.Id);
    }

    public async Task<VirtualDevice> EnsureDefaultDeviceAsync(CancellationToken cancellationToken = default)
    {
        var existing = await GetDevicesAsync(cancellationToken);
        if (existing.Count > 0)
        {
            return existing[0];
        }

        var images = await _sdkManager.GetAvailableSystemImagesAsync(cancellationToken);
        var preferredImage = images.FirstOrDefault(i => !i.IsPreviewOrBeta && i.Abi == "x86_64")
            ?? throw new InvalidOperationException("No stable x86_64 Android system image is installed in the managed SDK.");

        var settings = _configurationService.Current;
        var spec = new VirtualDevice(
            Id: "AndroidXYD_Default",
            Name: "Android XYD Pixel",
            ProfileName: "Phone (1080x2400)",
            AndroidVersion: $"Android {(preferredImage.ApiLevel >= 37 ? "17" : preferredImage.ApiLevel.ToString())}",
            ApiLevel: preferredImage.ApiLevel,
            CpuCores: settings.DefaultCpuCores,
            RamMb: settings.DefaultRamMb,
            StorageGb: settings.DefaultStorageGb,
            ScreenWidth: 1080,
            ScreenHeight: 2400,
            Dpi: 420,
            Orientation: "portrait",
            GraphicsRenderer: settings.DefaultGraphicsRenderer,
            AvdPath: string.Empty,
            State: DeviceState.Stopped,
            CreatedAtUtc: DateTimeOffset.UtcNow,
            LastStartedAtUtc: null);

        return await CreateDeviceAsync(spec, cancellationToken);
    }

    public async Task<VirtualDevice> CreateDeviceAsync(VirtualDevice specification, CancellationToken cancellationToken = default)
    {
        var images = await _sdkManager.GetAvailableSystemImagesAsync(cancellationToken);
        var image = images.FirstOrDefault(i => !i.IsPreviewOrBeta && i.ApiLevel == specification.ApiLevel && i.Abi == "x86_64")
            ?? images.FirstOrDefault(i => !i.IsPreviewOrBeta && i.Abi == "x86_64")
            ?? throw new InvalidOperationException("No compatible stable x86_64 system image found.");

        var safeId = SanitizeId(string.IsNullOrWhiteSpace(specification.Id) ? specification.Name : specification.Id);
        var devicesRoot = _configurationService.Current.DevicesPath;
        Directory.CreateDirectory(devicesRoot);

        var avdDir = Path.Combine(devicesRoot, $"{safeId}.avd");
        var iniFile = Path.Combine(devicesRoot, $"{safeId}.ini");
        Directory.CreateDirectory(avdDir);

        var sdkRoot = _sdkManager.GetSdkRoot();
        var relativeSysDir = Path.GetRelativePath(sdkRoot, image.InstallPath);
        if (!relativeSysDir.EndsWith(Path.DirectorySeparatorChar))
        {
            relativeSysDir += Path.DirectorySeparatorChar;
        }

        await File.WriteAllTextAsync(iniFile,
            $"avd.ini.encoding=UTF-8\npath={avdDir}\npath.rel=avd\\{safeId}.avd\ntarget=android-{image.ApiLevel}\n",
            Encoding.UTF8,
            cancellationToken);

        var configIni = $"""
            AvdId={safeId}
            avd.ini.displayname={specification.Name}
            avd.ini.encoding=UTF-8
            abi.type={image.Abi}
            hw.cpu.arch=x86_64
            hw.cpu.ncore={specification.CpuCores}
            hw.ramSize={specification.RamMb}
            disk.dataPartition.size={specification.StorageGb}G
            hw.lcd.width={specification.ScreenWidth}
            hw.lcd.height={specification.ScreenHeight}
            hw.lcd.density={specification.Dpi}
            hw.initialOrientation={specification.Orientation}
            hw.gpu.enabled=yes
            hw.gpu.mode={specification.GraphicsRenderer}
            hw.keyboard=yes
            hw.mainKeys=no
            fastboot.forceColdBoot=no
            fastboot.forceFastBoot=yes
            image.sysdir.1={relativeSysDir}
            tag.display={image.Variant}
            tag.id={image.Variant}
            """;

        await File.WriteAllTextAsync(Path.Combine(avdDir, "config.ini"), configIni, Encoding.UTF8, cancellationToken);

        var created = specification with
        {
            Id = safeId,
            AvdPath = avdDir,
            ApiLevel = image.ApiLevel,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        await InsertDeviceRecordAsync(created, cancellationToken);
        _logger.LogInformation("Created virtual device {Name} ({Id}) at {AvdDir}", created.Name, created.Id, avdDir);
        return created;
    }

    public async Task<VirtualDevice> CloneDeviceAsync(string sourceDeviceId, string newName, CancellationToken cancellationToken = default)
    {
        var devices = await GetDevicesAsync(cancellationToken);
        var source = devices.FirstOrDefault(d => d.Id.Equals(sourceDeviceId, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"Device '{sourceDeviceId}' not found.");

        var cloneId = SanitizeId($"{newName}_{Guid.NewGuid().ToString("N")[..6]}");
        var cloneSpec = source with
        {
            Id = cloneId,
            Name = newName,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastStartedAtUtc = null
        };

        return await CreateDeviceAsync(cloneSpec, cancellationToken);
    }

    public async Task DeleteDeviceAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        var devicesRoot = _configurationService.Current.DevicesPath;
        var avdDir = Path.Combine(devicesRoot, $"{deviceId}.avd");
        var iniFile = Path.Combine(devicesRoot, $"{deviceId}.ini");

        string? storedAvdPath = null;
        if (File.Exists(_databasePath))
        {
            await using var connection = new SqliteConnection($"Data Source={_databasePath}");
            await connection.OpenAsync(cancellationToken);

            await using (var queryCmd = connection.CreateCommand())
            {
                queryCmd.CommandText = "SELECT AvdPath FROM VirtualDevices WHERE Id = $id";
                queryCmd.Parameters.AddWithValue("$id", deviceId);
                var result = await queryCmd.ExecuteScalarAsync(cancellationToken);
                storedAvdPath = result as string;
            }

            await using var deleteCmd = connection.CreateCommand();
            deleteCmd.CommandText = "DELETE FROM VirtualDevices WHERE Id = $id";
            deleteCmd.Parameters.AddWithValue("$id", deviceId);
            await deleteCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        if (Directory.Exists(avdDir))
        {
            Directory.Delete(avdDir, recursive: true);
        }
        if (File.Exists(iniFile))
        {
            File.Delete(iniFile);
        }

        if (!string.IsNullOrWhiteSpace(storedAvdPath))
        {
            var trimmedStored = storedAvdPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var normalizedAvdDir = Path.GetFullPath(avdDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var normalizedStored = Path.GetFullPath(trimmedStored);
            if (!normalizedStored.Equals(normalizedAvdDir, StringComparison.OrdinalIgnoreCase))
            {
                if (Directory.Exists(trimmedStored))
                {
                    Directory.Delete(trimmedStored, recursive: true);
                }

                var storedParent = Path.GetDirectoryName(trimmedStored);
                if (!string.IsNullOrWhiteSpace(storedParent))
                {
                    var storedIni = Path.Combine(storedParent, $"{deviceId}.ini");
                    if (File.Exists(storedIni))
                    {
                        File.Delete(storedIni);
                    }
                }
            }
        }

        _logger.LogInformation("Deleted virtual device {DeviceId}", deviceId);
    }

    private async Task InsertDeviceRecordAsync(VirtualDevice device, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        await using var connection = new SqliteConnection($"Data Source={_databasePath}");
        await connection.OpenAsync(cancellationToken);

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO VirtualDevices
            (Id, Name, ProfileName, AndroidVersion, ApiLevel, CpuCores, RamMb, StorageGb,
             ScreenWidth, ScreenHeight, Dpi, Orientation, GraphicsRenderer, AvdPath, CreatedAtUtc, LastStartedAtUtc)
            VALUES
            ($id, $name, $profile, $androidVersion, $apiLevel, $cpu, $ram, $storage,
             $width, $height, $dpi, $orientation, $gpu, $avdPath, $createdAt, $lastStarted)
            """;

        cmd.Parameters.AddWithValue("$id", device.Id);
        cmd.Parameters.AddWithValue("$name", device.Name);
        cmd.Parameters.AddWithValue("$profile", device.ProfileName);
        cmd.Parameters.AddWithValue("$androidVersion", device.AndroidVersion);
        cmd.Parameters.AddWithValue("$apiLevel", device.ApiLevel);
        cmd.Parameters.AddWithValue("$cpu", device.CpuCores);
        cmd.Parameters.AddWithValue("$ram", device.RamMb);
        cmd.Parameters.AddWithValue("$storage", device.StorageGb);
        cmd.Parameters.AddWithValue("$width", device.ScreenWidth);
        cmd.Parameters.AddWithValue("$height", device.ScreenHeight);
        cmd.Parameters.AddWithValue("$dpi", device.Dpi);
        cmd.Parameters.AddWithValue("$orientation", device.Orientation);
        cmd.Parameters.AddWithValue("$gpu", device.GraphicsRenderer);
        cmd.Parameters.AddWithValue("$avdPath", device.AvdPath);
        cmd.Parameters.AddWithValue("$createdAt", device.CreatedAtUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$lastStarted", device.LastStartedAtUtc?.ToString("O") ?? (object)DBNull.Value);

        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string SanitizeId(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            sb.Append(char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' ? ch : '_');
        }
        var sanitized = sb.ToString().Trim('_');
        return string.IsNullOrWhiteSpace(sanitized)
            ? "AndroidXYD_" + Guid.NewGuid().ToString("N")[..6]
            : sanitized;
    }
}
