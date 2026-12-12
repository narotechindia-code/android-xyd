using AndroidXYD.ADBService;
using AndroidXYD.ApplicationCore.Logging;
using AndroidXYD.ClipboardService;
using AndroidXYD.ConfigurationService;
using AndroidXYD.DeviceManager;
using AndroidXYD.DiagnosticService;
using AndroidXYD.EmulatorEngine;
using AndroidXYD.FileTransferService;
using AndroidXYD.SDKManager;
using AndroidXYD.SharedContracts;
using AndroidXYD.SharedContracts.Services;
using AndroidXYD.SnapshotService;
using AndroidXYD.UpdateService;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AndroidXYD.ApplicationCore;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddAndroidXydCore(this IServiceCollection services, string? logsDirectory = null)
    {
        var resolvedLogsDir = logsDirectory ?? ProductConstants.DefaultLogsDirectory;
        var logRelay = new TerminalLogRelay();
        services.AddSingleton(logRelay);

        services.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Information);
            builder.AddDebug();
            builder.AddProvider(new FileLoggerProvider(resolvedLogsDir));
            builder.AddProvider(new RelayLoggerProvider(logRelay));
        });

        services.AddSingleton<IDiagnosticService, WindowsDiagnosticService>();
        services.AddSingleton<IConfigurationService, JsonConfigurationService>();
        services.AddSingleton<ISdkManager, ManagedSdkManager>();
        services.AddSingleton<IAdbService, ProcessAdbService>();
        services.AddSingleton<IEmulatorEngine, AndroidEmulatorEngine>();
        services.AddSingleton<IDeviceManager, AvdDeviceManager>();
        services.AddSingleton<IClipboardService, HostGuestClipboardService>();
        services.AddSingleton<IFileTransferService, AdbFileTransferService>();
        services.AddSingleton<ISnapshotService, AvdSnapshotService>();
        services.AddSingleton<IUpdateService, GitHubUpdateService>();

        return services;
    }
}
