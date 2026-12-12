using AndroidXYD.ADBService;
using AndroidXYD.ConfigurationService;
using AndroidXYD.DeviceManager;
using AndroidXYD.EmulatorEngine;
using AndroidXYD.SDKManager;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace AndroidXYD.EmulatorTests;

public sealed class EmulatorBootTests
{
    [Fact]
    public async Task EmulatorEngine_BootsDefaultAndroid37Avd_WithWhpx_AndStopsCleanly()
    {
        const string sdkPath = @"X:\NaroLibSpace\AndroidSDK\Sdk";
        if (!File.Exists(Path.Combine(sdkPath, "emulator", "emulator.exe")))
        {
            return;
        }

        var tempRoot = Path.Combine(Path.GetTempPath(), "AndroidXYD_BootTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var dbPath = Path.Combine(tempRoot, "Db", "AndroidXYD.db");
            var cfg = new JsonConfigurationService(
                NullLogger<JsonConfigurationService>.Instance,
                Path.Combine(tempRoot, "Config"),
                dbPath);
            var settings = await cfg.LoadAsync();
            settings.SdkPath = sdkPath;
            settings.DevicesPath = Path.Combine(tempRoot, "Devices");
            settings.DefaultGraphicsRenderer = "swiftshader_indirect";
            await cfg.SaveAsync(settings);

            var sdkManager = new ManagedSdkManager(cfg, NullLogger<ManagedSdkManager>.Instance);
            var adbService = new ProcessAdbService(sdkManager, NullLogger<ProcessAdbService>.Instance);
            var engine = new AndroidEmulatorEngine(sdkManager, cfg, adbService, NullLogger<AndroidEmulatorEngine>.Instance);
            var deviceManager = new AvdDeviceManager(cfg, sdkManager, NullLogger<AvdDeviceManager>.Instance, dbPath);

            var avd = await deviceManager.EnsureDefaultDeviceAsync();
            Assert.Equal(37, avd.ApiLevel);

            var serial = await engine.StartDeviceAsync(avd, coldBoot: true, headless: true);
            try
            {
                var booted = await adbService.WaitForBootCompletedAsync(serial, TimeSpan.FromMinutes(3));
                Assert.True(booted, $"Emulator {serial} did not complete Android boot within 3 minutes.");

                var sdkLevel = (await adbService.ExecuteShellAsync(serial, "getprop ro.build.version.sdk")).Trim();
                Assert.Equal("37", sdkLevel);
            }
            finally
            {
                await engine.StopDeviceAsync(avd.Id);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { /* emulator lock release */ }
            }
        }
    }
}
