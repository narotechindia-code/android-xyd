using AndroidXYD.SharedContracts.Models;

namespace AndroidXYD.SharedContracts.Services;

public interface IDiagnosticService
{
    Task<SystemDiagnosticsInfo> CollectAsync(CancellationToken cancellationToken = default);
}

public interface IConfigurationService
{
    AppSettings Current { get; }
    event EventHandler<AppSettings>? SettingsChanged;
    Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);
    Task ResetToDefaultsAsync(CancellationToken cancellationToken = default);
}

public interface ISdkManager
{
    string GetSdkRoot();
    Task<IReadOnlyList<SdkComponentInfo>> GetInstalledComponentsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SystemImageInfo>> GetAvailableSystemImagesAsync(CancellationToken cancellationToken = default);
    Task<bool> ValidateSdkInstallationAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetMissingRequiredComponentsAsync(CancellationToken cancellationToken = default);
    Task<bool> TryProvisionFromBundledPayloadAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default);
    Task<bool> InstallSdkOnlineAsync(string targetSdkRoot, IProgress<(double Percent, string Status)>? progress = null, CancellationToken cancellationToken = default);
}

public interface IAdbService
{
    Task<bool> IsAdbAvailableAsync(CancellationToken cancellationToken = default);
    Task StartServerAsync(CancellationToken cancellationToken = default);
    Task StopServerAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetConnectedSerialsAsync(CancellationToken cancellationToken = default);
    Task<bool> WaitForBootCompletedAsync(string serial, TimeSpan timeout, CancellationToken cancellationToken = default);
    Task<string> ExecuteShellAsync(string serial, string command, CancellationToken cancellationToken = default);
    Task<string> ExecuteEmuAsync(string serial, string command, CancellationToken cancellationToken = default);
    Task InstallApkAsync(string serial, string apkPath, CancellationToken cancellationToken = default);
    Task UninstallPackageAsync(string serial, string packageName, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> ListPackagesAsync(string serial, CancellationToken cancellationToken = default);
    Task CaptureScreenshotAsync(string serial, string localOutputPath, CancellationToken cancellationToken = default);
}

public interface IEmulatorEngine
{
    event EventHandler<string>? DeviceExited;
    Task<bool> IsEngineAvailableAsync(CancellationToken cancellationToken = default);
    Task<string?> GetEngineVersionAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlySet<string>> GetSupportedFlagsAsync(CancellationToken cancellationToken = default);
    bool IsDeviceRunning(string deviceId);
    string? GetRunningSerial(string deviceId);
    IntPtr GetMainWindowHandle(string deviceId);
    Task<IntPtr> WaitForMainWindowHandleAsync(string deviceId, TimeSpan timeout, CancellationToken cancellationToken = default);
    Task<string> StartDeviceAsync(VirtualDevice device, bool coldBoot = false, bool headless = false, CancellationToken cancellationToken = default);
    Task StopDeviceAsync(string deviceId, CancellationToken cancellationToken = default);
}

public interface IDeviceManager
{
    Task<IReadOnlyList<VirtualDevice>> GetDevicesAsync(CancellationToken cancellationToken = default);
    Task<VirtualDevice> EnsureDefaultDeviceAsync(CancellationToken cancellationToken = default);
    Task<VirtualDevice> CreateDeviceAsync(VirtualDevice specification, CancellationToken cancellationToken = default);
    Task<VirtualDevice> CloneDeviceAsync(string sourceDeviceId, string newName, CancellationToken cancellationToken = default);
    Task DeleteDeviceAsync(string deviceId, CancellationToken cancellationToken = default);
}

public interface IClipboardService
{
    bool IsEnabled { get; set; }
    bool IsConnected { get; }
}

public interface IFileTransferService
{
    Task PushFileAsync(string serial, string localPath, string remotePath, IProgress<double>? progress = null, CancellationToken cancellationToken = default);
    Task PullFileAsync(string serial, string remotePath, string localPath, IProgress<double>? progress = null, CancellationToken cancellationToken = default);
}

public interface ISnapshotService
{
    Task<IReadOnlyList<string>> ListSnapshotsAsync(string deviceId, CancellationToken cancellationToken = default);
}

public interface IUpdateService
{
    Task<string?> CheckLatestStableVersionAsync(CancellationToken cancellationToken = default);
}
