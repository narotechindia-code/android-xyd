namespace AndroidXYD.SharedContracts.Models;

public enum DeviceState
{
    Stopped,
    Starting,
    Booting,
    Running,
    Stopping,
    Error
}

public sealed record VirtualDevice(
    string Id,
    string Name,
    string ProfileName,
    string AndroidVersion,
    int ApiLevel,
    int CpuCores,
    int RamMb,
    int StorageGb,
    int ScreenWidth,
    int ScreenHeight,
    int Dpi,
    string Orientation,
    string GraphicsRenderer,
    string AvdPath,
    DeviceState State,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? LastStartedAtUtc);
