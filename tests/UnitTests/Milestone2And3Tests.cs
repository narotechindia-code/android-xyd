using AndroidXYD.ConfigurationService;
using AndroidXYD.DeviceManager;
using AndroidXYD.SDKManager;
using AndroidXYD.SharedContracts.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace AndroidXYD.UnitTests;

public sealed class Milestone2And3Tests
{
    [Fact]
    public async Task SdkManager_DetectsNaroLibSpaceSdk_WhenConfigured()
    {
        const string sdkPath = @"X:\NaroLibSpace\AndroidSDK\Sdk";
        if (!Directory.Exists(sdkPath))
        {
            return; // Skip if running on an external CI runner without X:\NaroLibSpace
        }

        var tempRoot = Path.Combine(Path.GetTempPath(), "AndroidXYD_SdkTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var cfg = new JsonConfigurationService(
                NullLogger<JsonConfigurationService>.Instance,
                Path.Combine(tempRoot, "Config"),
                Path.Combine(tempRoot, "Db", "AndroidXYD.db"));
            var settings = await cfg.LoadAsync();
            settings.SdkPath = sdkPath;
            await cfg.SaveAsync(settings);

            var sdkManager = new ManagedSdkManager(cfg, NullLogger<ManagedSdkManager>.Instance);
            Assert.Equal(sdkPath, sdkManager.GetSdkRoot());

            var components = await sdkManager.GetInstalledComponentsAsync();
            Assert.Contains(components, c => c.Id == "platform-tools" && c.IsInstalled);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task DeviceManager_CreatesTwoIsolatedDevices_AndClonesAndDeletes()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "AndroidXYD_DevTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var fakeSdk = Path.Combine(tempRoot, "Sdk");
            var sysImgDir = Path.Combine(fakeSdk, "system-images", "android-37.0", "default", "x86_64");
            Directory.CreateDirectory(Path.Combine(fakeSdk, "platform-tools"));
            Directory.CreateDirectory(sysImgDir);
            await File.WriteAllBytesAsync(Path.Combine(sysImgDir, "system.img"), [0x00]);

            var dbPath = Path.Combine(tempRoot, "Db", "AndroidXYD.db");
            var cfg = new JsonConfigurationService(
                NullLogger<JsonConfigurationService>.Instance,
                Path.Combine(tempRoot, "Config"),
                dbPath);
            var settings = await cfg.LoadAsync();
            settings.SdkPath = fakeSdk;
            settings.DevicesPath = Path.Combine(tempRoot, "Devices");
            await cfg.SaveAsync(settings);

            var sdkManager = new ManagedSdkManager(cfg, NullLogger<ManagedSdkManager>.Instance);
            var deviceManager = new AvdDeviceManager(cfg, sdkManager, NullLogger<AvdDeviceManager>.Instance, dbPath);

            var dev1 = await deviceManager.CreateDeviceAsync(new VirtualDevice(
                Id: "DeviceOne",
                Name: "Device One",
                ProfileName: "Phone",
                AndroidVersion: "Android 17",
                ApiLevel: 37,
                CpuCores: 4,
                RamMb: 4096,
                StorageGb: 16,
                ScreenWidth: 1080,
                ScreenHeight: 2400,
                Dpi: 420,
                Orientation: "portrait",
                GraphicsRenderer: "host",
                AvdPath: string.Empty,
                State: DeviceState.Stopped,
                CreatedAtUtc: DateTimeOffset.UtcNow,
                LastStartedAtUtc: null));

            var dev2 = await deviceManager.CloneDeviceAsync(dev1.Id, "Device Two");

            var list = await deviceManager.GetDevicesAsync();
            Assert.Equal(2, list.Count);
            Assert.NotEqual(dev1.AvdPath, dev2.AvdPath);
            Assert.True(File.Exists(Path.Combine(dev1.AvdPath, "config.ini")));
            Assert.True(File.Exists(Path.Combine(dev2.AvdPath, "config.ini")));

            await deviceManager.DeleteDeviceAsync(dev2.Id);
            var afterDelete = await deviceManager.GetDevicesAsync();
            Assert.Single(afterDelete);
            Assert.False(Directory.Exists(dev2.AvdPath));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }
}
