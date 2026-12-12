namespace AndroidXYD.SharedContracts;

/// <summary>
/// Centralized product identity and storage path constants for Android XYD.
/// </summary>
public static class ProductConstants
{
    public const string ProductName = "Android XYD";
    public const string ApplicationIdentifier = "AndroidXYD";
    public const string ExecutableName = "AndroidXYD.exe";
    public const string InstallerName = "Android-XYD-Setup-x64.exe";
    public const string DatabaseFileName = "AndroidXYD.db";
    public const string UpdateChannel = "Android XYD Stable";
    public const string GitHubOwner = "narotechindia-code";
    public const string GitHubRepository = "android-xyd";
    public const string AppVersion = "0.1.0";

    public static string LocalAppDataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ProductName);

    public static string ProgramDataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), ProductName);

    public static string UserProfileRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ProductName);

    public static string DefaultLogsDirectory => Path.Combine(LocalAppDataRoot, "Logs");
    public static string DefaultConfigDirectory => Path.Combine(LocalAppDataRoot, "Config");
    public static string DefaultDatabasePath => Path.Combine(LocalAppDataRoot, "Database", DatabaseFileName);
    public static string DefaultSdkDirectory => Path.Combine(ProgramDataRoot, "SDK");
    public static string DefaultDevicesDirectory => Path.Combine(UserProfileRoot, "Devices");
    public static string DefaultSharedDirectory => Path.Combine(UserProfileRoot, "Shared");
    public static string DefaultBackupsDirectory => Path.Combine(UserProfileRoot, "Backups");
    public static string DefaultExportsDirectory => Path.Combine(UserProfileRoot, "Exports");
}
