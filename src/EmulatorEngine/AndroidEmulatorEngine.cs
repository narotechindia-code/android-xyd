using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using AndroidXYD.SharedContracts.Models;
using AndroidXYD.SharedContracts.Services;
using Microsoft.Extensions.Logging;

namespace AndroidXYD.EmulatorEngine;

public sealed partial class AndroidEmulatorEngine : IEmulatorEngine
{
    private readonly ISdkManager _sdkManager;
    private readonly IConfigurationService _configurationService;
    private readonly IAdbService _adbService;
    private readonly ILogger<AndroidEmulatorEngine> _logger;

    private readonly ConcurrentDictionary<string, RunningSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlySet<string>? _cachedSupportedFlags;

    public event EventHandler<string>? DeviceExited;

    public AndroidEmulatorEngine(
        ISdkManager sdkManager,
        IConfigurationService configurationService,
        IAdbService adbService,
        ILogger<AndroidEmulatorEngine> logger)
    {
        _sdkManager = sdkManager;
        _configurationService = configurationService;
        _adbService = adbService;
        _logger = logger;
    }

    private string GetEmulatorPath() => Path.Combine(_sdkManager.GetSdkRoot(), "emulator", "emulator.exe");

    public Task<bool> IsEngineAvailableAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(File.Exists(GetEmulatorPath()));
    }

    public async Task<string?> GetEngineVersionAsync(CancellationToken cancellationToken = default)
    {
        var exe = GetEmulatorPath();
        if (!File.Exists(exe)) return null;

        var (_, stdout, _) = await RunEmulatorQueryAsync(exe, "-version", cancellationToken);
        return stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(l => l.Contains("version", StringComparison.OrdinalIgnoreCase) || char.IsDigit(l.FirstOrDefault()));
    }

    public async Task<IReadOnlySet<string>> GetSupportedFlagsAsync(CancellationToken cancellationToken = default)
    {
        if (_cachedSupportedFlags is not null)
        {
            return _cachedSupportedFlags;
        }

        var exe = GetEmulatorPath();
        if (!File.Exists(exe))
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        var (_, stdout, _) = await RunEmulatorQueryAsync(exe, "-help", cancellationToken);
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in FlagRegex().Matches(stdout))
        {
            flags.Add(match.Value);
        }

        _cachedSupportedFlags = flags;
        _logger.LogInformation("Detected {Count} supported flags from emulator.exe", flags.Count);
        return flags;
    }

    public bool IsDeviceRunning(string deviceId)
    {
        if (_sessions.TryGetValue(deviceId, out var session))
        {
            if (session.QemuProcess is not null)
            {
                try { return !session.QemuProcess.HasExited; } catch { }
            }
            if (FindEmulatorWindowByPort(session.ConsolePort, deviceId) != IntPtr.Zero)
            {
                return true;
            }
            try { return session.LauncherProcess is not null && !session.LauncherProcess.HasExited; } catch { }
        }
        return false;
    }

    public string? GetRunningSerial(string deviceId) =>
        IsDeviceRunning(deviceId) && _sessions.TryGetValue(deviceId, out var session) ? session.Serial : null;

    public IntPtr GetMainWindowHandle(string deviceId)
    {
        if (_sessions.TryGetValue(deviceId, out var session))
        {
            var found = FindEmulatorWindowByPort(session.ConsolePort, deviceId);
            if (found != IntPtr.Zero) return found;
        }

        // Scan running emulator windows matching this exact device ID (no hardcoded 5554 fallback)
        return FindEmulatorWindowByPort(null, deviceId);
    }

    public async Task<IntPtr> WaitForMainWindowHandleAsync(string deviceId, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
        {
            var hwnd = GetMainWindowHandle(deviceId);
            if (hwnd != IntPtr.Zero)
            {
                AttachQemuProcessToSession(deviceId, hwnd);
                return hwnd;
            }
            await Task.Delay(250, cancellationToken);
        }
        return IntPtr.Zero;
    }

    public async Task<string> StartDeviceAsync(VirtualDevice device, bool coldBoot = false, bool headless = false, CancellationToken cancellationToken = default)
    {
        if (IsDeviceRunning(device.Id))
        {
            return _sessions[device.Id].Serial;
        }

        // Adopt already-running external/orphaned emulator instance if present in ADB and not owned by another session
        var existingSerials = await _adbService.GetConnectedSerialsAsync(cancellationToken);
        var ownedSerials = _sessions.Values.Select(s => s.Serial).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var existingEmu in existingSerials)
        {
            if (!existingEmu.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase) ||
                ownedSerials.Contains(existingEmu) ||
                !int.TryParse(existingEmu["emulator-".Length..], out var existingPort))
            {
                continue;
            }

            var portHwnd = FindEmulatorWindowByExactPort(existingPort, out var windowTitle);
            if (portHwnd != IntPtr.Zero && !IsWindowTitleForDevice(windowTitle, device.Id))
            {
                continue;
            }

            if (portHwnd == IntPtr.Zero)
            {
                try
                {
                    var avdNameOutput = await _adbService.ExecuteEmuAsync(existingEmu, "avd name", cancellationToken);
                    var avdName = avdNameOutput
                        .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .FirstOrDefault(l => !l.Equals("OK", StringComparison.OrdinalIgnoreCase));
                    if (!string.IsNullOrWhiteSpace(avdName) &&
                        !avdName.Equals(device.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex, "Could not verify AVD name for orphaned emulator {Serial}", existingEmu);
                }
            }

            var existingHwnd = portHwnd != IntPtr.Zero ? portHwnd : FindEmulatorWindowByPort(existingPort, device.Id);
            var adopted = new RunningSession(device.Id, existingEmu, existingPort, null);
            _sessions[device.Id] = adopted;
            if (existingHwnd != IntPtr.Zero)
            {
                AttachQemuProcessToSession(device.Id, existingHwnd);
            }
            _logger.LogInformation("Adopted running emulator session {Serial} for {DeviceId}", existingEmu, device.Id);
            return existingEmu;
        }

        var emulatorExe = GetEmulatorPath();
        if (!File.Exists(emulatorExe))
        {
            throw new FileNotFoundException("Bundled emulator.exe not found.", emulatorExe);
        }

        await _adbService.StartServerAsync(cancellationToken);

        var supportedFlags = await GetSupportedFlagsAsync(cancellationToken);
        var port = AllocateConsolePort();
        var serial = $"emulator-{port}";

        var args = new List<string> { "-avd", $"\"{device.Id}\"" };
        if (supportedFlags.Contains("-port")) args.AddRange(["-port", port.ToString()]);
        if (supportedFlags.Contains("-gpu") && !string.IsNullOrWhiteSpace(device.GraphicsRenderer))
            args.AddRange(["-gpu", device.GraphicsRenderer]);
        if (supportedFlags.Contains("-cores") && device.CpuCores > 0)
            args.AddRange(["-cores", device.CpuCores.ToString()]);
        if (supportedFlags.Contains("-memory") && device.RamMb > 0)
            args.AddRange(["-memory", device.RamMb.ToString()]);
        if (coldBoot && supportedFlags.Contains("-no-snapshot-load"))
            args.Add("-no-snapshot-load");
        if (headless && supportedFlags.Contains("-no-window"))
            args.Add("-no-window");
        if (supportedFlags.Contains("-feature"))
            args.AddRange(["-feature", "WindowsHypervisorPlatform"]);

        var sdkRoot = _sdkManager.GetSdkRoot();
        var avdHome = _configurationService.Current.DevicesPath;
        Directory.CreateDirectory(avdHome);

        var startInfo = new ProcessStartInfo
        {
            FileName = emulatorExe,
            Arguments = string.Join(' ', args),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        startInfo.Environment["ANDROID_SDK_ROOT"] = sdkRoot;
        startInfo.Environment["ANDROID_HOME"] = sdkRoot;
        startInfo.Environment["ANDROID_AVD_HOME"] = avdHome;

        _logger.LogInformation("Starting Android XYD emulator for {DeviceName} ({Serial}) with args: {Args}",
            device.Name, serial, startInfo.Arguments);

        var launcher = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to launch emulator process.");

        var outputBuffer = new StringBuilder();
        launcher.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                lock (outputBuffer) { outputBuffer.AppendLine(e.Data); }
            }
        };
        launcher.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                lock (outputBuffer) { outputBuffer.AppendLine(e.Data); }
            }
        };
        launcher.BeginOutputReadLine();
        launcher.BeginErrorReadLine();

        var session = new RunningSession(device.Id, serial, port, launcher);
        _sessions[device.Id] = session;

        // Wait briefly to detect immediate launcher failure vs detached QEMU handoff
        _ = Task.Run(async () =>
        {
            try
            {
                await launcher.WaitForExitAsync();
                // emulator.exe launcher exited; wait up to 8s to bind the spawned qemu-system-x86_64.exe process
                for (int i = 0; i < 32; i++)
                {
                    if (headless)
                    {
                        var serials = await _adbService.GetConnectedSerialsAsync();
                        if (serials.Contains(serial, StringComparer.OrdinalIgnoreCase))
                        {
                            var qemu = Process.GetProcessesByName("qemu-system-x86_64").FirstOrDefault();
                            if (qemu is not null)
                            {
                                BindQemuProcess(device.Id, session, qemu);
                                return;
                            }
                        }
                    }
                    else
                    {
                        var hwnd = FindEmulatorWindowByPort(port, device.Id);
                        if (hwnd != IntPtr.Zero)
                        {
                            AttachQemuProcessToSession(device.Id, hwnd);
                            return;
                        }
                    }
                    await Task.Delay(250);
                }

                // If no QEMU window/serial appeared and launcher exited with non-zero, clean up
                var adbSerials = await _adbService.GetConnectedSerialsAsync();
                if (!adbSerials.Contains(serial, StringComparer.OrdinalIgnoreCase) &&
                    FindEmulatorWindowByPort(port, device.Id) == IntPtr.Zero)
                {
                    _sessions.TryRemove(device.Id, out _);
                    string capturedOutput;
                    lock (outputBuffer) { capturedOutput = outputBuffer.ToString(); }
                    _logger.LogWarning("Emulator exited early for {DeviceId}. Output: {Err}", device.Id, capturedOutput);
                    DeviceExited?.Invoke(this, device.Id);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error monitoring emulator launcher for {DeviceId}", device.Id);
            }
        });

        return serial;
    }

    public async Task StopDeviceAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        if (!_sessions.TryRemove(deviceId, out var session))
        {
            // Also try killing any orphaned emulator-5554 gracefully so userdata flushes
            try
            {
                var serials = await _adbService.GetConnectedSerialsAsync(cancellationToken);
                foreach (var s in serials.Where(x => x.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase)))
                {
                    await RunAdbRawAsync(s, "emu kill", cancellationToken);
                }
            }
            catch { }
            return;
        }

        session.IsStopping = true;

        try
        {
            // Graceful `adb emu kill` flushes userdata-qemu.img.qcow2 & Quickboot snapshot
            await RunAdbRawAsync(session.Serial, "emu kill", cancellationToken);

            var targetProc = session.QemuProcess ?? session.LauncherProcess;
            if (targetProc is not null)
            {
                bool hasExited = true;
                try { hasExited = targetProc.HasExited; } catch { }
                if (!hasExited)
                {
                    using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    waitCts.CancelAfter(TimeSpan.FromSeconds(8));
                    try
                    {
                        await targetProc.WaitForExitAsync(waitCts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        try
                        {
                            if (!targetProc.HasExited) targetProc.Kill(entireProcessTree: true);
                        }
                        catch { }
                    }
                    catch { }
                }
            }
        }
        finally
        {
            session.QemuProcess?.Dispose();
            session.LauncherProcess?.Dispose();
        }
    }

    private void AttachQemuProcessToSession(string deviceId, IntPtr hwnd)
    {
        if (!_sessions.TryGetValue(deviceId, out var session) || session.QemuProcess is not null)
        {
            return;
        }

        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return;

        try
        {
            var qemu = Process.GetProcessById((int)pid);
            BindQemuProcess(deviceId, session, qemu);
        }
        catch { }
    }

    private void BindQemuProcess(string deviceId, RunningSession session, Process qemu)
    {
        if (session.QemuProcess is not null) return;
        session.QemuProcess = qemu;

        int exitHandled = 0;
        void HandleQemuExit()
        {
            if (Interlocked.Exchange(ref exitHandled, 1) != 0)
            {
                return;
            }
            if (session.IsStopping)
            {
                return;
            }
            _sessions.TryRemove(deviceId, out _);
            _logger.LogInformation("QEMU emulator process exited for {DeviceId} ({Serial})", deviceId, session.Serial);
            DeviceExited?.Invoke(this, deviceId);
        }

        qemu.Exited += (_, _) => HandleQemuExit();
        try
        {
            qemu.EnableRaisingEvents = true;
            if (qemu.HasExited)
            {
                HandleQemuExit();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            HandleQemuExit();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Unable to monitor QEMU process exit state for {DeviceId}", deviceId);
        }
    }

    private async Task RunAdbRawAsync(string serial, string command, CancellationToken cancellationToken)
    {
        var adbPath = Path.Combine(_sdkManager.GetSdkRoot(), "platform-tools", "adb.exe");
        if (!File.Exists(adbPath)) return;

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = adbPath,
                Arguments = $"-s {serial} {command}",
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
            await Task.WhenAll(stdoutTask, stderrTask);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            throw;
        }
    }

    private int AllocateConsolePort()
    {
        var usedPorts = _sessions.Values.Select(s => s.ConsolePort).ToHashSet();
        for (int port = 5554; port <= 5584; port += 2)
        {
            if (!usedPorts.Contains(port)) return port;
        }
        return 5554;
    }

    private static IntPtr FindEmulatorWindowByPort(int? port, string deviceId)
    {
        IntPtr portMatch = IntPtr.Zero;
        IntPtr deviceMatch = IntPtr.Zero;
        var portSuffix = port.HasValue ? $":{port.Value}" : null;

        EnumWindows((hwnd, lParam) =>
        {
            if (!IsWindowVisible(hwnd)) return true;

            var sb = new StringBuilder(256);
            int len = GetWindowText(hwnd, sb, sb.Capacity);
            if (len <= 0) return true;

            var title = sb.ToString();
            if (!title.StartsWith("Android Emulator -", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (portSuffix is not null && title.EndsWith(portSuffix, StringComparison.OrdinalIgnoreCase))
            {
                portMatch = hwnd;
                return false;
            }

            if (deviceMatch == IntPtr.Zero && IsWindowTitleForDevice(title, deviceId))
            {
                deviceMatch = hwnd;
            }

            return true;
        }, IntPtr.Zero);

        return portMatch != IntPtr.Zero ? portMatch : deviceMatch;
    }

    private static IntPtr FindEmulatorWindowByExactPort(int port, out string matchedTitle)
    {
        IntPtr match = IntPtr.Zero;
        string foundTitle = string.Empty;
        var portSuffix = $":{port}";

        EnumWindows((hwnd, lParam) =>
        {
            if (!IsWindowVisible(hwnd)) return true;

            var sb = new StringBuilder(256);
            int len = GetWindowText(hwnd, sb, sb.Capacity);
            if (len <= 0) return true;

            var title = sb.ToString();
            if (title.StartsWith("Android Emulator -", StringComparison.OrdinalIgnoreCase) &&
                title.EndsWith(portSuffix, StringComparison.OrdinalIgnoreCase))
            {
                match = hwnd;
                foundTitle = title;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        matchedTitle = foundTitle;
        return match;
    }

    private static bool IsWindowTitleForDevice(string title, string deviceId)
    {
        const string prefix = "Android Emulator -";
        if (!title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var remainder = title[prefix.Length..].Trim();
        var colonIdx = remainder.LastIndexOf(':');
        if (colonIdx > 0 && int.TryParse(remainder[(colonIdx + 1)..], out _))
        {
            remainder = remainder[..colonIdx].Trim();
        }

        return remainder.Equals(deviceId, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunEmulatorQueryAsync(
        string exe, string arguments, CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = exe,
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
        await process.WaitForExitAsync(cancellationToken);
        return (process.ExitCode, await stdoutTask, await stderrTask);
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [GeneratedRegex(@"-[a-zA-Z0-9][a-zA-Z0-9-]*")]
    private static partial Regex FlagRegex();

    private sealed class RunningSession(string deviceId, string serial, int consolePort, Process? launcherProcess)
    {
        public string DeviceId { get; } = deviceId;
        public string Serial { get; } = serial;
        public int ConsolePort { get; } = consolePort;
        public Process? LauncherProcess { get; } = launcherProcess;
        public Process? QemuProcess { get; set; }
        public volatile bool IsStopping;
    }
}
