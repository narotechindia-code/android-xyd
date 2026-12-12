namespace AndroidXYD.SharedContracts.Models;

public sealed record SystemDiagnosticsInfo(
    string OperatingSystem,
    bool Is64BitOs,
    string CpuVendor,
    int LogicalProcessorCount,
    long TotalMemoryMb,
    bool IsHypervisorPresent,
    bool IsWhpxDllPresent,
    string AccelerationStatus,
    string DiagnosticSummary);
