namespace AndroidXYD.SharedContracts.Models;

public enum AppThemeMode
{
    Dark,
    Light,
    System
}

public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;
    public AppThemeMode Theme { get; set; } = AppThemeMode.Dark;
    public string AccentColorHex { get; set; } = "#22C55E";
    public bool LaunchOnStartup { get; set; }
    public bool EnableNotifications { get; set; } = true;
    public bool EnableClipboardSync { get; set; } = true;
    public bool EnableSharedFolderSync { get; set; } = true;
    public bool AutoInstallDroppedApks { get; set; } = true;
    public string SdkPath { get; set; } = ProductConstants.DefaultSdkDirectory;
    public string DevicesPath { get; set; } = ProductConstants.DefaultDevicesDirectory;
    public string SharedFolderPath { get; set; } = ProductConstants.DefaultSharedDirectory;
    public string BackupsPath { get; set; } = ProductConstants.DefaultBackupsDirectory;
    public string ExportsPath { get; set; } = ProductConstants.DefaultExportsDirectory;
    public int DefaultCpuCores { get; set; } = 4;
    public int DefaultRamMb { get; set; } = 4096;
    public int DefaultStorageGb { get; set; } = 16;
    public string DefaultGraphicsRenderer { get; set; } = "host";
    public bool IsSidebarExpanded { get; set; } = true;
    public int TerminalColumnIndex { get; set; } = 0;
    public int AndroidColumnIndex { get; set; } = 2;
    public int SideToolsColumnIndex { get; set; } = 4;
    public double PaneLeftWidthStar { get; set; } = 1.1;
    public double PaneMiddleWidthStar { get; set; } = 1.35;
    public double PaneRightWidthStar { get; set; } = 0.95;
    public bool UseThreeButtonNav { get; set; } = true;
    public bool IsDetachedSideToolsVisible { get; set; } = true;
}
