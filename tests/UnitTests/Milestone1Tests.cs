using AndroidXYD.ApplicationCore;
using AndroidXYD.ConfigurationService;
using AndroidXYD.SharedContracts;
using AndroidXYD.SharedContracts.Models;
using AndroidXYD.SharedContracts.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AndroidXYD.UnitTests;

public sealed class Milestone1Tests
{
    [Fact]
    public void ProductConstants_UseOfficialAndroidXydBranding()
    {
        Assert.Equal("Android XYD", ProductConstants.ProductName);
        Assert.Equal("AndroidXYD.exe", ProductConstants.ExecutableName);
        Assert.Equal("Android-XYD-Setup-x64.exe", ProductConstants.InstallerName);
        Assert.Equal("AndroidXYD.db", ProductConstants.DatabaseFileName);
    }

    [Fact]
    public void DependencyInjection_ResolvesAllCoreServices()
    {
        var tempLogs = Path.Combine(Path.GetTempPath(), "AndroidXYD_TestLogs_" + Guid.NewGuid().ToString("N"));
        try
        {
            var services = new ServiceCollection();
            services.AddAndroidXydCore(tempLogs);
            using var provider = services.BuildServiceProvider();

            Assert.NotNull(provider.GetRequiredService<IDiagnosticService>());
            Assert.NotNull(provider.GetRequiredService<IConfigurationService>());
            Assert.NotNull(provider.GetRequiredService<ISdkManager>());
            Assert.NotNull(provider.GetRequiredService<IAdbService>());
            Assert.NotNull(provider.GetRequiredService<IEmulatorEngine>());
            Assert.NotNull(provider.GetRequiredService<IDeviceManager>());
            Assert.NotNull(provider.GetRequiredService<IClipboardService>());
            Assert.NotNull(provider.GetRequiredService<IFileTransferService>());
            Assert.NotNull(provider.GetRequiredService<ISnapshotService>());
            Assert.NotNull(provider.GetRequiredService<IUpdateService>());
        }
        finally
        {
            if (Directory.Exists(tempLogs))
            {
                Directory.Delete(tempLogs, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ConfigurationService_PersistsAndReloadsSettings()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "AndroidXYD_Cfg_" + Guid.NewGuid().ToString("N"));
        try
        {
            var configDir = Path.Combine(tempRoot, "Config");
            var dbPath = Path.Combine(tempRoot, "Database", "AndroidXYD.db");

            var service = new JsonConfigurationService(NullLogger<JsonConfigurationService>.Instance, configDir, dbPath);
            var initial = await service.LoadAsync();
            Assert.Equal(AppThemeMode.Dark, initial.Theme);

            initial.Theme = AppThemeMode.Light;
            initial.DefaultCpuCores = 6;
            await service.SaveAsync(initial);

            var reloadedService = new JsonConfigurationService(NullLogger<JsonConfigurationService>.Instance, configDir, dbPath);
            var reloaded = await reloadedService.LoadAsync();

            Assert.Equal(AppThemeMode.Light, reloaded.Theme);
            Assert.Equal(6, reloaded.DefaultCpuCores);
            Assert.True(File.Exists(dbPath));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DiagnosticService_CollectsHostEnvironmentInfo()
    {
        var tempLogs = Path.Combine(Path.GetTempPath(), "AndroidXYD_Diag_" + Guid.NewGuid().ToString("N"));
        try
        {
            var services = new ServiceCollection();
            services.AddAndroidXydCore(tempLogs);
            using var provider = services.BuildServiceProvider();

            var diag = provider.GetRequiredService<IDiagnosticService>();
            var info = await diag.CollectAsync();

            Assert.True(info.Is64BitOs);
            Assert.True(info.LogicalProcessorCount > 0);
            Assert.False(string.IsNullOrWhiteSpace(info.AccelerationStatus));
        }
        finally
        {
            if (Directory.Exists(tempLogs))
            {
                Directory.Delete(tempLogs, recursive: true);
            }
        }
    }
}
