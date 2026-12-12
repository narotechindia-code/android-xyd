using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using AndroidXYD.ApplicationCore.Logging;
using AndroidXYD.ClipboardService;
using AndroidXYD.DesktopApp.Services;
using AndroidXYD.SharedContracts;
using AndroidXYD.SharedContracts.Models;
using AndroidXYD.SharedContracts.Services;
using AndroidXYD.SnapshotService;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace AndroidXYD.DesktopApp.ViewModels;

public sealed record NavigationItem(string Key, string Title, string Subtitle, string IconData);

public partial class MainViewModel : ObservableObject
{
    private const int MaxLogLines = 400;
    private const int MaxLogChars = 48_000;

    private readonly IDiagnosticService _diagnosticService;
    private readonly IConfigurationService _configurationService;
    private readonly ISdkManager _sdkManager;
    private readonly IEmulatorEngine _emulatorEngine;
    private readonly IAdbService _adbService;
    private readonly IDeviceManager _deviceManager;
    private readonly IFileTransferService _fileTransferService;
    private readonly IClipboardService _clipboardService;
    private readonly ISnapshotService _snapshotService;
    private readonly IUpdateService _updateService;
    private readonly LocalMcpServer _mcpServer;
    private readonly ThemeService _themeService;
    private readonly ILogger<MainViewModel> _logger;

    private readonly Dictionary<string, DeviceState> _deviceTransitionStates = new(StringComparer.OrdinalIgnoreCase);

    private int _activeBusyCount;
    private int _androidTransitionDepth;
    private int _diagnosticsBusyDepth;
    private int _transferBusyDepth;
    private int _apkBusyDepth;
    private bool _isStoppingTransition;
    private bool _suppressThemeAutoSave;
    private CancellationTokenSource? _activeBootCts;

    public event EventHandler<IntPtr>? AttachEmulatorRequested;
    public event EventHandler? DetachEmulatorRequested;
    public event EventHandler<bool>? FullscreenToggled;
    public event EventHandler<bool>? DetachedFullscreenToggled;

    public ObservableCollection<NavigationItem> NavigationItems { get; } = new()
    {
        new("Home", "Home", "Dashboard & quick status", "M3,12 L12,3 L21,12 M5,10 V20 H10 V14 H14 V20 H19 V10"),
        new("Android", "Android", "Embedded Android viewport, terminal & side tools", "M6,3 H18 V21 H6 Z M10,18 H14"),
        new("Devices", "Devices", "Manage Android virtual devices", "M4,6 H20 V16 H4 Z M8,20 H16"),
        new("CreateDevice", "Create Device", "Configure a new virtual device", "M12,5 V19 M5,12 H19"),
        new("FileTransfer", "File Transfer", "PC-to-Android drag-and-drop & shared files", "M12,3 V15 M7,8 L12,3 L17,8 M4,17 V20 H20 V17"),
        new("ApkManager", "APK Manager", "Install & manage Android apps", "M5,7 L12,3 L19,7 V17 L12,21 L5,17 Z M12,12 L19,7 M12,12 L5,7 M12,12 V21"),
        new("DeveloperTools", "Developer Tools", "ADB, logcat, sensors & snapshots", "M8,9 L4,12 L8,15 M16,9 L20,12 L16,15 M13,6 L11,18"),
        new("Mcp", "MCP", "Local MCP server for AI control", "M12,4 A3,3 0 1,0 12,10 A3,3 0 1,0 12,4 M5,17 A3,3 0 1,0 5,23 M19,17 A3,3 0 1,0 19,23 M10,9 L6,15 M14,9 L18,15"),
        new("AndroidComponents", "Components", "Bundled SDK & system images", "M4,4 H10 V10 H4 Z M14,4 H20 V10 H14 Z M4,14 H10 V20 H4 Z M14,14 H20 V20 H14 Z"),
        new("Settings", "Settings", "Appearance, performance & paths", "M12,8 A4,4 0 1,0 12,16 A4,4 0 1,0 12,8 M12,2 V5 M12,19 V22 M2,12 H5 M19,12 H22"),
        new("About", "About", "Android XYD version & licensing", "M12,2 A10,10 0 1,0 12,22 A10,10 0 1,0 12,2 M12,10 V16 M12,7 V7.5")
    };

    public ObservableCollection<SdkComponentInfo> SdkComponents { get; } = new();
    public ObservableCollection<SystemImageInfo> SystemImages { get; } = new();
    public ObservableCollection<VirtualDevice> Devices { get; } = new();
    public ObservableCollection<string> InstalledPackages { get; } = new();
    public ObservableCollection<string> Snapshots { get; } = new();

    [ObservableProperty] private NavigationItem _selectedNavigation;
    [ObservableProperty] private string _pageTitle = "Home";
    [ObservableProperty] private string _pageSubtitle = "Dashboard & quick status";
    [ObservableProperty] private string _appVersion = ProductConstants.AppVersion;
    [ObservableProperty] private string _engineStatus = "Checking...";
    [ObservableProperty] private string _accelerationStatus = "Checking...";
    [ObservableProperty] private string _sdkRootPath = string.Empty;
    [ObservableProperty] private string _devicesRootPath = string.Empty;
    [ObservableProperty] private string _sharedFolderPath = string.Empty;
    [ObservableProperty] private string _diagnosticSummary = string.Empty;
    [ObservableProperty] private bool _isDarkTheme = true;
    [ObservableProperty] private bool _enableClipboardSync = true;
    [ObservableProperty] private bool _enableSharedFolderSync = true;
    [ObservableProperty] private bool _autoInstallDroppedApks = true;
    [ObservableProperty] private string _statusMessage = "Ready";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isSidebarExpanded = true;
    [ObservableProperty] private double _sidebarWidth = 236;
    [ObservableProperty] private string _sidebarToggleGlyph = "‹";

    // Operation-specific busy flags (R3)
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(
        nameof(ToggleActiveAndroidCommand),
        nameof(QuickStartCommand),
        nameof(StopActiveAndroidCommand),
        nameof(ToggleDetachEmulatorCommand),
        nameof(StartDeviceCommand),
        nameof(StopDeviceCommand),
        nameof(ToggleDeviceStateCommand))]
    private bool _isAndroidTransitioning;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshDiagnosticsCommand), nameof(ConfirmFirstRunInstallCommand))]
    private bool _isRefreshingDiagnostics;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunEmbeddedTerminalCommand))]
    private bool _isTerminalBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendAndroidKeyEventCommand), nameof(RotateAndroidCommand), nameof(CaptureScreenshotCommand))]
    private bool _isSideToolsBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PushFileBrowseCommand), nameof(PullFileCommand))]
    private bool _isTransferBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateDeviceCommand), nameof(CloneDeviceCommand), nameof(DeleteDeviceCommand))]
    private bool _isDevicesBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallApkBrowseCommand), nameof(RefreshPackagesCommand), nameof(UninstallSelectedPackageCommand))]
    private bool _isApkBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunAdbShellCommand), nameof(ApplyGpsLocationCommand), nameof(SaveSnapshotCommand), nameof(CaptureScreenshotCommand))]
    private bool _isDevToolsBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleMcpServerCommand), nameof(StartMcpServerCommand), nameof(StopMcpServerCommand))]
    private bool _isMcpServerBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckUpdatesCommand))]
    private bool _isCheckingUpdates;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveSettingsCommand))]
    private bool _isSavingSettings;

    // First-run / missing prerequisites check
    [ObservableProperty] private bool _isFirstRunSetupVisible;
    [ObservableProperty] private string _missingComponentsSummary = string.Empty;
    [ObservableProperty] private string _firstRunSdkPath = ProductConstants.DefaultSdkDirectory;
    [ObservableProperty] private bool _isFirstRunInstalling;
    [ObservableProperty] private double _firstRunInstallProgress;
    [ObservableProperty] private string _firstRunInstallStatus = string.Empty;

    // Embedded Android Tab & Detached Window state (R2 & R4)
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleDetachEmulatorCommand), nameof(ToggleActiveAndroidCommand))]
    private bool _isAndroidRunning;

    [ObservableProperty] private string _activeAndroidToggleText = "Boot Android";
    [ObservableProperty] private string _activeDeviceDisplayName = string.Empty;
    [ObservableProperty] private bool _isEmulatorDetached;
    [ObservableProperty] private bool _isAndroidFullscreen;
    [ObservableProperty] private bool _isDetachedFullscreen;
    [ObservableProperty] private bool _isDetachedSideToolsVisible = true;
    [ObservableProperty] private string _detachButtonText = "Separate Window";
    [ObservableProperty] private string _fullscreenButtonText = "Fullscreen";
    [ObservableProperty] private string _detachedFullscreenButtonText = "Fullscreen";
    [ObservableProperty] private string _detachedSideToolsButtonText = "Hide Tools";
    [ObservableProperty] private int _terminalColumnIndex = 0;
    [ObservableProperty] private int _androidColumnIndex = 2;
    [ObservableProperty] private int _sideToolsColumnIndex = 4;
    [ObservableProperty] private GridLength _paneLeftWidth = new(1.1, GridUnitType.Star);
    [ObservableProperty] private GridLength _paneMiddleWidth = new(1.35, GridUnitType.Star);
    [ObservableProperty] private GridLength _paneRightWidth = new(0.95, GridUnitType.Star);
    [ObservableProperty] private bool _useThreeButtonNav = true;
    [ObservableProperty] private string _threeButtonNavText = "3-Button Nav: On";
    [ObservableProperty] private bool _isLiveLogcatEnabled = true;
    [ObservableProperty] private string _liveLogcatButtonText = "Live Logcat: On";

    private CancellationTokenSource? _logcatCts;
    private Process? _logcatProcess;
    [ObservableProperty] private string _terminalCommandInput = "getprop ro.build.version.release";
    [ObservableProperty] private string _terminalOutput = "Android XYD Embedded Terminal ready.\nCommands execute inside this app without external console windows.\n";

    // Create Device Wizard fields
    [ObservableProperty] private string _newDeviceName = "Android XYD Device";
    [ObservableProperty] private string _newDeviceProfile = "Phone (1080x2400)";
    [ObservableProperty] private int _newDeviceCpuCores = 4;
    [ObservableProperty] private int _newDeviceRamMb = 4096;
    [ObservableProperty] private int _newDeviceStorageGb = 16;
    [ObservableProperty] private int _newDeviceWidth = 1080;
    [ObservableProperty] private int _newDeviceHeight = 2400;
    [ObservableProperty] private int _newDeviceDpi = 420;
    [ObservableProperty] private string _newDeviceOrientation = "portrait";
    [ObservableProperty] private string _newDeviceRenderer = "host";
    [ObservableProperty] private SystemImageInfo? _selectedSystemImage;
    [ObservableProperty] private string _createDeviceWarning = string.Empty;

    // File Transfer fields
    [ObservableProperty] private string _remotePullPath = "/sdcard/Download/";
    [ObservableProperty] private double _transferProgress;
    [ObservableProperty] private string _dropStatusText = "Drag & drop files or .APK packages here to push/install to Android";

    // Developer Tools fields
    [ObservableProperty] private string _adbCommandInput = "getprop ro.build.version.release";
    [ObservableProperty] private string _adbCommandOutput = string.Empty;
    [ObservableProperty] private string _gpsLatitude = "28.6139";
    [ObservableProperty] private string _gpsLongitude = "77.2090";
    [ObservableProperty] private string _newSnapshotName = "clean_boot";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UninstallSelectedPackageCommand))]
    private string? _selectedPackage;

    [ObservableProperty] private string? _selectedSnapshot;

    // MCP Server fields
    [ObservableProperty] private bool _isMcpServerRunning;
    [ObservableProperty] private string _mcpToggleButtonText = "Start MCP Server";
    [ObservableProperty] private string _mcpServerStatus = "Stopped";
    [ObservableProperty] private string _mcpEndpointUrl = "http://127.0.0.1:3773/mcp/";
    [ObservableProperty] private int _mcpPort = 3773;
    [ObservableProperty] private string _mcpConfigJson = BuildMcpConfigJson("http://127.0.0.1:3773/mcp/");
    [ObservableProperty] private string _mcpLogOutput = "MCP Server ready. Click 'Start MCP Server' to allow AI clients to control Android XYD.\n";

    private string? _activeDeviceId;
    private int _hostCpuCount = Environment.ProcessorCount;
    private long _hostMemoryMb = 16384;

    public MainViewModel(
        IDiagnosticService diagnosticService,
        IConfigurationService configurationService,
        ISdkManager sdkManager,
        IEmulatorEngine emulatorEngine,
        IAdbService adbService,
        IDeviceManager deviceManager,
        IFileTransferService fileTransferService,
        IClipboardService clipboardService,
        ISnapshotService snapshotService,
        IUpdateService updateService,
        LocalMcpServer mcpServer,
        ThemeService themeService,
        ILogger<MainViewModel> logger,
        TerminalLogRelay? logRelay = null)
    {
        _diagnosticService = diagnosticService;
        _configurationService = configurationService;
        _sdkManager = sdkManager;
        _emulatorEngine = emulatorEngine;
        _adbService = adbService;
        _deviceManager = deviceManager;
        _fileTransferService = fileTransferService;
        _clipboardService = clipboardService;
        _snapshotService = snapshotService;
        _updateService = updateService;
        _mcpServer = mcpServer;
        _themeService = themeService;
        _logger = logger;

        _mcpServer.LogMessage += (_, msg) => _ = RunOnUiThreadAsync(() => AppendMcpLog(msg));
        _mcpServer.NavigateAction = tab => RunOnUiThreadAsync(() => NavigateTo(tab));
        _mcpServer.QuickStartAction = () => RunOnUiThreadAsync(QuickStartAsync);
        _mcpServer.StopActiveAction = () => RunOnUiThreadAsync(StopActiveAndroidAsync);

        _selectedNavigation = NavigationItems[0];
        _emulatorEngine.DeviceExited += OnEmulatorDeviceExited;

        if (logRelay is not null)
        {
            logRelay.LogReceived += line => _ = RunOnUiThreadAsync(() => AppendTerminal(line));
        }
    }

    private void BeginBusy()
    {
        var count = Interlocked.Increment(ref _activeBusyCount);
        IsBusy = count > 0;
    }

    private void EndBusy()
    {
        var count = Interlocked.Decrement(ref _activeBusyCount);
        if (count < 0)
        {
            Interlocked.Exchange(ref _activeBusyCount, 0);
            count = 0;
        }
        IsBusy = count > 0;
    }

    private void BeginAndroidTransition(bool isStopping)
    {
        _androidTransitionDepth++;
        if (isStopping)
        {
            _isStoppingTransition = true;
        }
        IsAndroidTransitioning = true;
        UpdateActiveAndroidToggleText();
        BeginBusy();
    }

    private void EndAndroidTransition()
    {
        _androidTransitionDepth = Math.Max(0, _androidTransitionDepth - 1);
        if (_androidTransitionDepth == 0)
        {
            _isStoppingTransition = false;
            IsAndroidTransitioning = false;
        }
        UpdateActiveAndroidToggleText();
        EndBusy();
    }

    private void UpdateActiveAndroidToggleText()
    {
        if (IsAndroidTransitioning)
        {
            ActiveAndroidToggleText = _isStoppingTransition ? "Stopping..." : "Starting...";
        }
        else
        {
            ActiveAndroidToggleText = IsAndroidRunning ? "Stop Android" : "Boot Android";
        }
    }

    private void UpdateMcpToggleButtonText()
    {
        if (IsMcpServerBusy)
        {
            McpToggleButtonText = IsMcpServerRunning ? "Stopping..." : "Starting...";
        }
        else
        {
            McpToggleButtonText = IsMcpServerRunning ? "Stop MCP Server" : "Start MCP Server";
        }
    }

    partial void OnIsAndroidRunningChanged(bool value) => UpdateActiveAndroidToggleText();

    partial void OnIsAndroidTransitioningChanged(bool value) => UpdateActiveAndroidToggleText();

    partial void OnIsMcpServerRunningChanged(bool value) => UpdateMcpToggleButtonText();

    partial void OnIsMcpServerBusyChanged(bool value) => UpdateMcpToggleButtonText();

    partial void OnMcpPortChanged(int value)
    {
        if (value is >= 1024 and <= 65535)
        {
            var url = $"http://127.0.0.1:{value}/mcp/";
            McpEndpointUrl = url;
            McpConfigJson = BuildMcpConfigJson(url);
        }
    }

    partial void OnSelectedNavigationChanged(NavigationItem value)
    {
        if (value is null) return;
        PageTitle = value.Title;
        PageSubtitle = value.Subtitle;
    }

    partial void OnNewDeviceCpuCoresChanged(int value) => ValidateHardwareLimits();
    partial void OnNewDeviceRamMbChanged(int value) => ValidateHardwareLimits();

    private bool _isInitializing;

    partial void OnIsDarkThemeChanged(bool value)
    {
        if (_isInitializing || _suppressThemeAutoSave) return;
        var mode = value ? AppThemeMode.Dark : AppThemeMode.Light;
        _themeService.ApplyTheme(mode);
        _configurationService.Current.Theme = mode;
        _ = SaveSettingsQuietAsync();
    }

    partial void OnEnableClipboardSyncChanged(bool value)
    {
        if (_isInitializing) return;
        _clipboardService.IsEnabled = value;
        _configurationService.Current.EnableClipboardSync = value;
        _ = SaveSettingsQuietAsync();
    }

    partial void OnEnableSharedFolderSyncChanged(bool value)
    {
        if (_isInitializing) return;
        _configurationService.Current.EnableSharedFolderSync = value;
        _ = SaveSettingsQuietAsync();
    }

    partial void OnAutoInstallDroppedApksChanged(bool value)
    {
        if (_isInitializing) return;
        _configurationService.Current.AutoInstallDroppedApks = value;
        _ = SaveSettingsQuietAsync();
    }

    private async Task SaveSettingsQuietAsync()
    {
        try { await _configurationService.SaveAsync(_configurationService.Current); }
        catch (Exception ex) { _logger.LogWarning(ex, "Failed to auto-save settings."); }
    }

    private void ValidateHardwareLimits()
    {
        var warnings = new List<string>();
        if (NewDeviceCpuCores > _hostCpuCount)
            warnings.Add($"Requested CPU cores ({NewDeviceCpuCores}) exceed host logical processors ({_hostCpuCount}).");
        if (NewDeviceRamMb > _hostMemoryMb * 0.75)
            warnings.Add($"Requested RAM ({NewDeviceRamMb} MB) exceeds 75% of host memory ({_hostMemoryMb} MB).");
        CreateDeviceWarning = string.Join(" ", warnings);
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        _diagnosticsBusyDepth++;
        IsRefreshingDiagnostics = true;
        BeginBusy();
        try
        {
            var settings = _configurationService.Current;
            _isInitializing = true;
            try
            {
                IsDarkTheme = settings.Theme != AppThemeMode.Light;
                EnableClipboardSync = settings.EnableClipboardSync;
                EnableSharedFolderSync = settings.EnableSharedFolderSync;
                AutoInstallDroppedApks = settings.AutoInstallDroppedApks;
                IsSidebarExpanded = settings.IsSidebarExpanded;
                SidebarWidth = IsSidebarExpanded ? 236 : 86;
                SidebarToggleGlyph = IsSidebarExpanded ? "‹" : "›";
                TerminalColumnIndex = settings.TerminalColumnIndex;
                AndroidColumnIndex = settings.AndroidColumnIndex;
                SideToolsColumnIndex = settings.SideToolsColumnIndex;
                PaneLeftWidth = new GridLength(settings.PaneLeftWidthStar > 0 ? settings.PaneLeftWidthStar : 1.1, GridUnitType.Star);
                PaneMiddleWidth = new GridLength(settings.PaneMiddleWidthStar > 0 ? settings.PaneMiddleWidthStar : 1.35, GridUnitType.Star);
                PaneRightWidth = new GridLength(settings.PaneRightWidthStar > 0 ? settings.PaneRightWidthStar : 0.95, GridUnitType.Star);
                UseThreeButtonNav = settings.UseThreeButtonNav;
                ThreeButtonNavText = UseThreeButtonNav ? "3-Button Nav: On" : "Gesture Nav";
                IsDetachedSideToolsVisible = settings.IsDetachedSideToolsVisible;
                DetachedSideToolsButtonText = IsDetachedSideToolsVisible ? "Hide Tools" : "Side Tools";
                _clipboardService.IsEnabled = settings.EnableClipboardSync;
            }
            finally
            {
                _isInitializing = false;
            }

            SdkRootPath = _sdkManager.GetSdkRoot();
            DevicesRootPath = settings.DevicesPath;
            SharedFolderPath = settings.SharedFolderPath;

            var diag = await _diagnosticService.CollectAsync(cancellationToken);
            _hostCpuCount = diag.LogicalProcessorCount;
            _hostMemoryMb = diag.TotalMemoryMb;
            AccelerationStatus = diag.AccelerationStatus;
            DiagnosticSummary = diag.DiagnosticSummary;

            var missing = await _sdkManager.GetMissingRequiredComponentsAsync(cancellationToken);
            if (missing.Count > 0)
            {
                MissingComponentsSummary = "Missing required Android XYD components:\n• " + string.Join("\n• ", missing) +
                                           "\n\nConfirm to install and configure them from the bundled offline package.";
                IsFirstRunSetupVisible = true;
            }
            else
            {
                IsFirstRunSetupVisible = false;
            }

            var engineAvailable = await _emulatorEngine.IsEngineAvailableAsync(cancellationToken);
            var engineVer = engineAvailable ? await _emulatorEngine.GetEngineVersionAsync(cancellationToken) : null;
            EngineStatus = engineAvailable ? (engineVer ?? "Bundled Engine Ready") : "Setup Required";

            var components = await _sdkManager.GetInstalledComponentsAsync(cancellationToken);
            SdkComponents.Clear();
            foreach (var component in components) SdkComponents.Add(component);

            var images = await _sdkManager.GetAvailableSystemImagesAsync(cancellationToken);
            SystemImages.Clear();
            foreach (var img in images) SystemImages.Add(img);
            SelectedSystemImage ??= SystemImages.FirstOrDefault(i => !i.IsPreviewOrBeta) ?? SystemImages.FirstOrDefault();

            await RefreshDevicesAsync(cancellationToken);
            StatusMessage = "Android XYD initialized";
        }
        finally
        {
            _diagnosticsBusyDepth = Math.Max(0, _diagnosticsBusyDepth - 1);
            IsRefreshingDiagnostics = _diagnosticsBusyDepth > 0;
            EndBusy();
        }
    }

    private bool CanRefreshDiagnostics() => !IsRefreshingDiagnostics;

    [RelayCommand]
    private void BrowseFirstRunSdkPath()
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Select Android XYD SDK Installation Folder",
            InitialDirectory = Directory.Exists(FirstRunSdkPath) ? FirstRunSdkPath : Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
        };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            FirstRunSdkPath = dlg.FolderName;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefreshDiagnostics))]
    private async Task ConfirmFirstRunInstallAsync()
    {
        _diagnosticsBusyDepth++;
        IsRefreshingDiagnostics = true;
        IsFirstRunInstalling = true;
        FirstRunInstallProgress = 0;
        FirstRunInstallStatus = "Preparing installation...";
        BeginBusy();
        try
        {
            var settings = _configurationService.Current;
            settings.SdkPath = FirstRunSdkPath;
            await _configurationService.SaveAsync(settings);

            var offlineProgress = new Progress<string>(msg =>
            {
                FirstRunInstallStatus = msg;
                StatusMessage = msg;
            });
            var ok = await _sdkManager.TryProvisionFromBundledPayloadAsync(offlineProgress);

            if (!ok)
            {
                var onlineProgress = new Progress<(double Percent, string Status)>(p =>
                {
                    FirstRunInstallProgress = p.Percent;
                    FirstRunInstallStatus = p.Status;
                    StatusMessage = p.Status;
                });
                ok = await _sdkManager.InstallSdkOnlineAsync(FirstRunSdkPath, onlineProgress);
            }

            if (ok)
            {
                FirstRunInstallProgress = 100;
                IsFirstRunSetupVisible = false;
                await InitializeAsync();
                StatusMessage = $"Android XYD SDK installed at {FirstRunSdkPath} and ready.";
            }
            else
            {
                FirstRunInstallStatus = "Installation did not complete. Check your connection or SDK path.";
                StatusMessage = FirstRunInstallStatus;
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Setup cancelled.";
        }
        catch (Exception ex)
        {
            FirstRunInstallStatus = $"Setup failed: {ex.Message}";
            StatusMessage = FirstRunInstallStatus;
            _logger.LogError(ex, "First-run setup failed.");
        }
        finally
        {
            IsFirstRunInstalling = false;
            _diagnosticsBusyDepth = Math.Max(0, _diagnosticsBusyDepth - 1);
            IsRefreshingDiagnostics = _diagnosticsBusyDepth > 0;
            EndBusy();
        }
    }

    [RelayCommand]
    private void DismissFirstRunSetup() => IsFirstRunSetupVisible = false;

    private async Task RefreshDevicesAsync(CancellationToken cancellationToken = default)
    {
        var devices = await _deviceManager.GetDevicesAsync(cancellationToken);
        Devices.Clear();
        foreach (var d in devices)
        {
            DeviceState state;
            if (_deviceTransitionStates.TryGetValue(d.Id, out var transitionState))
            {
                state = transitionState;
            }
            else
            {
                state = _emulatorEngine.IsDeviceRunning(d.Id) ? DeviceState.Running : DeviceState.Stopped;
            }
            Devices.Add(d with { State = state });
        }
    }

    private async Task<string?> GetActiveSerialAsync(CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(_activeDeviceId))
        {
            var activeSerial = _emulatorEngine.GetRunningSerial(_activeDeviceId);
            if (!string.IsNullOrWhiteSpace(activeSerial))
            {
                return activeSerial;
            }
        }

        var serials = await _adbService.GetConnectedSerialsAsync(cancellationToken);
        return serials.FirstOrDefault();
    }

    [RelayCommand]
    private async Task ToggleSidebarAsync()
    {
        try
        {
            IsSidebarExpanded = !IsSidebarExpanded;
            SidebarWidth = IsSidebarExpanded ? 236 : 86;
            SidebarToggleGlyph = IsSidebarExpanded ? "‹" : "›";

            var settings = _configurationService.Current;
            settings.IsSidebarExpanded = IsSidebarExpanded;
            await _configurationService.SaveAsync(settings);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist sidebar state.");
        }
    }

    [RelayCommand]
    private void NavigateTo(string key)
    {
        var match = NavigationItems.FirstOrDefault(item => item.Key == key);
        if (match is not null) SelectedNavigation = match;
    }

    private bool CanToggleActiveAndroid() => !IsAndroidTransitioning;

    [RelayCommand(CanExecute = nameof(CanToggleActiveAndroid))]
    private async Task ToggleActiveAndroidAsync()
    {
        if (IsAndroidRunning)
        {
            await StopActiveAndroidAsync();
        }
        else
        {
            await QuickStartAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanToggleActiveAndroid))]
    private async Task QuickStartAsync()
    {
        if (IsAndroidTransitioning) return;

        BeginAndroidTransition(isStopping: false);
        try
        {
            NavigateTo("Android");
            var running = Devices.FirstOrDefault(d => _emulatorEngine.IsDeviceRunning(d.Id));
            if (running is not null)
            {
                _activeDeviceId = running.Id;
                ActiveDeviceDisplayName = running.Name;
                IsAndroidRunning = true;
                var existingHwnd = _emulatorEngine.GetMainWindowHandle(running.Id);
                if (existingHwnd != IntPtr.Zero && !IsEmulatorDetached)
                {
                    AttachEmulatorRequested?.Invoke(this, existingHwnd);
                }
                StatusMessage = $"{running.Name} is already running inside Android XYD.";
                return;
            }

            StatusMessage = "Preparing default Android XYD virtual device...";
            var device = await _deviceManager.EnsureDefaultDeviceAsync();
            await StartDeviceCoreAsync(device);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Android boot cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Quick Start failed: {ex.Message}";
            _logger.LogError(ex, "Quick Start failed.");
        }
        finally
        {
            EndAndroidTransition();
        }
    }

    [RelayCommand(CanExecute = nameof(CanToggleActiveAndroid))]
    private async Task StartDeviceAsync(VirtualDevice? device)
    {
        if (device is null || IsAndroidTransitioning) return;

        BeginAndroidTransition(isStopping: false);
        try
        {
            await StartDeviceCoreAsync(device);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = $"Boot cancelled for {device.Name}.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to start {device.Name}: {ex.Message}";
            _logger.LogError(ex, "Failed to start device {DeviceId}", device.Id);
        }
        finally
        {
            EndAndroidTransition();
        }
    }

    private async Task StartDeviceCoreAsync(VirtualDevice device)
    {
        CancelActiveBoot();
        var bootCts = new CancellationTokenSource();
        _activeBootCts = bootCts;
        var bootToken = bootCts.Token;

        _activeDeviceId = device.Id;
        ActiveDeviceDisplayName = device.Name;
        _deviceTransitionStates[device.Id] = DeviceState.Starting;
        NavigateTo("Android");
        StatusMessage = $"Starting {device.Name} inside Android XYD...";
        await RefreshDevicesAsync();

        try
        {
            var serial = await _emulatorEngine.StartDeviceAsync(device, cancellationToken: bootToken);
            if (bootToken.IsCancellationRequested)
            {
                return;
            }

            IsAndroidRunning = true;
            _deviceTransitionStates[device.Id] = DeviceState.Booting;
            await RefreshDevicesAsync();

            // Wait for emulator window handle and embed it inside the Android tab
            var hwnd = await _emulatorEngine.WaitForMainWindowHandleAsync(device.Id, TimeSpan.FromSeconds(25), bootToken);
            if (bootToken.IsCancellationRequested)
            {
                return;
            }

            if (hwnd != IntPtr.Zero && !IsEmulatorDetached)
            {
                AttachEmulatorRequested?.Invoke(this, hwnd);
            }

            StatusMessage = $"{device.Name} booting ({serial})...";
            var booted = await _adbService.WaitForBootCompletedAsync(serial, TimeSpan.FromMinutes(3), bootToken);
            if (bootToken.IsCancellationRequested)
            {
                return;
            }

            if (booted && _clipboardService is HostGuestClipboardService cg)
            {
                cg.AttachDevice(
                    serial,
                    ReadHostClipboardSafe,
                    WriteHostClipboardSafe);
            }

            if (booted)
            {
                await ApplyPhoneNavigationModeAsync(serial, UseThreeButtonNav, bootToken);
                if (IsLiveLogcatEnabled) StartLogcatStream(serial);
            }

            AppendTerminal($"[Android XYD] {device.Name} booted ({serial}).");
            StatusMessage = booted
                ? $"{device.Name} booted and ready ({serial})"
                : $"{device.Name} launched ({serial}); waiting for Android boot.";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = $"Boot cancelled for {device.Name}.";
            throw;
        }
        catch
        {
            if (!_emulatorEngine.IsDeviceRunning(device.Id) &&
                string.Equals(_activeDeviceId, device.Id, StringComparison.OrdinalIgnoreCase))
            {
                CleanupStoppedSession(device.Id);
            }
            throw;
        }
        finally
        {
            if (_deviceTransitionStates.TryGetValue(device.Id, out var currentState) &&
                (currentState == DeviceState.Starting || currentState == DeviceState.Booting))
            {
                _deviceTransitionStates.Remove(device.Id);
            }
            if (ReferenceEquals(_activeBootCts, bootCts))
            {
                _activeBootCts = null;
            }
            bootCts.Dispose();
            await RefreshDevicesAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanToggleActiveAndroid))]
    private async Task StopActiveAndroidAsync()
    {
        if (_isStoppingTransition) return;

        CancelActiveBoot();

        if (string.IsNullOrWhiteSpace(_activeDeviceId))
        {
            var running = Devices.FirstOrDefault(d => _emulatorEngine.IsDeviceRunning(d.Id));
            _activeDeviceId = running?.Id;
        }

        if (string.IsNullOrWhiteSpace(_activeDeviceId))
        {
            CleanupStoppedSession(null);
            await RefreshDevicesAsync();
            StatusMessage = "No active Android emulator running.";
            return;
        }

        var targetId = _activeDeviceId;
        BeginAndroidTransition(isStopping: true);
        try
        {
            _deviceTransitionStates[targetId] = DeviceState.Stopping;
            StatusMessage = "Stopping Android emulator...";
            await RefreshDevicesAsync();

            DetachEmulatorRequested?.Invoke(this, EventArgs.Empty);
            await _emulatorEngine.StopDeviceAsync(targetId);

            CleanupStoppedSession(targetId);
            AppendTerminal("[Android XYD] Emulator stopped.");
            StatusMessage = "Android emulator stopped";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Stop operation cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to stop Android emulator: {ex.Message}";
            _logger.LogError(ex, "Failed to stop active device {DeviceId}", targetId);
        }
        finally
        {
            _deviceTransitionStates.Remove(targetId);
            await RefreshDevicesAsync();
            EndAndroidTransition();
        }
    }

    [RelayCommand(CanExecute = nameof(CanToggleActiveAndroid))]
    private async Task StopDeviceAsync(VirtualDevice? device)
    {
        if (device is null || _isStoppingTransition) return;

        if (string.Equals(device.Id, _activeDeviceId, StringComparison.OrdinalIgnoreCase))
        {
            CancelActiveBoot();
        }

        BeginAndroidTransition(isStopping: true);
        try
        {
            _deviceTransitionStates[device.Id] = DeviceState.Stopping;
            StatusMessage = $"Stopping {device.Name}...";
            await RefreshDevicesAsync();

            var isActive = string.Equals(device.Id, _activeDeviceId, StringComparison.OrdinalIgnoreCase);
            if (isActive)
            {
                DetachEmulatorRequested?.Invoke(this, EventArgs.Empty);
            }

            await _emulatorEngine.StopDeviceAsync(device.Id);

            if (isActive)
            {
                CleanupStoppedSession(device.Id);
            }

            AppendTerminal($"[Android XYD] {device.Name} stopped.");
            StatusMessage = $"{device.Name} stopped";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = $"Stop cancelled for {device.Name}.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to stop {device.Name}: {ex.Message}";
            _logger.LogError(ex, "Failed to stop device {DeviceId}", device.Id);
        }
        finally
        {
            _deviceTransitionStates.Remove(device.Id);
            await RefreshDevicesAsync();
            EndAndroidTransition();
        }
    }

    private bool CanToggleDeviceState(VirtualDevice? device) =>
        device is not null &&
        !IsAndroidTransitioning &&
        device.State is not (DeviceState.Starting or DeviceState.Booting or DeviceState.Stopping);

    [RelayCommand(CanExecute = nameof(CanToggleDeviceState))]
    private async Task ToggleDeviceStateAsync(VirtualDevice? device)
    {
        if (device is null) return;
        if (device.State == DeviceState.Running || _emulatorEngine.IsDeviceRunning(device.Id))
        {
            await StopDeviceAsync(device);
        }
        else
        {
            await StartDeviceAsync(device);
        }
    }

    private async void OnEmulatorDeviceExited(object? sender, string deviceId)
    {
        try
        {
            CancelActiveBoot();
            _deviceTransitionStates.Remove(deviceId);

            await RunOnUiThreadAsync(async () =>
            {
                if (string.IsNullOrWhiteSpace(_activeDeviceId) ||
                    string.Equals(_activeDeviceId, deviceId, StringComparison.OrdinalIgnoreCase) ||
                    !_emulatorEngine.IsDeviceRunning(_activeDeviceId))
                {
                    CleanupStoppedSession(deviceId);
                    StatusMessage = "Android emulator exited";
                }
                await RefreshDevicesAsync();
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error handling emulator exit for {DeviceId}", deviceId);
        }
    }

    public void CancelPendingBoot() => CancelActiveBoot();

    private void CancelActiveBoot()
    {
        var cts = _activeBootCts;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
        }
    }

    private void CleanupStoppedSession(string? deviceId)
    {
        CancelActiveBoot();
        StopLogcatStream();

        if (_clipboardService is HostGuestClipboardService cg)
        {
            cg.Detach();
        }

        var wasFullscreen = IsAndroidFullscreen;
        var wasDetachedFullscreen = IsDetachedFullscreen;

        if (deviceId is null || string.Equals(_activeDeviceId, deviceId, StringComparison.OrdinalIgnoreCase) || !_emulatorEngine.IsDeviceRunning(_activeDeviceId ?? string.Empty))
        {
            _activeDeviceId = null;
            ActiveDeviceDisplayName = string.Empty;
        }

        IsAndroidRunning = false;
        IsEmulatorDetached = false;
        DetachButtonText = "Separate Window";
        IsAndroidFullscreen = false;
        FullscreenButtonText = "Fullscreen";
        IsDetachedFullscreen = false;
        DetachedFullscreenButtonText = "Fullscreen";

        if (wasFullscreen)
        {
            FullscreenToggled?.Invoke(this, false);
        }

        if (wasDetachedFullscreen)
        {
            DetachedFullscreenToggled?.Invoke(this, false);
        }

        DetachEmulatorRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task SwapAndroidLayoutAsync()
    {
        try
        {
            // Cycle: [Terminal | Android | SideTools] -> [SideTools | Android | Terminal] -> [Android | Terminal | SideTools]
            if (TerminalColumnIndex == 0 && AndroidColumnIndex == 2)
            {
                SideToolsColumnIndex = 0;
                AndroidColumnIndex = 2;
                TerminalColumnIndex = 4;
            }
            else if (SideToolsColumnIndex == 0 && AndroidColumnIndex == 2)
            {
                AndroidColumnIndex = 0;
                TerminalColumnIndex = 2;
                SideToolsColumnIndex = 4;
            }
            else
            {
                TerminalColumnIndex = 0;
                AndroidColumnIndex = 2;
                SideToolsColumnIndex = 4;
            }

            var settings = _configurationService.Current;
            settings.TerminalColumnIndex = TerminalColumnIndex;
            settings.AndroidColumnIndex = AndroidColumnIndex;
            settings.SideToolsColumnIndex = SideToolsColumnIndex;
            await _configurationService.SaveAsync(settings);
            StatusMessage = "Swapped Android workspace layout";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to save layout: {ex.Message}";
            _logger.LogWarning(ex, "SwapAndroidLayout failed.");
        }
    }

    [RelayCommand]
    private async Task SaveAndroidLayoutAsync()
    {
        try
        {
            var settings = _configurationService.Current;
            settings.TerminalColumnIndex = TerminalColumnIndex;
            settings.AndroidColumnIndex = AndroidColumnIndex;
            settings.SideToolsColumnIndex = SideToolsColumnIndex;
            settings.PaneLeftWidthStar = PaneLeftWidth.Value > 0 ? PaneLeftWidth.Value : 1.1;
            settings.PaneMiddleWidthStar = PaneMiddleWidth.Value > 0 ? PaneMiddleWidth.Value : 1.35;
            settings.PaneRightWidthStar = PaneRightWidth.Value > 0 ? PaneRightWidth.Value : 0.95;
            await _configurationService.SaveAsync(settings);
            StatusMessage = "Android workspace layout & pane sizes saved.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to save layout: {ex.Message}";
            _logger.LogWarning(ex, "SaveAndroidLayout failed.");
        }
    }

    [RelayCommand]
    private async Task ToggleThreeButtonNavAsync()
    {
        UseThreeButtonNav = !UseThreeButtonNav;
        ThreeButtonNavText = UseThreeButtonNav ? "3-Button Nav: On" : "Gesture Nav";

        var settings = _configurationService.Current;
        settings.UseThreeButtonNav = UseThreeButtonNav;
        await SaveSettingsQuietAsync();

        var serial = await GetActiveSerialAsync();
        if (serial is not null)
        {
            await ApplyPhoneNavigationModeAsync(serial, UseThreeButtonNav, CancellationToken.None);
            StatusMessage = UseThreeButtonNav
                ? "Enabled on-screen 3-button navigation (Back / Home / Recents)."
                : "Switched to Android gesture navigation.";
        }
        else
        {
            StatusMessage = $"Saved preference: {ThreeButtonNavText} (applies on next boot).";
        }
    }

    private async Task ApplyPhoneNavigationModeAsync(string serial, bool threeButton, CancellationToken ct)
    {
        try
        {
            if (threeButton)
            {
                await _adbService.ExecuteShellAsync(serial, "cmd overlay disable com.android.internal.systemui.navbar.gestural", ct);
                await _adbService.ExecuteShellAsync(serial, "cmd overlay enable-exclusive --category com.android.internal.systemui.navbar com.android.internal.systemui.navbar.threebutton", ct);
                await _adbService.ExecuteShellAsync(serial, "settings put secure navigation_mode 0", ct);
            }
            else
            {
                await _adbService.ExecuteShellAsync(serial, "cmd overlay disable com.android.internal.systemui.navbar.threebutton", ct);
                await _adbService.ExecuteShellAsync(serial, "cmd overlay enable-exclusive --category com.android.internal.systemui.navbar com.android.internal.systemui.navbar.gestural", ct);
                await _adbService.ExecuteShellAsync(serial, "settings put secure navigation_mode 2", ct);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Navigation overlay toggle skipped.");
        }
    }

    private bool CanToggleDetachEmulator() => IsAndroidRunning && !IsAndroidTransitioning;

    public IntPtr GetActiveEmulatorWindowHandle() =>
        string.IsNullOrWhiteSpace(_activeDeviceId)
            ? IntPtr.Zero
            : _emulatorEngine.GetMainWindowHandle(_activeDeviceId);

    [RelayCommand(CanExecute = nameof(CanToggleDetachEmulator))]
    private void ToggleDetachEmulator()
    {
        var hwnd = GetActiveEmulatorWindowHandle();

        if (!IsEmulatorDetached)
        {
            if (string.IsNullOrWhiteSpace(_activeDeviceId) || hwnd == IntPtr.Zero) return;

            if (IsAndroidFullscreen)
            {
                IsAndroidFullscreen = false;
                FullscreenButtonText = "Fullscreen";
                FullscreenToggled?.Invoke(this, false);
            }

            DetachEmulatorRequested?.Invoke(this, EventArgs.Empty);
            IsEmulatorDetached = true;
            DetachButtonText = "Dock Inside App";
            StatusMessage = "Android detached to separate window";
        }
        else
        {
            var wasDetachedFullscreen = IsDetachedFullscreen;
            IsEmulatorDetached = false;
            IsDetachedFullscreen = false;
            DetachButtonText = "Separate Window";
            DetachedFullscreenButtonText = "Fullscreen";

            if (wasDetachedFullscreen)
            {
                DetachedFullscreenToggled?.Invoke(this, false);
            }

            AttachEmulatorRequested?.Invoke(this, hwnd);
            StatusMessage = "Android docked inside Android XYD";

            if (hwnd == IntPtr.Zero && (_activeDeviceId is null || !_emulatorEngine.IsDeviceRunning(_activeDeviceId)))
            {
                CleanupStoppedSession(_activeDeviceId);
            }
        }
    }

    [RelayCommand]
    private void ToggleAndroidFullscreen()
    {
        IsAndroidFullscreen = !IsAndroidFullscreen;
        FullscreenButtonText = IsAndroidFullscreen ? "Exit Fullscreen" : "Fullscreen";
        FullscreenToggled?.Invoke(this, IsAndroidFullscreen);
    }

    [RelayCommand]
    private void ToggleDetachedFullscreen()
    {
        IsDetachedFullscreen = !IsDetachedFullscreen;
        DetachedFullscreenButtonText = IsDetachedFullscreen ? "Exit Fullscreen" : "Fullscreen";
        DetachedFullscreenToggled?.Invoke(this, IsDetachedFullscreen);
    }

    [RelayCommand]
    private async Task ToggleDetachedSideToolsAsync()
    {
        IsDetachedSideToolsVisible = !IsDetachedSideToolsVisible;
        DetachedSideToolsButtonText = IsDetachedSideToolsVisible ? "Hide Tools" : "Side Tools";
        _configurationService.Current.IsDetachedSideToolsVisible = IsDetachedSideToolsVisible;
        await SaveSettingsQuietAsync();
    }

    private bool CanRunEmbeddedTerminal() => !IsTerminalBusy;

    [RelayCommand(CanExecute = nameof(CanRunEmbeddedTerminal))]
    private async Task RunEmbeddedTerminalAsync()
    {
        if (string.IsNullOrWhiteSpace(TerminalCommandInput)) return;
        var cmd = TerminalCommandInput.Trim();

        IsTerminalBusy = true;
        BeginBusy();
        try
        {
            AppendTerminal($"> {cmd}");

            var serial = await GetActiveSerialAsync();
            if (serial is null)
            {
                AppendTerminal("[Error] No running Android device connected.");
                return;
            }

            var result = await _adbService.ExecuteShellAsync(serial, cmd);
            AppendTerminal(string.IsNullOrWhiteSpace(result) ? "(ok)" : result.TrimEnd());
        }
        catch (OperationCanceledException)
        {
            AppendTerminal("[Cancelled]");
        }
        catch (Exception ex)
        {
            AppendTerminal($"[Error] {ex.Message}");
        }
        finally
        {
            IsTerminalBusy = false;
            EndBusy();
        }
    }

    [RelayCommand]
    private void ClearEmbeddedTerminal() => TerminalOutput = string.Empty;

    [RelayCommand]
    private async Task ToggleLiveLogcatAsync()
    {
        IsLiveLogcatEnabled = !IsLiveLogcatEnabled;
        LiveLogcatButtonText = IsLiveLogcatEnabled ? "Live Logcat: On" : "Live Logcat: Off";
        if (IsLiveLogcatEnabled)
        {
            var serial = await GetActiveSerialAsync();
            if (serial is not null) StartLogcatStream(serial);
        }
        else
        {
            StopLogcatStream();
        }
    }

    private void StartLogcatStream(string serial)
    {
        StopLogcatStream();
        var adbPath = Path.Combine(_sdkManager.GetSdkRoot(), "platform-tools", "adb.exe");
        if (!File.Exists(adbPath)) return;

        _logcatCts = new CancellationTokenSource();
        var ct = _logcatCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                using var proc = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = adbPath,
                        Arguments = $"-s {serial} logcat -v time -T 25",
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    }
                };
                _logcatProcess = proc;
                proc.Start();
                while (!ct.IsCancellationRequested && !proc.HasExited)
                {
                    var line = await proc.StandardOutput.ReadLineAsync(ct);
                    if (line is null) break;
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        await RunOnUiThreadAsync(() => AppendTerminal($"[Phone] {line}"));
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Logcat stream ended.");
            }
        }, ct);
    }

    private void StopLogcatStream()
    {
        _logcatCts?.Cancel();
        _logcatCts?.Dispose();
        _logcatCts = null;
        try { if (_logcatProcess is { HasExited: false }) _logcatProcess.Kill(); } catch { }
        _logcatProcess = null;
    }

    private bool CanRunSideTools() => !IsSideToolsBusy;

    [RelayCommand(CanExecute = nameof(CanRunSideTools))]
    private async Task SendAndroidKeyEventAsync(string keyCode)
    {
        if (string.IsNullOrWhiteSpace(keyCode)) return;

        IsSideToolsBusy = true;
        BeginBusy();
        try
        {
            var serial = await GetActiveSerialAsync();
            if (serial is null)
            {
                StatusMessage = "No running Android device connected.";
                return;
            }
            await _adbService.ExecuteShellAsync(serial, $"input keyevent {keyCode}");
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Key event cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Key event failed: {ex.Message}";
            _logger.LogWarning(ex, "SendAndroidKeyEvent failed for {KeyCode}", keyCode);
        }
        finally
        {
            IsSideToolsBusy = false;
            EndBusy();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunSideTools))]
    private async Task RotateAndroidAsync()
    {
        IsSideToolsBusy = true;
        BeginBusy();
        try
        {
            var serial = await GetActiveSerialAsync();
            if (serial is null)
            {
                StatusMessage = "No running Android device connected.";
                return;
            }
            var current = (await _adbService.ExecuteShellAsync(serial, "settings get system user_rotation")).Trim();
            var next = current == "1" ? "0" : "1";
            await _adbService.ExecuteShellAsync(serial, "settings put system accelerometer_rotation 0");
            await _adbService.ExecuteShellAsync(serial, $"settings put system user_rotation {next}");
            StatusMessage = $"Rotated screen (user_rotation={next})";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Rotate cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Rotate failed: {ex.Message}";
            _logger.LogWarning(ex, "RotateAndroid failed.");
        }
        finally
        {
            IsSideToolsBusy = false;
            EndBusy();
        }
    }

    public async Task HandleDroppedPathsAsync(string[] paths)
    {
        if (paths is null || paths.Length == 0) return;

        _transferBusyDepth++;
        IsTransferBusy = true;
        BeginBusy();
        try
        {
            var serial = await GetActiveSerialAsync();
            if (serial is null)
            {
                DropStatusText = "Start an Android device first before dropping files.";
                StatusMessage = DropStatusText;
                return;
            }

            TransferProgress = 0;
            var progress = new Progress<double>(p => TransferProgress = p * 100);
            foreach (var path in paths)
            {
                try
                {
                    if (File.Exists(path) && path.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) && AutoInstallDroppedApks)
                    {
                        DropStatusText = $"Installing APK: {Path.GetFileName(path)}...";
                        await _adbService.InstallApkAsync(serial, path);
                        DropStatusText = $"Installed APK: {Path.GetFileName(path)}";
                        AppendTerminal($"[APK] Installed {Path.GetFileName(path)}");
                    }
                    else
                    {
                        var dest = $"/sdcard/Download/{Path.GetFileName(path)}";
                        DropStatusText = $"Pushing {Path.GetFileName(path)} -> {dest}...";
                        await _fileTransferService.PushFileAsync(serial, path, dest, progress);
                        DropStatusText = $"Transferred {Path.GetFileName(path)} to {dest}";
                        AppendTerminal($"[Transfer] Pushed {Path.GetFileName(path)} -> {dest}");
                    }
                    StatusMessage = DropStatusText;
                }
                catch (OperationCanceledException)
                {
                    DropStatusText = "Transfer cancelled.";
                    StatusMessage = DropStatusText;
                    TransferProgress = 0;
                    break;
                }
                catch (Exception ex)
                {
                    DropStatusText = $"Transfer failed: {ex.Message}";
                    StatusMessage = DropStatusText;
                    TransferProgress = 0;
                }
            }
        }
        finally
        {
            _transferBusyDepth = Math.Max(0, _transferBusyDepth - 1);
            IsTransferBusy = _transferBusyDepth > 0;
            EndBusy();
        }
    }

    private void AppendTerminal(string text)
    {
        TerminalOutput = AppendBoundedLog(TerminalOutput, text);
    }

    private void AppendMcpLog(string text)
    {
        McpLogOutput = AppendBoundedLog(McpLogOutput, text);
    }

    private static string AppendBoundedLog(string current, string line)
    {
        var updated = string.IsNullOrEmpty(current)
            ? line + Environment.NewLine
            : current + line + Environment.NewLine;

        if (updated.Length > MaxLogChars)
        {
            var start = updated.Length - MaxLogChars;
            var nl = updated.IndexOf('\n', start);
            updated = nl >= 0 && nl + 1 < updated.Length
                ? updated[(nl + 1)..]
                : updated[start..];
        }

        // Also enforce max line count
        var lineCount = 0;
        var index = updated.Length;
        while (index > 0)
        {
            var prev = updated.LastIndexOf('\n', index - 1);
            lineCount++;
            if (lineCount > MaxLogLines)
            {
                var cut = prev >= 0 ? prev + 1 : 0;
                if (cut > 0 && cut < updated.Length)
                {
                    updated = updated[cut..];
                }
                break;
            }
            if (prev < 0) break;
            index = prev;
        }

        return updated;
    }

    private bool CanManageDevices() => !IsDevicesBusy;

    [RelayCommand(CanExecute = nameof(CanManageDevices))]
    private async Task CloneDeviceAsync(VirtualDevice? device)
    {
        if (device is null) return;
        IsDevicesBusy = true;
        BeginBusy();
        try
        {
            await _deviceManager.CloneDeviceAsync(device.Id, $"{device.Name} Copy");
            await RefreshDevicesAsync();
            StatusMessage = $"Cloned {device.Name}";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Clone cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Clone failed: {ex.Message}";
            _logger.LogError(ex, "Failed to clone device {DeviceId}", device.Id);
        }
        finally
        {
            IsDevicesBusy = false;
            EndBusy();
        }
    }

    [RelayCommand(CanExecute = nameof(CanManageDevices))]
    private async Task DeleteDeviceAsync(VirtualDevice? device)
    {
        if (device is null) return;
        IsDevicesBusy = true;
        BeginBusy();
        try
        {
            var isActive = string.Equals(device.Id, _activeDeviceId, StringComparison.OrdinalIgnoreCase);
            if (isActive)
            {
                CancelActiveBoot();
            }

            if (_emulatorEngine.IsDeviceRunning(device.Id))
            {
                _deviceTransitionStates[device.Id] = DeviceState.Stopping;
                await RefreshDevicesAsync();
                if (isActive)
                {
                    DetachEmulatorRequested?.Invoke(this, EventArgs.Empty);
                }
                await _emulatorEngine.StopDeviceAsync(device.Id);
            }

            if (isActive)
            {
                CleanupStoppedSession(device.Id);
            }

            await _deviceManager.DeleteDeviceAsync(device.Id);
            await RefreshDevicesAsync();
            StatusMessage = $"Deleted {device.Name}";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Delete cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Delete failed: {ex.Message}";
            _logger.LogError(ex, "Failed to delete device {DeviceId}", device.Id);
        }
        finally
        {
            _deviceTransitionStates.Remove(device.Id);
            IsDevicesBusy = false;
            EndBusy();
        }
    }

    [RelayCommand]
    private void OpenDeviceFolder(VirtualDevice? device)
    {
        if (device is null || !Directory.Exists(device.AvdPath)) return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = device.AvdPath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to open device folder: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanManageDevices))]
    private async Task CreateDeviceAsync()
    {
        var trimmedName = NewDeviceName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedName))
        {
            CreateDeviceWarning = "Device name cannot be empty.";
            StatusMessage = "Enter a valid device name.";
            return;
        }
        if (NewDeviceCpuCores <= 0 || NewDeviceRamMb <= 0 || NewDeviceStorageGb <= 0 ||
            NewDeviceWidth <= 0 || NewDeviceHeight <= 0 || NewDeviceDpi <= 0)
        {
            CreateDeviceWarning = "CPU cores, RAM, Storage, Width, Height, and DPI must all be greater than 0.";
            StatusMessage = "Invalid device hardware or display specifications.";
            return;
        }

        IsDevicesBusy = true;
        BeginBusy();
        try
        {
            var api = SelectedSystemImage?.ApiLevel ?? 37;
            var spec = new VirtualDevice(
                Id: trimmedName,
                Name: trimmedName,
                ProfileName: NewDeviceProfile,
                AndroidVersion: $"Android {(api >= 37 ? "17" : api.ToString(CultureInfo.InvariantCulture))}",
                ApiLevel: api,
                CpuCores: NewDeviceCpuCores,
                RamMb: NewDeviceRamMb,
                StorageGb: NewDeviceStorageGb,
                ScreenWidth: NewDeviceWidth,
                ScreenHeight: NewDeviceHeight,
                Dpi: NewDeviceDpi,
                Orientation: NewDeviceOrientation,
                GraphicsRenderer: NewDeviceRenderer,
                AvdPath: string.Empty,
                State: DeviceState.Stopped,
                CreatedAtUtc: DateTimeOffset.UtcNow,
                LastStartedAtUtc: null);

            await _deviceManager.CreateDeviceAsync(spec);
            await RefreshDevicesAsync();
            StatusMessage = $"Created virtual device '{trimmedName}'";
            NavigateTo("Devices");
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Create device cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Create device failed: {ex.Message}";
            _logger.LogError(ex, "CreateDevice failed.");
        }
        finally
        {
            IsDevicesBusy = false;
            EndBusy();
        }
    }

    private bool CanTransferFiles() => !IsTransferBusy;

    [RelayCommand(CanExecute = nameof(CanTransferFiles))]
    private async Task PushFileBrowseAsync()
    {
        var dlg = new OpenFileDialog { Title = "Select File to Push to Android", Multiselect = true };
        if (dlg.ShowDialog() == true)
        {
            await HandleDroppedPathsAsync(dlg.FileNames);
        }
    }

    [RelayCommand(CanExecute = nameof(CanTransferFiles))]
    private async Task PullFileAsync()
    {
        var remote = RemotePullPath?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(remote) || remote.EndsWith('/') || remote.EndsWith('\\'))
        {
            StatusMessage = "Specify a remote file path (not a directory) to pull.";
            return;
        }

        var fileName = Path.GetFileName(remote);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            StatusMessage = "Specify a valid remote file path to pull.";
            return;
        }

        _transferBusyDepth++;
        IsTransferBusy = true;
        BeginBusy();
        try
        {
            var serial = await GetActiveSerialAsync();
            if (serial is null)
            {
                StatusMessage = "No running Android device connected.";
                return;
            }

            TransferProgress = 0;
            var dest = Path.Combine(_configurationService.Current.ExportsPath, fileName);
            var progress = new Progress<double>(p => TransferProgress = p * 100);
            await _fileTransferService.PullFileAsync(serial, remote, dest, progress);
            StatusMessage = $"Exported to {dest}";
        }
        catch (OperationCanceledException)
        {
            TransferProgress = 0;
            StatusMessage = "Pull cancelled.";
        }
        catch (Exception ex)
        {
            TransferProgress = 0;
            StatusMessage = $"Pull failed: {ex.Message}";
            _logger.LogWarning(ex, "PullFile failed for {RemotePath}", remote);
        }
        finally
        {
            _transferBusyDepth = Math.Max(0, _transferBusyDepth - 1);
            IsTransferBusy = _transferBusyDepth > 0;
            EndBusy();
        }
    }

    [RelayCommand]
    private void OpenSharedFolder()
    {
        try
        {
            Directory.CreateDirectory(_configurationService.Current.SharedFolderPath);
            Process.Start(new ProcessStartInfo { FileName = _configurationService.Current.SharedFolderPath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to open shared folder: {ex.Message}";
        }
    }

    private bool CanManageApks() => !IsApkBusy;

    [RelayCommand(CanExecute = nameof(CanManageApks))]
    private async Task InstallApkBrowseAsync()
    {
        string? serial;
        try
        {
            serial = await GetActiveSerialAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to query device: {ex.Message}";
            return;
        }

        if (serial is null)
        {
            StatusMessage = "No running Android device connected.";
            return;
        }

        var dlg = new OpenFileDialog { Title = "Select APK to Install", Filter = "Android Package (*.apk)|*.apk" };
        if (dlg.ShowDialog() != true) return;

        _apkBusyDepth++;
        IsApkBusy = true;
        BeginBusy();
        try
        {
            StatusMessage = $"Installing {Path.GetFileName(dlg.FileName)}...";
            await _adbService.InstallApkAsync(serial, dlg.FileName);
            await RefreshPackagesCoreAsync(serial);
            StatusMessage = $"Installed {Path.GetFileName(dlg.FileName)}";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "APK installation cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"APK install failed: {ex.Message}";
            _logger.LogWarning(ex, "InstallApk failed for {Path}", dlg.FileName);
        }
        finally
        {
            _apkBusyDepth = Math.Max(0, _apkBusyDepth - 1);
            IsApkBusy = _apkBusyDepth > 0;
            EndBusy();
        }
    }

    [RelayCommand(CanExecute = nameof(CanManageApks))]
    private async Task RefreshPackagesAsync()
    {
        _apkBusyDepth++;
        IsApkBusy = true;
        BeginBusy();
        try
        {
            var serial = await GetActiveSerialAsync();
            if (serial is null)
            {
                StatusMessage = "No running Android device connected.";
                return;
            }

            await RefreshPackagesCoreAsync(serial);
            StatusMessage = $"Loaded {InstalledPackages.Count} third-party packages";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Package refresh cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to list packages: {ex.Message}";
            _logger.LogWarning(ex, "RefreshPackages failed.");
        }
        finally
        {
            _apkBusyDepth = Math.Max(0, _apkBusyDepth - 1);
            IsApkBusy = _apkBusyDepth > 0;
            EndBusy();
        }
    }

    private async Task RefreshPackagesCoreAsync(string serial)
    {
        var packages = await _adbService.ListPackagesAsync(serial);
        InstalledPackages.Clear();
        foreach (var pkg in packages) InstalledPackages.Add(pkg);
    }

    private bool CanUninstallSelectedPackage() => !IsApkBusy && !string.IsNullOrWhiteSpace(SelectedPackage);

    [RelayCommand(CanExecute = nameof(CanUninstallSelectedPackage))]
    private async Task UninstallSelectedPackageAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedPackage)) return;
        var pkg = SelectedPackage;

        _apkBusyDepth++;
        IsApkBusy = true;
        BeginBusy();
        try
        {
            var serial = await GetActiveSerialAsync();
            if (serial is null)
            {
                StatusMessage = "No running Android device connected.";
                return;
            }
            await _adbService.UninstallPackageAsync(serial, pkg);
            await RefreshPackagesCoreAsync(serial);
            StatusMessage = $"Uninstalled {pkg}";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Uninstall cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Uninstall failed: {ex.Message}";
            _logger.LogWarning(ex, "Uninstall failed for {Package}", pkg);
        }
        finally
        {
            _apkBusyDepth = Math.Max(0, _apkBusyDepth - 1);
            IsApkBusy = _apkBusyDepth > 0;
            EndBusy();
        }
    }

    private bool CanRunDevTools() => !IsDevToolsBusy;

    [RelayCommand(CanExecute = nameof(CanRunDevTools))]
    private async Task RunAdbShellAsync()
    {
        if (string.IsNullOrWhiteSpace(AdbCommandInput))
        {
            AdbCommandOutput = "Enter an ADB shell command.";
            return;
        }

        IsDevToolsBusy = true;
        BeginBusy();
        try
        {
            var serial = await GetActiveSerialAsync();
            if (serial is null)
            {
                AdbCommandOutput = "No running Android device connected.";
                return;
            }
            AdbCommandOutput = await _adbService.ExecuteShellAsync(serial, AdbCommandInput.Trim());
        }
        catch (OperationCanceledException)
        {
            AdbCommandOutput = "Command cancelled.";
        }
        catch (Exception ex)
        {
            AdbCommandOutput = $"Error: {ex.Message}";
        }
        finally
        {
            IsDevToolsBusy = false;
            EndBusy();
        }
    }

    private bool CanCaptureScreenshot() => !IsSideToolsBusy && !IsDevToolsBusy;

    [RelayCommand(CanExecute = nameof(CanCaptureScreenshot))]
    private async Task CaptureScreenshotAsync()
    {
        IsSideToolsBusy = true;
        IsDevToolsBusy = true;
        BeginBusy();
        try
        {
            var serial = await GetActiveSerialAsync();
            if (serial is null)
            {
                StatusMessage = "No running Android device connected.";
                return;
            }
            var dir = Path.Combine(_configurationService.Current.SharedFolderPath, "Screenshots");
            var path = Path.Combine(dir, $"AndroidXYD_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            await _adbService.CaptureScreenshotAsync(serial, path);
            StatusMessage = $"Screenshot saved: {path}";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Screenshot cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Screenshot failed: {ex.Message}";
            _logger.LogWarning(ex, "CaptureScreenshot failed.");
        }
        finally
        {
            IsSideToolsBusy = false;
            IsDevToolsBusy = false;
            EndBusy();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunDevTools))]
    private async Task ApplyGpsLocationAsync()
    {
        if (!double.TryParse(GpsLatitude?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) ||
            !double.TryParse(GpsLongitude?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lon) ||
            lat is < -90 or > 90 || lon is < -180 or > 180)
        {
            StatusMessage = "Enter valid numeric GPS coordinates (Latitude -90..90, Longitude -180..180).";
            return;
        }

        IsDevToolsBusy = true;
        BeginBusy();
        try
        {
            var serial = await GetActiveSerialAsync();
            if (serial is null)
            {
                StatusMessage = "No running Android device connected.";
                return;
            }
            var lonStr = lon.ToString(CultureInfo.InvariantCulture);
            var latStr = lat.ToString(CultureInfo.InvariantCulture);
            await _adbService.ExecuteEmuAsync(serial, $"geo fix {lonStr} {latStr}");
            StatusMessage = $"GPS updated to {latStr}, {lonStr}";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "GPS update cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"GPS update failed: {ex.Message}";
            _logger.LogWarning(ex, "ApplyGpsLocation failed.");
        }
        finally
        {
            IsDevToolsBusy = false;
            EndBusy();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunDevTools))]
    private async Task SaveSnapshotAsync()
    {
        var snapshotName = NewSnapshotName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(snapshotName))
        {
            StatusMessage = "Enter a valid snapshot name.";
            return;
        }

        IsDevToolsBusy = true;
        BeginBusy();
        try
        {
            var serial = await GetActiveSerialAsync();
            if (serial is null || _snapshotService is not AvdSnapshotService svc)
            {
                StatusMessage = "No running Android device connected.";
                return;
            }
            await svc.CreateSnapshotAsync(serial, snapshotName);
            if (!string.IsNullOrWhiteSpace(_activeDeviceId))
            {
                var list = await _snapshotService.ListSnapshotsAsync(_activeDeviceId);
                Snapshots.Clear();
                foreach (var s in list) Snapshots.Add(s);
            }
            StatusMessage = $"Snapshot '{snapshotName}' saved";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Snapshot save cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Snapshot save failed: {ex.Message}";
            _logger.LogWarning(ex, "SaveSnapshot failed.");
        }
        finally
        {
            IsDevToolsBusy = false;
            EndBusy();
        }
    }

    private bool CanToggleMcpServer() => !IsMcpServerBusy;

    [RelayCommand(CanExecute = nameof(CanToggleMcpServer))]
    private async Task ToggleMcpServerAsync()
    {
        if (IsMcpServerRunning)
        {
            await StopMcpServerAsync();
        }
        else
        {
            await StartMcpServerAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanToggleMcpServer))]
    private async Task StartMcpServerAsync()
    {
        if (McpPort is < 1024 or > 65535)
        {
            StatusMessage = "MCP port must be between 1024 and 65535.";
            McpServerStatus = "Invalid port (1024–65535)";
            return;
        }

        var port = McpPort;
        IsMcpServerBusy = true;
        BeginBusy();
        try
        {
            await Task.Run(() => _mcpServer.Start(port));
            IsMcpServerRunning = true;
            McpServerStatus = $"Running on {_mcpServer.EndpointUrl}";
            McpEndpointUrl = _mcpServer.EndpointUrl;
            McpConfigJson = BuildMcpConfigJson(_mcpServer.EndpointUrl);
            StatusMessage = $"Local MCP server started at {_mcpServer.EndpointUrl}";
        }
        catch (Exception ex)
        {
            IsMcpServerRunning = _mcpServer.IsRunning;
            McpServerStatus = IsMcpServerRunning ? $"Running on {_mcpServer.EndpointUrl}" : "Stopped";
            StatusMessage = $"Failed to start MCP server: {ex.Message}";
            _logger.LogWarning(ex, "Failed to start MCP server on port {Port}", port);
        }
        finally
        {
            IsMcpServerBusy = false;
            EndBusy();
        }
    }

    [RelayCommand(CanExecute = nameof(CanToggleMcpServer))]
    private async Task StopMcpServerAsync()
    {
        IsMcpServerBusy = true;
        BeginBusy();
        try
        {
            await Task.Run(() => _mcpServer.Stop());
            IsMcpServerRunning = false;
            McpServerStatus = "Stopped";
            StatusMessage = "Local MCP server stopped";
        }
        catch (Exception ex)
        {
            IsMcpServerRunning = _mcpServer.IsRunning;
            StatusMessage = $"Failed to stop MCP server: {ex.Message}";
            _logger.LogWarning(ex, "Failed to stop MCP server.");
        }
        finally
        {
            IsMcpServerBusy = false;
            EndBusy();
        }
    }

    [RelayCommand]
    private void CopyMcpConfig()
    {
        try
        {
            Clipboard.SetText(McpConfigJson);
            StatusMessage = "Copied MCP client configuration JSON to clipboard";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to copy MCP config to clipboard: {ex.Message}";
        }
    }

    private bool CanCheckUpdates() => !IsCheckingUpdates;

    [RelayCommand(CanExecute = nameof(CanCheckUpdates))]
    private async Task CheckUpdatesAsync()
    {
        IsCheckingUpdates = true;
        BeginBusy();
        try
        {
            var latest = await _updateService.CheckLatestStableVersionAsync();
            StatusMessage = latest is not null
                ? $"Update available: Android XYD v{latest}"
                : $"Android XYD v{ProductConstants.AppVersion} is up to date";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Update check cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Update check failed: {ex.Message}";
            _logger.LogWarning(ex, "CheckUpdates failed.");
        }
        finally
        {
            IsCheckingUpdates = false;
            EndBusy();
        }
    }

    [RelayCommand]
    private async Task ToggleThemeAsync()
    {
        try
        {
            _suppressThemeAutoSave = true;
            try
            {
                IsDarkTheme = !IsDarkTheme;
            }
            finally
            {
                _suppressThemeAutoSave = false;
            }

            var mode = IsDarkTheme ? AppThemeMode.Dark : AppThemeMode.Light;
            _themeService.ApplyTheme(mode);

            var settings = _configurationService.Current;
            settings.Theme = mode;
            await _configurationService.SaveAsync(settings);
            StatusMessage = $"Switched to {mode} theme";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Theme switch failed: {ex.Message}";
            _logger.LogWarning(ex, "ToggleTheme failed.");
        }
    }

    private bool CanSaveSettings() => !IsSavingSettings;

    [RelayCommand(CanExecute = nameof(CanSaveSettings))]
    private async Task SaveSettingsAsync()
    {
        var sdkPath = SdkRootPath?.Trim() ?? string.Empty;
        var devicesPath = DevicesRootPath?.Trim() ?? string.Empty;
        var sharedPath = SharedFolderPath?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(sdkPath) || string.IsNullOrWhiteSpace(devicesPath) || string.IsNullOrWhiteSpace(sharedPath))
        {
            StatusMessage = "SDK, Devices, and Shared Folder paths cannot be empty.";
            return;
        }

        IsSavingSettings = true;
        BeginBusy();
        try
        {
            SdkRootPath = sdkPath;
            DevicesRootPath = devicesPath;
            SharedFolderPath = sharedPath;

            var settings = _configurationService.Current;
            settings.Theme = IsDarkTheme ? AppThemeMode.Dark : AppThemeMode.Light;
            settings.EnableClipboardSync = EnableClipboardSync;
            settings.EnableSharedFolderSync = EnableSharedFolderSync;
            settings.AutoInstallDroppedApks = AutoInstallDroppedApks;
            _clipboardService.IsEnabled = EnableClipboardSync;
            settings.SdkPath = sdkPath;
            settings.DevicesPath = devicesPath;
            settings.SharedFolderPath = sharedPath;
            await _configurationService.SaveAsync(settings);
            _themeService.ApplyTheme(settings.Theme);

            await InitializeAsync();
            StatusMessage = "Settings saved";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Save settings cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to save settings: {ex.Message}";
            _logger.LogError(ex, "SaveSettings failed.");
        }
        finally
        {
            IsSavingSettings = false;
            EndBusy();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefreshDiagnostics))]
    private async Task RefreshDiagnosticsAsync()
    {
        try
        {
            await InitializeAsync();
            StatusMessage = "Diagnostics refreshed";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Diagnostics refresh cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Diagnostics refresh failed: {ex.Message}";
            _logger.LogWarning(ex, "RefreshDiagnostics failed.");
        }
    }

    private static string BuildMcpConfigJson(string endpointUrl) =>
        $$"""
        {
          "mcpServers": {
            "android-xyd": {
              "url": "{{endpointUrl}}"
            }
          }
        }
        """;

    private static string? ReadHostClipboardSafe()
    {
        try
        {
            var app = Application.Current;
            if (app is null) return null;
            var dispatcher = app.Dispatcher;
            if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return null;

            return dispatcher.Invoke(() => Clipboard.ContainsText() ? Clipboard.GetText() : null);
        }
        catch
        {
            return null;
        }
    }

    private static void WriteHostClipboardSafe(string text)
    {
        try
        {
            var app = Application.Current;
            if (app is null) return;
            var dispatcher = app.Dispatcher;
            if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;

            dispatcher.Invoke(() => Clipboard.SetText(text));
        }
        catch
        {
            // Clipboard may be locked by another process (CLIPBRD_E_CANT_OPEN)
        }
    }

    private static Task RunOnUiThreadAsync(Action action)
    {
        var app = Application.Current;
        if (app is null)
        {
            action();
            return Task.CompletedTask;
        }

        var dispatcher = app.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return Task.CompletedTask;
        }

        if (dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return dispatcher.InvokeAsync(action).Task;
    }

    private static Task RunOnUiThreadAsync(Func<Task> asyncAction)
    {
        var app = Application.Current;
        if (app is null)
        {
            return asyncAction();
        }

        var dispatcher = app.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return Task.CompletedTask;
        }

        if (dispatcher.CheckAccess())
        {
            return asyncAction();
        }

        return dispatcher.InvokeAsync(asyncAction).Task.Unwrap();
    }
}
