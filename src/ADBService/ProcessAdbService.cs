using System.Diagnostics;
using AndroidXYD.SharedContracts.Services;
using Microsoft.Extensions.Logging;

namespace AndroidXYD.ADBService;

public sealed class ProcessAdbService : IAdbService
{
    private readonly ISdkManager _sdkManager;
    private readonly ILogger<ProcessAdbService> _logger;

    public ProcessAdbService(ISdkManager sdkManager, ILogger<ProcessAdbService> logger)
    {
        _sdkManager = sdkManager;
        _logger = logger;
    }

    private string GetAdbPath() => Path.Combine(_sdkManager.GetSdkRoot(), "platform-tools", "adb.exe");

    public Task<bool> IsAdbAvailableAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(File.Exists(GetAdbPath()));
    }

    public async Task StartServerAsync(CancellationToken cancellationToken = default)
    {
        var adbPath = EnsureAdbExists();
        await RunAdbAsync(adbPath, "start-server", cancellationToken);
    }

    public async Task StopServerAsync(CancellationToken cancellationToken = default)
    {
        var adbPath = GetAdbPath();
        if (!File.Exists(adbPath)) return;
        await RunAdbAsync(adbPath, "kill-server", cancellationToken);
    }

    public async Task<IReadOnlyList<string>> GetConnectedSerialsAsync(CancellationToken cancellationToken = default)
    {
        var adbPath = GetAdbPath();
        if (!File.Exists(adbPath))
        {
            return Array.Empty<string>();
        }

        var (exitCode, stdout, _) = await RunAdbAsync(adbPath, "devices", cancellationToken);
        if (exitCode != 0)
        {
            return Array.Empty<string>();
        }

        var serials = new List<string>();
        foreach (var line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var parts = line.Split('\t', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[1].Equals("device", StringComparison.OrdinalIgnoreCase))
            {
                serials.Add(parts[0]);
            }
        }
        return serials;
    }

    public async Task<bool> WaitForBootCompletedAsync(string serial, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
        {
            try
            {
                var serials = await GetConnectedSerialsAsync(cancellationToken);
                if (serials.Contains(serial, StringComparer.OrdinalIgnoreCase))
                {
                    var bootProp = await ExecuteShellAsync(serial, "getprop sys.boot_completed", cancellationToken);
                    if (bootProp.Trim() == "1")
                    {
                        _logger.LogInformation("Device {Serial} reported sys.boot_completed=1", serial);
                        return true;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Waiting for boot completion on {Serial}", serial);
            }

            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }

        return false;
    }

    public async Task<string> ExecuteShellAsync(string serial, string command, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        var adbPath = EnsureAdbExists();
        var (_, stdout, _) = await RunAdbAsync(adbPath, $"-s {serial} shell {command}", cancellationToken);
        return stdout;
    }

    public async Task<string> ExecuteEmuAsync(string serial, string command, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        var adbPath = EnsureAdbExists();
        var (exitCode, stdout, stderr) = await RunAdbAsync(adbPath, $"-s {serial} emu {command}", cancellationToken);
        if (exitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            throw new InvalidOperationException($"ADB emu command failed: {detail}".Trim());
        }
        return stdout;
    }

    public async Task InstallApkAsync(string serial, string apkPath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(apkPath))
        {
            throw new FileNotFoundException("APK file not found.", apkPath);
        }

        var adbPath = EnsureAdbExists();
        var (exitCode, stdout, stderr) = await RunAdbAsync(adbPath, $"-s {serial} install -r \"{apkPath}\"", cancellationToken);
        if (exitCode != 0 || !stdout.Contains("Success", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"APK install failed: {stderr} {stdout}".Trim());
        }
    }

    public async Task UninstallPackageAsync(string serial, string packageName, CancellationToken cancellationToken = default)
    {
        var adbPath = EnsureAdbExists();
        var (exitCode, stdout, stderr) = await RunAdbAsync(adbPath, $"-s {serial} uninstall \"{packageName}\"", cancellationToken);
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"Uninstall failed: {stderr} {stdout}".Trim());
        }
    }

    public async Task<IReadOnlyList<string>> ListPackagesAsync(string serial, CancellationToken cancellationToken = default)
    {
        var output = await ExecuteShellAsync(serial, "pm list packages -3", cancellationToken);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.StartsWith("package:", StringComparison.Ordinal) ? l["package:".Length..] : l)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task CaptureScreenshotAsync(string serial, string localOutputPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        ArgumentException.ThrowIfNullOrWhiteSpace(localOutputPath);

        var adbPath = EnsureAdbExists();
        var outputDir = Path.GetDirectoryName(localOutputPath);
        if (!string.IsNullOrWhiteSpace(outputDir))
        {
            Directory.CreateDirectory(outputDir);
        }

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = adbPath,
                Arguments = $"-s {serial} exec-out screencap -p",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        process.Start();
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        try
        {
            await using (var fs = File.Create(localOutputPath))
            {
                await process.StandardOutput.BaseStream.CopyToAsync(fs, cancellationToken);
            }

            await process.WaitForExitAsync(cancellationToken);
            var stderr = await stderrTask;

            if (process.ExitCode != 0 || !File.Exists(localOutputPath) || new FileInfo(localOutputPath).Length == 0)
            {
                TryDeleteFile(localOutputPath);
                throw new InvalidOperationException(
                    string.IsNullOrWhiteSpace(stderr)
                        ? "ADB screenshot capture failed."
                        : $"ADB screenshot capture failed: {stderr.Trim()}");
            }
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            TryDeleteFile(localOutputPath);
            throw;
        }
        catch
        {
            TryDeleteFile(localOutputPath);
            throw;
        }
    }

    private static void TryDeleteFile(string path)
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

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch { }
    }

    private string EnsureAdbExists()
    {
        var adbPath = GetAdbPath();
        if (!File.Exists(adbPath))
        {
            throw new FileNotFoundException("Bundled ADB executable not found.", adbPath);
        }
        return adbPath;
    }

    private async Task<(int ExitCode, string StdOut, string StdErr)> RunAdbAsync(string adbPath, string arguments, CancellationToken cancellationToken)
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

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            if (process.ExitCode != 0)
            {
                _logger.LogWarning("ADB ({Args}) exited with code {Code}: {Error}", arguments, process.ExitCode, stderr);
            }
            return (process.ExitCode, stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            throw;
        }
    }
}
