namespace AndroidXYD.SharedContracts.Models;

public sealed record SystemImageInfo(
    string PackageId,
    string ApiLevelLabel,
    int ApiLevel,
    string Variant,
    string Abi,
    string InstallPath,
    bool IsPreviewOrBeta);
