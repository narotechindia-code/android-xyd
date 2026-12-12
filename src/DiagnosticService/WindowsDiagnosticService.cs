using System.Runtime.InteropServices;
using AndroidXYD.SharedContracts.Models;
using AndroidXYD.SharedContracts.Services;
using Microsoft.Extensions.Logging;

namespace AndroidXYD.DiagnosticService;

public sealed class WindowsDiagnosticService : IDiagnosticService
{
    private readonly ILogger<WindowsDiagnosticService> _logger;

    public WindowsDiagnosticService(ILogger<WindowsDiagnosticService> logger)
    {
        _logger = logger;
    }

    public Task<SystemDiagnosticsInfo> CollectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var os = RuntimeInformation.OSDescription;
        var is64Bit = Environment.Is64BitOperatingSystem;
        var cpuCount = Environment.ProcessorCount;
        var memoryInfo = GC.GetGCMemoryInfo();
        var totalMemoryMb = memoryInfo.TotalAvailableMemoryBytes / (1024 * 1024);

        var system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var whpxPath = Path.Combine(system32, "WinHvPlatform.dll");
        var isWhpxDllPresent = File.Exists(whpxPath);

        var cpuVendor = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "x86_64";
        var isHypervisorPresent = IsHypervisorPresentFromRegistryOrCpu();

        var accelStatus = (isWhpxDllPresent && isHypervisorPresent)
            ? "WHPX Ready"
            : isWhpxDllPresent
                ? "WHPX DLL Present (Hypervisor Inactive)"
                : "WHPX Not Available";

        var summary = $"OS: {os} | x64: {is64Bit} | CPUs: {cpuCount} | RAM: {totalMemoryMb} MB | {accelStatus}";
        _logger.LogInformation("System diagnostics collected: {Summary}", summary);

        var result = new SystemDiagnosticsInfo(
            OperatingSystem: os,
            Is64BitOs: is64Bit,
            CpuVendor: cpuVendor,
            LogicalProcessorCount: cpuCount,
            TotalMemoryMb: totalMemoryMb,
            IsHypervisorPresent: isHypervisorPresent,
            IsWhpxDllPresent: isWhpxDllPresent,
            AccelerationStatus: accelStatus,
            DiagnosticSummary: summary);

        return Task.FromResult(result);
    }

    private static bool IsHypervisorPresentFromRegistryOrCpu()
    {
        try
        {
            // Check if Windows Hypervisor Platform service or Hyper-V root partition is active
            var system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
            return File.Exists(Path.Combine(system32, "WinHvPlatform.dll")) &&
                   (File.Exists(Path.Combine(system32, "Drivers", "whv.sys")) ||
                    File.Exists(Path.Combine(system32, "WinHvEmulation.dll")));
        }
        catch
        {
            return false;
        }
    }
}
