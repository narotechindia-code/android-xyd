using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Xml.Linq;
using AndroidXYD.ClipboardService;
using AndroidXYD.ConfigurationService;
using AndroidXYD.DesktopApp.Services;
using AndroidXYD.DesktopApp.ViewModels;
using AndroidXYD.DeviceManager;
using AndroidXYD.DiagnosticService;
using AndroidXYD.SDKManager;
using AndroidXYD.SharedContracts.Models;
using AndroidXYD.SharedContracts.Services;
using AndroidXYD.SnapshotService;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace AndroidXYD.UnitTests;

public sealed class ProductionReleaseTests
{
    #region R2: Unified Start/Stop Toggles & Cancellation

    [Fact]
    public async Task ToggleActiveAndroidCommand_StartsThenStops_AndUpdatesTransitionAndCanExecuteStates()
    {
        using var harness = new ViewModelHarness();
        var defaultDevice = CreateTestDevice("default_avd", "Android XYD Pixel");
        harness.DeviceManager.Devices.Add(defaultDevice);

        var startGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bootGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.EmulatorEngine.OnStartDeviceAsync = (_, _) => startGate.Task;
        harness.AdbService.OnWaitForBootCompletedAsync = (_, _, _) => bootGate.Task;
        harness.EmulatorEngine.OnStopDeviceAsync = (_, _) => stopGate.Task;
        harness.EmulatorEngine.FakeWindowHandle = new IntPtr(0x1234);

        Assert.False(harness.ViewModel.IsAndroidRunning);
        Assert.False(harness.ViewModel.IsAndroidTransitioning);
        Assert.Equal("Boot Android", harness.ViewModel.ActiveAndroidToggleText);
        Assert.True(harness.ViewModel.ToggleActiveAndroidCommand.CanExecute(null));
        Assert.False(harness.ViewModel.ToggleDetachEmulatorCommand.CanExecute(null));

        // 1. Click Start
        var startTask = harness.ViewModel.ToggleActiveAndroidCommand.ExecuteAsync(null);
        await harness.WaitUntilAsync(() => harness.ViewModel.IsAndroidTransitioning);

        Assert.True(harness.ViewModel.IsAndroidTransitioning);
        Assert.True(harness.ViewModel.IsBusy);
        Assert.Equal("Starting...", harness.ViewModel.ActiveAndroidToggleText);
        Assert.False(harness.ViewModel.ToggleActiveAndroidCommand.CanExecute(null));
        Assert.False(harness.ViewModel.ToggleDetachEmulatorCommand.CanExecute(null));

        // 2. Complete start + boot
        harness.EmulatorEngine.RunningSerials[defaultDevice.Id] = "emulator-5554";
        startGate.SetResult("emulator-5554");
        bootGate.SetResult(true);
        await startTask;

        Assert.True(harness.ViewModel.IsAndroidRunning);
        Assert.False(harness.ViewModel.IsAndroidTransitioning);
        Assert.False(harness.ViewModel.IsBusy);
        Assert.Equal("Stop Android", harness.ViewModel.ActiveAndroidToggleText);
        Assert.True(harness.ViewModel.ToggleActiveAndroidCommand.CanExecute(null));
        Assert.True(harness.ViewModel.ToggleDetachEmulatorCommand.CanExecute(null));

        // 3. Click Stop
        var stopTask = harness.ViewModel.ToggleActiveAndroidCommand.ExecuteAsync(null);
        await harness.WaitUntilAsync(() => harness.ViewModel.IsAndroidTransitioning);

        Assert.True(harness.ViewModel.IsAndroidTransitioning);
        Assert.True(harness.ViewModel.IsBusy);
        Assert.Equal("Stopping...", harness.ViewModel.ActiveAndroidToggleText);
        Assert.False(harness.ViewModel.ToggleActiveAndroidCommand.CanExecute(null));
        Assert.False(harness.ViewModel.ToggleDetachEmulatorCommand.CanExecute(null));

        harness.EmulatorEngine.RunningSerials.Remove(defaultDevice.Id);
        stopGate.SetResult();
        await stopTask;

        Assert.False(harness.ViewModel.IsAndroidRunning);
        Assert.False(harness.ViewModel.IsAndroidTransitioning);
        Assert.False(harness.ViewModel.IsBusy);
        Assert.Equal("Boot Android", harness.ViewModel.ActiveAndroidToggleText);
        Assert.True(harness.ViewModel.ToggleActiveAndroidCommand.CanExecute(null));
        Assert.False(harness.ViewModel.ToggleDetachEmulatorCommand.CanExecute(null));
    }

    [Fact]
    public async Task ToggleActiveAndroidCommand_WhenStartFails_RecoversToStoppedState()
    {
        using var harness = new ViewModelHarness();
        harness.DeviceManager.Devices.Add(CreateTestDevice("dev1", "Pixel Test"));
        harness.EmulatorEngine.OnStartDeviceAsync = (_, _) => throw new InvalidOperationException("QEMU failed to launch");

        await harness.ViewModel.ToggleActiveAndroidCommand.ExecuteAsync(null);

        Assert.False(harness.ViewModel.IsAndroidRunning);
        Assert.False(harness.ViewModel.IsAndroidTransitioning);
        Assert.False(harness.ViewModel.IsBusy);
        Assert.Equal("Boot Android", harness.ViewModel.ActiveAndroidToggleText);
        Assert.True(harness.ViewModel.ToggleActiveAndroidCommand.CanExecute(null));
        Assert.Contains("QEMU failed to launch", harness.ViewModel.StatusMessage);
    }

    [Fact]
    public async Task ToggleDeviceStateCommand_TransitionsPerDeviceStates_AndRecoversOnError()
    {
        using var harness = new ViewModelHarness();
        var dev1 = CreateTestDevice("dev1", "Device One");
        var dev2 = CreateTestDevice("dev2", "Device Two");
        harness.DeviceManager.Devices.Add(dev1);
        harness.DeviceManager.Devices.Add(dev2);
        await harness.ViewModel.InitializeAsync();

        var startGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bootGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.EmulatorEngine.OnStartDeviceAsync = (_, _) => startGate.Task;
        harness.AdbService.OnWaitForBootCompletedAsync = (_, _, _) => bootGate.Task;
        harness.EmulatorEngine.OnStopDeviceAsync = (_, _) => stopGate.Task;

        // Start dev1 -> Starting
        var startTask = harness.ViewModel.ToggleDeviceStateCommand.ExecuteAsync(harness.ViewModel.Devices[0]);
        await harness.WaitUntilAsync(() => harness.ViewModel.Devices[0].State == DeviceState.Starting);

        Assert.Equal(DeviceState.Starting, harness.ViewModel.Devices[0].State);
        Assert.False(harness.ViewModel.ToggleDeviceStateCommand.CanExecute(harness.ViewModel.Devices[0]));
        Assert.False(harness.ViewModel.ToggleDeviceStateCommand.CanExecute(harness.ViewModel.Devices[1]));

        // Process started -> Booting
        harness.EmulatorEngine.RunningSerials[dev1.Id] = "emulator-5554";
        startGate.SetResult("emulator-5554");
        await harness.WaitUntilAsync(() => harness.ViewModel.Devices[0].State == DeviceState.Booting);

        Assert.Equal(DeviceState.Booting, harness.ViewModel.Devices[0].State);
        Assert.False(harness.ViewModel.ToggleDeviceStateCommand.CanExecute(harness.ViewModel.Devices[0]));

        // Boot completed -> Running
        bootGate.SetResult(true);
        await startTask;

        Assert.Equal(DeviceState.Running, harness.ViewModel.Devices[0].State);
        Assert.True(harness.ViewModel.ToggleDeviceStateCommand.CanExecute(harness.ViewModel.Devices[0]));

        // Stop dev1 -> Stopping -> Stopped
        var stopTask = harness.ViewModel.ToggleDeviceStateCommand.ExecuteAsync(harness.ViewModel.Devices[0]);
        await harness.WaitUntilAsync(() => harness.ViewModel.Devices[0].State == DeviceState.Stopping);

        Assert.Equal(DeviceState.Stopping, harness.ViewModel.Devices[0].State);
        Assert.False(harness.ViewModel.ToggleDeviceStateCommand.CanExecute(harness.ViewModel.Devices[0]));

        harness.EmulatorEngine.RunningSerials.Remove(dev1.Id);
        stopGate.SetResult();
        await stopTask;

        Assert.Equal(DeviceState.Stopped, harness.ViewModel.Devices[0].State);
        Assert.False(harness.ViewModel.IsAndroidTransitioning);
        Assert.False(harness.ViewModel.IsBusy);

        // Error recovery on dev2 start failure
        harness.EmulatorEngine.OnStartDeviceAsync = (_, _) => throw new InvalidOperationException("Boot failure");
        await harness.ViewModel.ToggleDeviceStateCommand.ExecuteAsync(harness.ViewModel.Devices[1]);

        Assert.Equal(DeviceState.Stopped, harness.ViewModel.Devices[1].State);
        Assert.False(harness.ViewModel.IsAndroidTransitioning);
        Assert.False(harness.ViewModel.IsBusy);
    }

    [Fact]
    public async Task ToggleMcpServerCommand_StartsStopsAndRecoversOnInvalidPort()
    {
        using var harness = new ViewModelHarness();
        var freePort = GetFreeLoopbackPort();
        harness.ViewModel.McpPort = freePort;

        Assert.False(harness.ViewModel.IsMcpServerRunning);
        Assert.False(harness.ViewModel.IsMcpServerBusy);
        Assert.Equal("Start MCP Server", harness.ViewModel.McpToggleButtonText);

        await harness.ViewModel.ToggleMcpServerCommand.ExecuteAsync(null);
        Assert.True(harness.ViewModel.IsMcpServerRunning);
        Assert.False(harness.ViewModel.IsMcpServerBusy);
        Assert.False(harness.ViewModel.IsBusy);
        Assert.Equal("Stop MCP Server", harness.ViewModel.McpToggleButtonText);

        await harness.ViewModel.ToggleMcpServerCommand.ExecuteAsync(null);
        Assert.False(harness.ViewModel.IsMcpServerRunning);
        Assert.False(harness.ViewModel.IsMcpServerBusy);
        Assert.False(harness.ViewModel.IsBusy);
        Assert.Equal("Start MCP Server", harness.ViewModel.McpToggleButtonText);

        // Port out of allowed range 1024..65535 recovers cleanly
        harness.ViewModel.McpPort = 80;
        await harness.ViewModel.ToggleMcpServerCommand.ExecuteAsync(null);
        Assert.False(harness.ViewModel.IsMcpServerRunning);
        Assert.False(harness.ViewModel.IsMcpServerBusy);
        Assert.False(harness.ViewModel.IsBusy);
    }

    [Fact]
    public async Task StopMidBoot_CancelsPendingBootWaitImmediatelyAndCleansSession()
    {
        using var harness = new ViewModelHarness();
        var device = CreateTestDevice("boot_cancel_dev", "Cancel Test");
        harness.DeviceManager.Devices.Add(device);

        var bootEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bootCancelledObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.EmulatorEngine.OnStartDeviceAsync = (dev, _) =>
        {
            harness.EmulatorEngine.RunningSerials[dev.Id] = "emulator-5554";
            return Task.FromResult("emulator-5554");
        };
        harness.AdbService.OnWaitForBootCompletedAsync = async (_, _, ct) =>
        {
            bootEntered.TrySetResult();
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(3), ct);
                return true;
            }
            catch (OperationCanceledException)
            {
                bootCancelledObserved.TrySetResult();
                throw;
            }
        };
        harness.EmulatorEngine.OnStopDeviceAsync = (id, _) =>
        {
            harness.EmulatorEngine.RunningSerials.Remove(id);
            return Task.CompletedTask;
        };

        var bootTask = harness.ViewModel.QuickStartCommand.ExecuteAsync(null);
        await bootEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(harness.ViewModel.IsAndroidTransitioning);
        Assert.NotNull(harness.McpServer.StopActiveAction);

        // Invoke stop mid-boot (same entry point used by MCP / UI cancellation)
        await harness.McpServer.StopActiveAction!();
        await bootCancelledObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await bootTask;

        Assert.False(harness.ViewModel.IsAndroidRunning);
        Assert.False(harness.ViewModel.IsAndroidTransitioning);
        Assert.False(harness.ViewModel.IsBusy);
        Assert.False(harness.ViewModel.IsEmulatorDetached);
    }

    [Fact]
    public async Task StopMidBoot_PreservesStoppingStateUntilStopDeviceAsyncCompletes()
    {
        using var harness = new ViewModelHarness();
        var device = CreateTestDevice("stop_state_dev", "Stop State Test");
        harness.DeviceManager.Devices.Add(device);
        await harness.ViewModel.InitializeAsync();

        var bootEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.EmulatorEngine.OnStartDeviceAsync = (dev, _) =>
        {
            harness.EmulatorEngine.RunningSerials[dev.Id] = "emulator-5554";
            return Task.FromResult("emulator-5554");
        };
        harness.AdbService.OnWaitForBootCompletedAsync = async (_, _, ct) =>
        {
            bootEntered.TrySetResult();
            await Task.Delay(TimeSpan.FromMinutes(3), ct);
            return true;
        };
        harness.EmulatorEngine.OnStopDeviceAsync = async (id, _) =>
        {
            stopEntered.TrySetResult();
            await stopGate.Task;
            harness.EmulatorEngine.RunningSerials.Remove(id);
        };

        var bootTask = harness.ViewModel.QuickStartCommand.ExecuteAsync(null);
        await bootEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var stopTask = harness.ViewModel.StopActiveAndroidCommand.ExecuteAsync(null);
        await stopEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Wait for StartDeviceCoreAsync (including its finally RefreshDevicesAsync) to finish while StopDeviceAsync is still blocked
        await bootTask;

        Assert.Equal(DeviceState.Stopping, harness.ViewModel.Devices.Single(d => d.Id == device.Id).State);
        Assert.True(harness.ViewModel.IsAndroidTransitioning);

        stopGate.SetResult();
        await stopTask;

        Assert.Equal(DeviceState.Stopped, harness.ViewModel.Devices.Single(d => d.Id == device.Id).State);
        Assert.False(harness.ViewModel.IsAndroidRunning);
        Assert.False(harness.ViewModel.IsAndroidTransitioning);
        Assert.False(harness.ViewModel.IsBusy);
    }

    #endregion

    #region R3: Concurrency-Safe IsBusy & Per-Operation Busy Flags

    [Fact]
    public async Task IsBusy_IsReferenceCountedAcrossOverlappingOperations()
    {
        using var harness = new ViewModelHarness();
        harness.EmulatorEngine.RunningSerials["dev1"] = "emulator-5554";
        harness.AdbService.ConnectedSerials.Add("emulator-5554");

        var updateGate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shellGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.UpdateService.OnCheckLatestStableVersionAsync = _ => updateGate.Task;
        harness.AdbService.OnExecuteShellAsync = (_, _, _) => shellGate.Task;

        var updateTask = harness.ViewModel.CheckUpdatesCommand.ExecuteAsync(null);
        var terminalTask = harness.ViewModel.RunEmbeddedTerminalCommand.ExecuteAsync(null);

        await harness.WaitUntilAsync(() => harness.ViewModel.IsCheckingUpdates && harness.ViewModel.IsTerminalBusy);
        Assert.True(harness.ViewModel.IsBusy);

        // First finishes -> IsBusy MUST stay true because terminal is still active
        updateGate.SetResult(null);
        await updateTask;

        Assert.False(harness.ViewModel.IsCheckingUpdates);
        Assert.True(harness.ViewModel.IsTerminalBusy);
        Assert.True(harness.ViewModel.IsBusy);

        // Second finishes -> IsBusy clears
        shellGate.SetResult("17");
        await terminalTask;

        Assert.False(harness.ViewModel.IsTerminalBusy);
        Assert.False(harness.ViewModel.IsBusy);
    }

    [Fact]
    public async Task AllPerOperationBusyFlags_SetWhileActive_AndClearOnSuccessAndException()
    {
        using var harness = new ViewModelHarness();
        var device = CreateTestDevice("busy_dev", "Busy Device");
        harness.DeviceManager.Devices.Add(device);
        harness.AdbService.ConnectedSerials.Add("emulator-5554");
        harness.EmulatorEngine.RunningSerials[device.Id] = "emulator-5554";
        await harness.ViewModel.InitializeAsync();

        // 1. IsTerminalBusy
        await AssertBusyFlagLifecycleAsync(
            harness,
            () => harness.ViewModel.IsTerminalBusy,
            () => harness.ViewModel.RunEmbeddedTerminalCommand.ExecuteAsync(null),
            setGate: tcs => harness.AdbService.OnExecuteShellAsync = (_, _, _) => tcs.Task,
            setThrow: () => harness.AdbService.OnExecuteShellAsync = (_, _, _) => throw new InvalidOperationException("boom"));

        // 2. IsApkBusy (RefreshPackagesCommand + UninstallSelectedPackageCommand)
        await AssertBusyFlagLifecycleAsync(
            harness,
            () => harness.ViewModel.IsApkBusy,
            () => harness.ViewModel.RefreshPackagesCommand.ExecuteAsync(null),
            setGate: tcs => harness.AdbService.OnListPackagesAsync = (_, _) => tcs.Task.ContinueWith<IReadOnlyList<string>>(_ => ["com.example.app"]),
            setThrow: () => harness.AdbService.OnListPackagesAsync = (_, _) => throw new InvalidOperationException("boom"));

        harness.ViewModel.SelectedPackage = "com.example.app";
        await AssertBusyFlagLifecycleAsync(
            harness,
            () => harness.ViewModel.IsApkBusy,
            () => harness.ViewModel.UninstallSelectedPackageCommand.ExecuteAsync(null),
            setGate: tcs => harness.AdbService.OnUninstallPackageAsync = (_, _, _) => tcs.Task,
            setThrow: () => harness.AdbService.OnUninstallPackageAsync = (_, _, _) => throw new InvalidOperationException("boom"));

        // 3. IsTransferBusy (HandleDroppedPathsAsync + PullFileCommand)
        var tempFile = Path.Combine(harness.TempRoot, "sample.txt");
        await File.WriteAllTextAsync(tempFile, "payload");
        await AssertBusyFlagLifecycleAsync(
            harness,
            () => harness.ViewModel.IsTransferBusy,
            () => harness.ViewModel.HandleDroppedPathsAsync([tempFile]),
            setGate: tcs => harness.FileTransferService.OnPushFileAsync = (_, _, _, _, _) => tcs.Task,
            setThrow: () => harness.FileTransferService.OnPushFileAsync = (_, _, _, _, _) => throw new InvalidOperationException("boom"));

        harness.ViewModel.RemotePullPath = "/sdcard/Download/sample.txt";
        await AssertBusyFlagLifecycleAsync(
            harness,
            () => harness.ViewModel.IsTransferBusy,
            () => harness.ViewModel.PullFileCommand.ExecuteAsync(null),
            setGate: tcs => harness.FileTransferService.OnPullFileAsync = (_, _, _, _, _) => tcs.Task,
            setThrow: () => harness.FileTransferService.OnPullFileAsync = (_, _, _, _, _) => throw new InvalidOperationException("boom"));

        // 4. IsDevicesBusy (CreateDeviceCommand)
        harness.ViewModel.NewDeviceName = "Created Device";
        await AssertBusyFlagLifecycleAsync(
            harness,
            () => harness.ViewModel.IsDevicesBusy,
            () => harness.ViewModel.CreateDeviceCommand.ExecuteAsync(null),
            setGate: tcs => harness.DeviceManager.OnCreateDeviceAsync = (spec, _) => tcs.Task.ContinueWith(_ => spec),
            setThrow: () => harness.DeviceManager.OnCreateDeviceAsync = (_, _) => throw new InvalidOperationException("boom"));

        // 5. IsDevToolsBusy (RunAdbShellCommand)
        await AssertBusyFlagLifecycleAsync(
            harness,
            () => harness.ViewModel.IsDevToolsBusy,
            () => harness.ViewModel.RunAdbShellCommand.ExecuteAsync(null),
            setGate: tcs => harness.AdbService.OnExecuteShellAsync = (_, _, _) => tcs.Task,
            setThrow: () => harness.AdbService.OnExecuteShellAsync = (_, _, _) => throw new InvalidOperationException("boom"));

        // 6. IsCheckingUpdates
        await AssertBusyFlagLifecycleAsync(
            harness,
            () => harness.ViewModel.IsCheckingUpdates,
            () => harness.ViewModel.CheckUpdatesCommand.ExecuteAsync(null),
            setGate: tcs => harness.UpdateService.OnCheckLatestStableVersionAsync = _ => tcs.Task.ContinueWith<string?>(_ => null),
            setThrow: () => harness.UpdateService.OnCheckLatestStableVersionAsync = _ => throw new InvalidOperationException("boom"));

        // 7. IsRefreshingDiagnostics
        await AssertBusyFlagLifecycleAsync(
            harness,
            () => harness.ViewModel.IsRefreshingDiagnostics,
            () => harness.ViewModel.RefreshDiagnosticsCommand.ExecuteAsync(null),
            setGate: tcs => harness.DiagnosticService.OnCollectAsync = _ => tcs.Task.ContinueWith(_ => CreateDiagnostics()),
            setThrow: () => harness.DiagnosticService.OnCollectAsync = _ => throw new InvalidOperationException("boom"));
        harness.DiagnosticService.OnCollectAsync = null;

        // 8. IsSavingSettings
        harness.ViewModel.SdkRootPath = Path.Combine(harness.TempRoot, "Sdk");
        harness.ViewModel.DevicesRootPath = Path.Combine(harness.TempRoot, "Devices");
        harness.ViewModel.SharedFolderPath = Path.Combine(harness.TempRoot, "Shared");
        await AssertBusyFlagLifecycleAsync(
            harness,
            () => harness.ViewModel.IsSavingSettings,
            () => harness.ViewModel.SaveSettingsCommand.ExecuteAsync(null),
            setGate: tcs => harness.ConfigurationService.OnSaveAsync = (_, _) => tcs.Task,
            setThrow: () => harness.ConfigurationService.OnSaveAsync = (_, _) => throw new InvalidOperationException("boom"));

        // 9. IsSideToolsBusy (SendAndroidKeyEventCommand + CaptureScreenshotCommand)
        await AssertBusyFlagLifecycleAsync(
            harness,
            () => harness.ViewModel.IsSideToolsBusy,
            () => harness.ViewModel.SendAndroidKeyEventCommand.ExecuteAsync("3"),
            setGate: tcs => harness.AdbService.OnExecuteShellAsync = (_, _, _) => tcs.Task,
            setThrow: () => harness.AdbService.OnExecuteShellAsync = (_, _, _) => throw new InvalidOperationException("boom"));

        await AssertBusyFlagLifecycleAsync(
            harness,
            () => harness.ViewModel.IsSideToolsBusy && harness.ViewModel.IsDevToolsBusy,
            () => harness.ViewModel.CaptureScreenshotCommand.ExecuteAsync(null),
            setGate: tcs => harness.AdbService.OnCaptureScreenshotAsync = (_, _, _) => tcs.Task,
            setThrow: () => harness.AdbService.OnCaptureScreenshotAsync = (_, _, _) => throw new InvalidOperationException("boom"));
    }

    #endregion

    #region R4: Detached Window, Fullscreen & Side Tools VM State

    [Fact]
    public async Task DetachedWindowCommands_ToggleDetachFullscreenSideTools_AndCleanupOnDeviceExit()
    {
        using var harness = new ViewModelHarness();
        var device = CreateTestDevice("detach_dev", "Detached Test");
        harness.DeviceManager.Devices.Add(device);
        var fakeHwnd = new IntPtr(0xBEEF);
        harness.EmulatorEngine.FakeWindowHandle = fakeHwnd;
        harness.EmulatorEngine.OnStartDeviceAsync = (dev, _) =>
        {
            harness.EmulatorEngine.RunningSerials[dev.Id] = "emulator-5554";
            return Task.FromResult("emulator-5554");
        };

        Assert.False(harness.ViewModel.ToggleDetachEmulatorCommand.CanExecute(null));

        await harness.ViewModel.QuickStartCommand.ExecuteAsync(null);
        Assert.True(harness.ViewModel.IsAndroidRunning);
        Assert.True(harness.ViewModel.ToggleDetachEmulatorCommand.CanExecute(null));

        var detachCount = 0;
        var attachEvents = new List<IntPtr>();
        var detachedFullscreenEvents = new List<bool>();
        harness.ViewModel.DetachEmulatorRequested += (_, _) => detachCount++;
        harness.ViewModel.AttachEmulatorRequested += (_, hwnd) => attachEvents.Add(hwnd);
        harness.ViewModel.DetachedFullscreenToggled += (_, fs) => detachedFullscreenEvents.Add(fs);

        // Detach into separate window
        harness.ViewModel.ToggleDetachEmulatorCommand.Execute(null);
        Assert.True(harness.ViewModel.IsEmulatorDetached);
        Assert.Equal("Dock Inside App", harness.ViewModel.DetachButtonText);
        Assert.Equal(1, detachCount);

        // Toggle Detached Fullscreen
        harness.ViewModel.ToggleDetachedFullscreenCommand.Execute(null);
        Assert.True(harness.ViewModel.IsDetachedFullscreen);
        Assert.Equal("Exit Fullscreen", harness.ViewModel.DetachedFullscreenButtonText);
        Assert.Equal([true], detachedFullscreenEvents);

        // Toggle Detached Side Tools visibility & persist setting
        Assert.True(harness.ViewModel.IsDetachedSideToolsVisible);
        await harness.ViewModel.ToggleDetachedSideToolsCommand.ExecuteAsync(null);
        Assert.False(harness.ViewModel.IsDetachedSideToolsVisible);
        Assert.Equal("Side Tools", harness.ViewModel.DetachedSideToolsButtonText);
        Assert.False(harness.ConfigurationService.Current.IsDetachedSideToolsVisible);
        Assert.True(harness.ConfigurationService.SaveCallCount >= 1);

        // Re-dock resets detached fullscreen and raises AttachEmulatorRequested
        harness.ViewModel.ToggleDetachEmulatorCommand.Execute(null);
        Assert.False(harness.ViewModel.IsEmulatorDetached);
        Assert.False(harness.ViewModel.IsDetachedFullscreen);
        Assert.Equal("Separate Window", harness.ViewModel.DetachButtonText);
        Assert.Equal([true, false], detachedFullscreenEvents);
        Assert.Equal([fakeHwnd], attachEvents);

        // Detach again, then simulate unexpected emulator exit while detached & fullscreen
        harness.ViewModel.ToggleDetachEmulatorCommand.Execute(null);
        harness.ViewModel.ToggleDetachedFullscreenCommand.Execute(null);
        harness.EmulatorEngine.RunningSerials.Remove(device.Id);
        harness.EmulatorEngine.RaiseDeviceExited(device.Id);

        await harness.WaitUntilAsync(() => !harness.ViewModel.IsAndroidRunning);

        Assert.False(harness.ViewModel.IsEmulatorDetached);
        Assert.False(harness.ViewModel.IsDetachedFullscreen);
        Assert.Equal("Separate Window", harness.ViewModel.DetachButtonText);
        Assert.Equal("Fullscreen", harness.ViewModel.DetachedFullscreenButtonText);
    }

    [Fact]
    public async Task ToggleDetachEmulatorCommand_RedocksCleanly_EvenWhenMainWindowHandleReturnsZero()
    {
        using var harness = new ViewModelHarness();
        var device = CreateTestDevice("redock_zero_dev", "Redock Zero Handle");
        harness.DeviceManager.Devices.Add(device);
        harness.EmulatorEngine.FakeWindowHandle = new IntPtr(0xBEEF);
        harness.EmulatorEngine.OnStartDeviceAsync = (dev, _) =>
        {
            harness.EmulatorEngine.RunningSerials[dev.Id] = "emulator-5554";
            return Task.FromResult("emulator-5554");
        };

        await harness.ViewModel.QuickStartCommand.ExecuteAsync(null);
        Assert.True(harness.ViewModel.IsAndroidRunning);

        // Variant A: Detach + enter detached fullscreen, then simulate transient IntPtr.Zero handle while still running
        harness.ViewModel.ToggleDetachEmulatorCommand.Execute(null);
        Assert.True(harness.ViewModel.IsEmulatorDetached);

        harness.ViewModel.ToggleDetachedFullscreenCommand.Execute(null);
        Assert.True(harness.ViewModel.IsDetachedFullscreen);

        var attachEvents = new List<IntPtr>();
        var detachedFullscreenEvents = new List<bool>();
        harness.ViewModel.AttachEmulatorRequested += (_, hwnd) => attachEvents.Add(hwnd);
        harness.ViewModel.DetachedFullscreenToggled += (_, fs) => detachedFullscreenEvents.Add(fs);

        harness.EmulatorEngine.FakeWindowHandle = IntPtr.Zero;
        harness.ViewModel.ToggleDetachEmulatorCommand.Execute(null);

        Assert.Equal([IntPtr.Zero], attachEvents);
        Assert.Equal([false], detachedFullscreenEvents);
        Assert.False(harness.ViewModel.IsEmulatorDetached);
        Assert.False(harness.ViewModel.IsDetachedFullscreen);
        Assert.Equal("Separate Window", harness.ViewModel.DetachButtonText);
        Assert.Equal("Fullscreen", harness.ViewModel.DetachedFullscreenButtonText);
        Assert.True(harness.ViewModel.IsAndroidRunning);

        // Variant B: Detach with valid handle, then stop running + return IntPtr.Zero -> CleanupStoppedSession resets IsAndroidRunning
        harness.EmulatorEngine.FakeWindowHandle = new IntPtr(0xCAFE);
        harness.ViewModel.ToggleDetachEmulatorCommand.Execute(null);
        Assert.True(harness.ViewModel.IsEmulatorDetached);

        harness.EmulatorEngine.RunningSerials.Remove(device.Id);
        harness.EmulatorEngine.FakeWindowHandle = IntPtr.Zero;
        harness.ViewModel.ToggleDetachEmulatorCommand.Execute(null);

        Assert.False(harness.ViewModel.IsEmulatorDetached);
        Assert.False(harness.ViewModel.IsDetachedFullscreen);
        Assert.False(harness.ViewModel.IsAndroidRunning);
        Assert.Equal("Separate Window", harness.ViewModel.DetachButtonText);
        Assert.Equal("Fullscreen", harness.ViewModel.DetachedFullscreenButtonText);
    }

    #endregion

    #region R5: Deep Bug Fixes & Validation

    [Fact]
    public async Task WindowsDiagnosticService_WhpxPrecedence_RequiresWinHvPlatformDll()
    {
        var svc = new WindowsDiagnosticService(NullLogger<WindowsDiagnosticService>.Instance);
        var info = await svc.CollectAsync();

        if (!info.IsWhpxDllPresent)
        {
            Assert.False(info.IsHypervisorPresent);
            Assert.Equal("WHPX Not Available", info.AccelerationStatus);
        }
        else if (info.IsHypervisorPresent)
        {
            Assert.Equal("WHPX Ready", info.AccelerationStatus);
        }
        else
        {
            Assert.Equal("WHPX DLL Present (Hypervisor Inactive)", info.AccelerationStatus);
        }
    }

    [Fact]
    public async Task JsonConfigurationService_RecoversFromCorruptJson_AndCreatesBackup()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "AndroidXYD_CorruptCfg_" + Guid.NewGuid().ToString("N"));
        try
        {
            var configDir = Path.Combine(tempRoot, "Config");
            var dbPath = Path.Combine(tempRoot, "Db", "AndroidXYD.db");
            Directory.CreateDirectory(configDir);
            var settingsPath = Path.Combine(configDir, "settings.json");
            const string corruptPayload = "{ invalid-json ::: [";
            await File.WriteAllTextAsync(settingsPath, corruptPayload);

            var svc = new JsonConfigurationService(NullLogger<JsonConfigurationService>.Instance, configDir, dbPath);
            var loaded = await svc.LoadAsync();

            Assert.NotNull(loaded);
            Assert.Equal(AppThemeMode.Dark, loaded.Theme);
            Assert.True(File.Exists(settingsPath + ".corrupt"));
            Assert.Equal(corruptPayload, await File.ReadAllTextAsync(settingsPath + ".corrupt"));

            // Re-loading the repaired settings.json succeeds cleanly
            var reloaded = await svc.LoadAsync();
            Assert.Equal(AppThemeMode.Dark, reloaded.Theme);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task AvdDeviceManager_SymbolOnlyName_FallsBackToSafeNonEmptyId()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "AndroidXYD_Sanitize_" + Guid.NewGuid().ToString("N"));
        try
        {
            var fakeSdk = Path.Combine(tempRoot, "Sdk");
            var sysImgDir = Path.Combine(fakeSdk, "system-images", "android-37.0", "default", "x86_64");
            Directory.CreateDirectory(Path.Combine(fakeSdk, "platform-tools"));
            Directory.CreateDirectory(sysImgDir);
            await File.WriteAllBytesAsync(Path.Combine(sysImgDir, "system.img"), [0x00]);

            var dbPath = Path.Combine(tempRoot, "Db", "AndroidXYD.db");
            var cfg = new JsonConfigurationService(NullLogger<JsonConfigurationService>.Instance, Path.Combine(tempRoot, "Config"), dbPath);
            var settings = await cfg.LoadAsync();
            settings.SdkPath = fakeSdk;
            settings.DevicesPath = Path.Combine(tempRoot, "Devices");
            await cfg.SaveAsync(settings);

            var sdkManager = new ManagedSdkManager(cfg, NullLogger<ManagedSdkManager>.Instance);
            var deviceManager = new AvdDeviceManager(cfg, sdkManager, NullLogger<AvdDeviceManager>.Instance, dbPath);

            var created = await deviceManager.CreateDeviceAsync(new VirtualDevice(
                Id: string.Empty,
                Name: "!!!@@@###",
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

            Assert.StartsWith("AndroidXYD_", created.Id, StringComparison.Ordinal);
            Assert.False(created.AvdPath.EndsWith($"{Path.DirectorySeparatorChar}.avd", StringComparison.Ordinal));
            Assert.True(File.Exists(Path.Combine(created.AvdPath, "config.ini")));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task AvdSnapshotService_CallsExecuteEmuAsync_NotExecuteShellAsync()
    {
        var cfg = new FakeConfigurationService(Path.GetTempPath());
        var adb = new FakeAdbService();
        var svc = new AvdSnapshotService(cfg, adb, NullLogger<AvdSnapshotService>.Instance);

        await svc.CreateSnapshotAsync("emulator-5554", "snap_one");
        await svc.RestoreSnapshotAsync("emulator-5554", "snap_one");
        await svc.DeleteSnapshotAsync("emulator-5554", "snap_one");

        Assert.Empty(adb.ShellCommands);
        Assert.Equal(
            ["avd snapshot save snap_one", "avd snapshot load snap_one", "avd snapshot delete snap_one"],
            adb.EmuCommands);
    }

    [Fact]
    public async Task MainViewModel_ApplyGpsLocationCommand_CallsExecuteEmuAsync_AndRejectsInvalidCoordinates()
    {
        using var harness = new ViewModelHarness();
        harness.AdbService.ConnectedSerials.Add("emulator-5554");

        // Invalid latitude (> 90) and non-numeric longitude
        harness.ViewModel.GpsLatitude = "95.0";
        harness.ViewModel.GpsLongitude = "abc";
        await harness.ViewModel.ApplyGpsLocationCommand.ExecuteAsync(null);

        Assert.Empty(harness.AdbService.EmuCommands);
        Assert.Contains("valid numeric GPS coordinates", harness.ViewModel.StatusMessage);
        Assert.False(harness.ViewModel.IsDevToolsBusy);
        Assert.False(harness.ViewModel.IsBusy);

        // Valid coordinates -> geo fix <lon> <lat>
        harness.ViewModel.GpsLatitude = "28.6139";
        harness.ViewModel.GpsLongitude = "77.2090";
        await harness.ViewModel.ApplyGpsLocationCommand.ExecuteAsync(null);

        Assert.Empty(harness.AdbService.ShellCommands);
        Assert.Single(harness.AdbService.EmuCommands);
        Assert.Equal("geo fix 77.209 28.6139", harness.AdbService.EmuCommands[0]);
    }

    [Fact]
    public async Task HostGuestClipboardService_ResetsHashesOnDetach_SoSameTextResyncsAfterReattach()
    {
        var adb = new FakeAdbService();
        var pushCount = 0;
        var firstPushObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondPushObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        adb.OnExecuteShellAsync = (_, cmd, _) =>
        {
            if (cmd.StartsWith("cmd clipboard set text", StringComparison.Ordinal))
            {
                var count = Interlocked.Increment(ref pushCount);
                if (count == 1) firstPushObserved.TrySetResult();
                if (count >= 2) secondPushObserved.TrySetResult();
                return Task.FromResult(string.Empty);
            }
            return Task.FromResult(string.Empty);
        };

        using var clipboard = new HostGuestClipboardService(adb, NullLogger<HostGuestClipboardService>.Instance);

        clipboard.AttachDevice("emulator-5554", () => "same-clipboard-text", _ => { });
        await firstPushObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        clipboard.Detach();

        // Re-attach with identical host clipboard text: must push again because Detach reset _lastHostHash
        clipboard.AttachDevice("emulator-5554", () => "same-clipboard-text", _ => { });
        await secondPushObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        clipboard.Detach();

        Assert.True(pushCount >= 2);
    }

    [Fact]
    public void LocalMcpServer_FailedStartOnPortConflictOrInvalidPort_CleansUpCleanly()
    {
        var cfg = new FakeConfigurationService(Path.GetTempPath());
        var adb = new FakeAdbService();
        var engine = new FakeEmulatorEngine();
        var devMgr = new FakeDeviceManager();
        var transfer = new FakeFileTransferService();
        var diag = new FakeDiagnosticService();

        var port = GetFreeLoopbackPort();
        using var server1 = new LocalMcpServer(adb, engine, devMgr, transfer, diag, cfg, NullLogger<LocalMcpServer>.Instance);
        using var server2 = new LocalMcpServer(adb, engine, devMgr, transfer, diag, cfg, NullLogger<LocalMcpServer>.Instance);

        server1.Start(port);
        Assert.True(server1.IsRunning);

        // Port conflict on server2 should throw and leave server2 clean (IsRunning == false)
        Assert.ThrowsAny<Exception>(() => server2.Start(port));
        Assert.False(server2.IsRunning);

        // Invalid port throws ArgumentOutOfRangeException
        Assert.Throws<ArgumentOutOfRangeException>(() => server2.Start(0));
        Assert.False(server2.IsRunning);

        // server2 can still start on a new free port after failed attempt
        var nextPort = GetFreeLoopbackPort();
        server2.Start(nextPort);
        Assert.True(server2.IsRunning);
        server2.Stop();
        Assert.False(server2.IsRunning);
    }

    [Fact]
    public async Task MainViewModel_ValidationAndBounds_CreateDevicePullFileMcpConfigAndTerminalCap()
    {
        using var harness = new ViewModelHarness();
        harness.AdbService.ConnectedSerials.Add("emulator-5554");

        // CreateDevice rejects empty name
        harness.ViewModel.NewDeviceName = "   ";
        await harness.ViewModel.CreateDeviceCommand.ExecuteAsync(null);
        Assert.Equal(0, harness.DeviceManager.CreateCallCount);
        Assert.Contains("empty", harness.ViewModel.CreateDeviceWarning, StringComparison.OrdinalIgnoreCase);

        // CreateDevice rejects <= 0 specs
        harness.ViewModel.NewDeviceName = "Valid Name";
        harness.ViewModel.NewDeviceCpuCores = 0;
        await harness.ViewModel.CreateDeviceCommand.ExecuteAsync(null);
        Assert.Equal(0, harness.DeviceManager.CreateCallCount);
        Assert.Contains("greater than 0", harness.ViewModel.CreateDeviceWarning, StringComparison.OrdinalIgnoreCase);

        // PullFile rejects directory path ending with /
        harness.ViewModel.RemotePullPath = "/sdcard/Download/";
        await harness.ViewModel.PullFileCommand.ExecuteAsync(null);
        Assert.Equal(0, harness.FileTransferService.PullCallCount);
        Assert.Contains("not a directory", harness.ViewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);

        // McpConfigJson tracks McpPort
        harness.ViewModel.McpPort = 4123;
        Assert.Equal("http://127.0.0.1:4123/mcp/", harness.ViewModel.McpEndpointUrl);
        Assert.Contains("http://127.0.0.1:4123/mcp/", harness.ViewModel.McpConfigJson, StringComparison.Ordinal);

        // TerminalOutput stays bounded to MaxLogLines (400) and MaxLogChars (48_000)
        harness.AdbService.OnExecuteShellAsync = (_, _, _) => Task.FromResult(new string('x', 200));
        harness.ViewModel.TerminalCommandInput = "echo test";
        for (int i = 0; i < 420; i++)
        {
            await harness.ViewModel.RunEmbeddedTerminalCommand.ExecuteAsync(null);
        }

        var lineCount = harness.ViewModel.TerminalOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        Assert.True(lineCount <= 400, $"Expected <= 400 lines, got {lineCount}");
        Assert.True(harness.ViewModel.TerminalOutput.Length <= 48_000);
    }

    [Fact]
    public void ThemeService_ApplyTheme_WhenApplicationCurrentIsNull_DoesNotThrow()
    {
        var themeService = new ThemeService();
        themeService.ApplyTheme(AppThemeMode.Light);
        themeService.ApplyTheme(AppThemeMode.Dark);
    }

    #endregion

    #region R1 & R4: Static XAML Regression Guard

    [Fact]
    public void XamlButtonStyles_HaveNoScaleTransformOrScaleAnimations_AndDetachedWindowHasControls()
    {
        var repoRoot = FindRepoRoot();
        Assert.NotNull(repoRoot);

        var xamlPaths = new[]
        {
            Path.Combine(repoRoot!, "src", "DesktopApp", "Themes", "SharedStyles.xaml"),
            Path.Combine(repoRoot!, "src", "DesktopApp", "Views", "MainWindow.xaml"),
            Path.Combine(repoRoot!, "src", "DesktopApp", "Views", "SplashWindow.xaml"),
            Path.Combine(repoRoot!, "src", "DesktopApp", "Views", "DetachedEmulatorWindow.xaml")
        };

        foreach (var path in xamlPaths)
        {
            Assert.True(File.Exists(path), $"Expected XAML file to exist: {path}");
            var doc = XDocument.Load(path);

            // Inspect every Style targeting Button
            var buttonStyles = doc.Descendants()
                .Where(e => e.Name.LocalName == "Style" &&
                            string.Equals((string?)e.Attribute("TargetType"), "Button", StringComparison.Ordinal));

            foreach (var style in buttonStyles)
            {
                var scaleTransforms = style.Descendants()
                    .Where(e => e.Name.LocalName == "ScaleTransform")
                    .ToList();
                Assert.Empty(scaleTransforms);

                var scaleAnimations = style.Descendants()
                    .Where(e => e.Name.LocalName == "DoubleAnimation")
                    .Where(e =>
                    {
                        var prop = e.Attributes().FirstOrDefault(a => a.Name.LocalName == "TargetProperty")?.Value ?? string.Empty;
                        return prop.Contains("ScaleX", StringComparison.OrdinalIgnoreCase) ||
                               prop.Contains("ScaleY", StringComparison.OrdinalIgnoreCase) ||
                               prop.Contains("RenderTransform", StringComparison.OrdinalIgnoreCase);
                    })
                    .ToList();
                Assert.Empty(scaleAnimations);

                var mouseEnterLeaveTriggers = style.Descendants()
                    .Where(e => e.Name.LocalName == "EventTrigger")
                    .Where(e =>
                    {
                        var evt = (string?)e.Attribute("RoutedEvent") ?? string.Empty;
                        return evt is "MouseEnter" or "MouseLeave";
                    })
                    .ToList();
                Assert.Empty(mouseEnterLeaveTriggers);
            }
        }

        // Verify DetachedEmulatorWindow.xaml exposes mobile fullscreen & Side Tools controls
        var detachedContent = File.ReadAllText(Path.Combine(repoRoot!, "src", "DesktopApp", "Views", "DetachedEmulatorWindow.xaml"));
        Assert.Contains("ToggleDetachedFullscreenCommand", detachedContent, StringComparison.Ordinal);
        Assert.Contains("ToggleDetachedSideToolsCommand", detachedContent, StringComparison.Ordinal);
        Assert.Contains("ToggleDetachEmulatorCommand", detachedContent, StringComparison.Ordinal);
        Assert.Contains("IsDetachedSideToolsVisible", detachedContent, StringComparison.Ordinal);
        Assert.Contains("DetachedEmulatorHostControl", detachedContent, StringComparison.Ordinal);
    }

    #endregion

    #region Helpers & Fakes

    private static string? FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AndroidXYD.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        return null;
    }

    private static int GetFreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static VirtualDevice CreateTestDevice(string id, string name) => new(
        Id: id,
        Name: name,
        ProfileName: "Phone (1080x2400)",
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
        AvdPath: Path.Combine(Path.GetTempPath(), $"{id}.avd"),
        State: DeviceState.Stopped,
        CreatedAtUtc: DateTimeOffset.UtcNow,
        LastStartedAtUtc: null);

    private static SystemDiagnosticsInfo CreateDiagnostics() => new(
        OperatingSystem: "Windows 11",
        Is64BitOs: true,
        CpuVendor: "x86_64",
        LogicalProcessorCount: 8,
        TotalMemoryMb: 16384,
        IsHypervisorPresent: true,
        IsWhpxDllPresent: true,
        AccelerationStatus: "WHPX Ready",
        DiagnosticSummary: "OK");

    private static async Task AssertBusyFlagLifecycleAsync(
        ViewModelHarness harness,
        Func<bool> getFlag,
        Func<Task> invokeCommand,
        Action<TaskCompletionSource<string>> setGate,
        Action setThrow)
    {
        // Success path with deterministic gate
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        setGate(gate);

        var runTask = invokeCommand();
        await harness.WaitUntilAsync(getFlag);
        Assert.True(getFlag());
        Assert.True(harness.ViewModel.IsBusy);

        gate.SetResult("ok");
        await runTask;

        Assert.False(getFlag());
        Assert.False(harness.ViewModel.IsBusy);

        // Exception path clears flag in finally
        setThrow();
        await invokeCommand();

        Assert.False(getFlag());
        Assert.False(harness.ViewModel.IsBusy);
    }

    private sealed class ViewModelHarness : IDisposable
    {
        public string TempRoot { get; }
        public FakeDiagnosticService DiagnosticService { get; }
        public FakeConfigurationService ConfigurationService { get; }
        public FakeSdkManager SdkManager { get; }
        public FakeEmulatorEngine EmulatorEngine { get; }
        public FakeAdbService AdbService { get; }
        public FakeDeviceManager DeviceManager { get; }
        public FakeFileTransferService FileTransferService { get; }
        public HostGuestClipboardService ClipboardService { get; }
        public AvdSnapshotService SnapshotService { get; }
        public FakeUpdateService UpdateService { get; }
        public LocalMcpServer McpServer { get; }
        public ThemeService ThemeService { get; }
        public MainViewModel ViewModel { get; }

        public ViewModelHarness()
        {
            TempRoot = Path.Combine(Path.GetTempPath(), "AndroidXYD_VMTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(TempRoot);

            DiagnosticService = new FakeDiagnosticService();
            ConfigurationService = new FakeConfigurationService(TempRoot);
            SdkManager = new FakeSdkManager(TempRoot);
            EmulatorEngine = new FakeEmulatorEngine();
            AdbService = new FakeAdbService();
            DeviceManager = new FakeDeviceManager();
            FileTransferService = new FakeFileTransferService();
            ClipboardService = new HostGuestClipboardService(AdbService, NullLogger<HostGuestClipboardService>.Instance);
            SnapshotService = new AvdSnapshotService(ConfigurationService, AdbService, NullLogger<AvdSnapshotService>.Instance);
            UpdateService = new FakeUpdateService();
            McpServer = new LocalMcpServer(
                AdbService, EmulatorEngine, DeviceManager, FileTransferService,
                DiagnosticService, ConfigurationService, NullLogger<LocalMcpServer>.Instance);
            ThemeService = new ThemeService();

            ViewModel = new MainViewModel(
                DiagnosticService,
                ConfigurationService,
                SdkManager,
                EmulatorEngine,
                AdbService,
                DeviceManager,
                FileTransferService,
                ClipboardService,
                SnapshotService,
                UpdateService,
                McpServer,
                ThemeService,
                NullLogger<MainViewModel>.Instance);
        }

        public async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
        {
            var deadline = Environment.TickCount64 + timeoutMs;
            while (!condition())
            {
                if (Environment.TickCount64 > deadline)
                {
                    throw new TimeoutException("Condition was not satisfied within timeout.");
                }
                await Task.Delay(10);
            }
        }

        public void Dispose()
        {
            McpServer.Dispose();
            ClipboardService.Dispose();
            if (Directory.Exists(TempRoot))
            {
                try { Directory.Delete(TempRoot, recursive: true); } catch { }
            }
        }
    }

    private sealed class FakeDiagnosticService : IDiagnosticService
    {
        public Func<CancellationToken, Task<SystemDiagnosticsInfo>>? OnCollectAsync { get; set; }

        public Task<SystemDiagnosticsInfo> CollectAsync(CancellationToken cancellationToken = default) =>
            OnCollectAsync is not null ? OnCollectAsync(cancellationToken) : Task.FromResult(CreateDiagnostics());
    }

    private sealed class FakeConfigurationService : IConfigurationService
    {
        public AppSettings Current { get; private set; }
        public int SaveCallCount { get; private set; }
        public event EventHandler<AppSettings>? SettingsChanged;
        public Func<AppSettings, CancellationToken, Task>? OnSaveAsync { get; set; }

        public FakeConfigurationService(string root)
        {
            Current = new AppSettings
            {
                SdkPath = Path.Combine(root, "Sdk"),
                DevicesPath = Path.Combine(root, "Devices"),
                SharedFolderPath = Path.Combine(root, "Shared"),
                ExportsPath = Path.Combine(root, "Exports")
            };
        }

        public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);

        public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
        {
            SaveCallCount++;
            Current = settings;
            if (OnSaveAsync is not null)
            {
                await OnSaveAsync(settings, cancellationToken);
            }
            SettingsChanged?.Invoke(this, settings);
        }

        public Task ResetToDefaultsAsync(CancellationToken cancellationToken = default)
        {
            Current = new AppSettings();
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSdkManager : ISdkManager
    {
        private readonly string _root;
        public FakeSdkManager(string root) => _root = Path.Combine(root, "Sdk");
        public string GetSdkRoot() => _root;
        public Task<IReadOnlyList<SdkComponentInfo>> GetInstalledComponentsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SdkComponentInfo>>(Array.Empty<SdkComponentInfo>());
        public Task<IReadOnlyList<SystemImageInfo>> GetAvailableSystemImagesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SystemImageInfo>>(Array.Empty<SystemImageInfo>());
        public Task<bool> ValidateSdkInstallationAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<IReadOnlyList<string>> GetMissingRequiredComponentsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<bool> TryProvisionFromBundledPayloadAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
        public Task<bool> InstallSdkOnlineAsync(string targetSdkRoot, IProgress<(double Percent, string Status)>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class FakeEmulatorEngine : IEmulatorEngine
    {
        public Dictionary<string, string> RunningSerials { get; } = new(StringComparer.OrdinalIgnoreCase);
        public IntPtr FakeWindowHandle { get; set; } = IntPtr.Zero;
        public Func<VirtualDevice, CancellationToken, Task<string>>? OnStartDeviceAsync { get; set; }
        public Func<string, CancellationToken, Task>? OnStopDeviceAsync { get; set; }
        public event EventHandler<string>? DeviceExited;

        public void RaiseDeviceExited(string deviceId) => DeviceExited?.Invoke(this, deviceId);
        public Task<bool> IsEngineAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<string?> GetEngineVersionAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>("35.3.0");
        public Task<IReadOnlySet<string>> GetSupportedFlagsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
        public bool IsDeviceRunning(string deviceId) => RunningSerials.ContainsKey(deviceId);
        public string? GetRunningSerial(string deviceId) => RunningSerials.TryGetValue(deviceId, out var s) ? s : null;
        public IntPtr GetMainWindowHandle(string deviceId) => IsDeviceRunning(deviceId) ? FakeWindowHandle : IntPtr.Zero;
        public Task<IntPtr> WaitForMainWindowHandleAsync(string deviceId, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(GetMainWindowHandle(deviceId));
        }

        public async Task<string> StartDeviceAsync(VirtualDevice device, bool coldBoot = false, bool headless = false, CancellationToken cancellationToken = default)
        {
            if (OnStartDeviceAsync is not null)
            {
                return await OnStartDeviceAsync(device, cancellationToken);
            }
            RunningSerials[device.Id] = "emulator-5554";
            return "emulator-5554";
        }

        public async Task StopDeviceAsync(string deviceId, CancellationToken cancellationToken = default)
        {
            if (OnStopDeviceAsync is not null)
            {
                await OnStopDeviceAsync(deviceId, cancellationToken);
                return;
            }
            RunningSerials.Remove(deviceId);
        }
    }

    private sealed class FakeAdbService : IAdbService
    {
        public List<string> ConnectedSerials { get; } = new();
        public List<string> ShellCommands { get; } = new();
        public List<string> EmuCommands { get; } = new();

        public Func<string, TimeSpan, CancellationToken, Task<bool>>? OnWaitForBootCompletedAsync { get; set; }
        public Func<string, string, CancellationToken, Task<string>>? OnExecuteShellAsync { get; set; }
        public Func<string, string, CancellationToken, Task<string>>? OnExecuteEmuAsync { get; set; }
        public Func<string, CancellationToken, Task<IReadOnlyList<string>>>? OnListPackagesAsync { get; set; }
        public Func<string, string, CancellationToken, Task>? OnUninstallPackageAsync { get; set; }
        public Func<string, string, CancellationToken, Task>? OnCaptureScreenshotAsync { get; set; }

        public Task<bool> IsAdbAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task StartServerAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopServerAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<string>> GetConnectedSerialsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(ConnectedSerials.ToList());

        public Task<bool> WaitForBootCompletedAsync(string serial, TimeSpan timeout, CancellationToken cancellationToken = default) =>
            OnWaitForBootCompletedAsync is not null
                ? OnWaitForBootCompletedAsync(serial, timeout, cancellationToken)
                : Task.FromResult(true);

        public Task<string> ExecuteShellAsync(string serial, string command, CancellationToken cancellationToken = default)
        {
            ShellCommands.Add(command);
            return OnExecuteShellAsync is not null
                ? OnExecuteShellAsync(serial, command, cancellationToken)
                : Task.FromResult(string.Empty);
        }

        public Task<string> ExecuteEmuAsync(string serial, string command, CancellationToken cancellationToken = default)
        {
            EmuCommands.Add(command);
            return OnExecuteEmuAsync is not null
                ? OnExecuteEmuAsync(serial, command, cancellationToken)
                : Task.FromResult("OK");
        }

        public Task InstallApkAsync(string serial, string apkPath, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task UninstallPackageAsync(string serial, string packageName, CancellationToken cancellationToken = default) =>
            OnUninstallPackageAsync is not null
                ? OnUninstallPackageAsync(serial, packageName, cancellationToken)
                : Task.CompletedTask;

        public Task<IReadOnlyList<string>> ListPackagesAsync(string serial, CancellationToken cancellationToken = default) =>
            OnListPackagesAsync is not null
                ? OnListPackagesAsync(serial, cancellationToken)
                : Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task CaptureScreenshotAsync(string serial, string localOutputPath, CancellationToken cancellationToken = default) =>
            OnCaptureScreenshotAsync is not null
                ? OnCaptureScreenshotAsync(serial, localOutputPath, cancellationToken)
                : Task.CompletedTask;
    }

    private sealed class FakeDeviceManager : IDeviceManager
    {
        public List<VirtualDevice> Devices { get; } = new();
        public int CreateCallCount { get; private set; }
        public Func<VirtualDevice, CancellationToken, Task<VirtualDevice>>? OnCreateDeviceAsync { get; set; }

        public Task<IReadOnlyList<VirtualDevice>> GetDevicesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VirtualDevice>>(Devices.ToList());

        public Task<VirtualDevice> EnsureDefaultDeviceAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Devices.FirstOrDefault() ?? CreateTestDevice("default_avd", "Android XYD Pixel"));

        public async Task<VirtualDevice> CreateDeviceAsync(VirtualDevice specification, CancellationToken cancellationToken = default)
        {
            CreateCallCount++;
            if (OnCreateDeviceAsync is not null)
            {
                return await OnCreateDeviceAsync(specification, cancellationToken);
            }
            Devices.Add(specification);
            return specification;
        }

        public Task<VirtualDevice> CloneDeviceAsync(string sourceDeviceId, string newName, CancellationToken cancellationToken = default)
        {
            var clone = CreateTestDevice($"{sourceDeviceId}_copy", newName);
            Devices.Add(clone);
            return Task.FromResult(clone);
        }

        public Task DeleteDeviceAsync(string deviceId, CancellationToken cancellationToken = default)
        {
            Devices.RemoveAll(d => d.Id.Equals(deviceId, StringComparison.OrdinalIgnoreCase));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeFileTransferService : IFileTransferService
    {
        public int PullCallCount { get; private set; }
        public Func<string, string, string, IProgress<double>?, CancellationToken, Task>? OnPushFileAsync { get; set; }
        public Func<string, string, string, IProgress<double>?, CancellationToken, Task>? OnPullFileAsync { get; set; }

        public Task PushFileAsync(string serial, string localPath, string remotePath, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
            OnPushFileAsync is not null
                ? OnPushFileAsync(serial, localPath, remotePath, progress, cancellationToken)
                : Task.CompletedTask;

        public Task PullFileAsync(string serial, string remotePath, string localPath, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        {
            PullCallCount++;
            return OnPullFileAsync is not null
                ? OnPullFileAsync(serial, remotePath, localPath, progress, cancellationToken)
                : Task.CompletedTask;
        }
    }

    private sealed class FakeUpdateService : IUpdateService
    {
        public Func<CancellationToken, Task<string?>>? OnCheckLatestStableVersionAsync { get; set; }
        public Task<string?> CheckLatestStableVersionAsync(CancellationToken cancellationToken = default) =>
            OnCheckLatestStableVersionAsync is not null
                ? OnCheckLatestStableVersionAsync(cancellationToken)
                : Task.FromResult<string?>(null);
    }

    #endregion
}
