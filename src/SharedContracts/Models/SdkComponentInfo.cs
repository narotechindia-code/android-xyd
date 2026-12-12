namespace AndroidXYD.SharedContracts.Models;

public sealed record SdkComponentInfo(
    string Id,
    string DisplayName,
    string Version,
    string InstallPath,
    bool IsInstalled,
    string? LicenseName,
    string? Sha256);
