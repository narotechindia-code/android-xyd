using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AndroidXYD.SharedContracts.Models;
using AndroidXYD.SharedContracts.Services;
using Microsoft.Extensions.Logging;

namespace AndroidXYD.SDKManager;

public sealed partial class ManagedSdkManager : ISdkManager
{
    private readonly IConfigurationService _configurationService;
    private readonly ILogger<ManagedSdkManager> _logger;

    public ManagedSdkManager(
        IConfigurationService configurationService,
        ILogger<ManagedSdkManager> logger)
    {
        _configurationService = configurationService;
        _logger = logger;
    }

    public string GetSdkRoot()
    {
        var configured = _configurationService.Current.SdkPath;
        if (!string.IsNullOrWhiteSpace(configured) && IsValidSdkRoot(configured))
        {
            return configured;
        }

        // Bundled payload relative to executable directory
        var bundled = Path.Combine(AppContext.BaseDirectory, "payload", "sdk");
        if (IsValidSdkRoot(bundled))
        {
            return bundled;
        }

        // Configured development/resource SDK directory (X:\NaroLibSpace\AndroidSDK\Sdk)
        const string devSdk = @"X:\NaroLibSpace\AndroidSDK\Sdk";
        if (IsValidSdkRoot(devSdk))
        {
            return devSdk;
        }

        return configured;
    }

    public Task<IReadOnlyList<SdkComponentInfo>> GetInstalledComponentsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var root = GetSdkRoot();

        var components = new List<SdkComponentInfo>
        {
            InspectFolder(root, "emulator", "Android Emulator Engine"),
            InspectFolder(root, "platform-tools", "Android SDK Platform-Tools (ADB)"),
            InspectFolder(root, "cmdline-tools", "Android SDK Command-line Tools"),
            InspectFolder(root, "platforms", "Android SDK Platforms"),
            InspectFolder(root, "build-tools", "Android SDK Build-Tools"),
            InspectFolder(root, "system-images", "Android System Images")
        };

        return Task.FromResult<IReadOnlyList<SdkComponentInfo>>(components);
    }

    public Task<IReadOnlyList<SystemImageInfo>> GetAvailableSystemImagesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var root = GetSdkRoot();
        var imagesRoot = Path.Combine(root, "system-images");
        var results = new List<SystemImageInfo>();

        if (!Directory.Exists(imagesRoot))
        {
            return Task.FromResult<IReadOnlyList<SystemImageInfo>>(results);
        }

        foreach (var apiDir in Directory.EnumerateDirectories(imagesRoot))
        {
            var apiFolderName = Path.GetFileName(apiDir);
            var isPreviewOrBeta = apiFolderName.Contains("beta", StringComparison.OrdinalIgnoreCase) ||
                                  apiFolderName.Contains("preview", StringComparison.OrdinalIgnoreCase) ||
                                  apiFolderName.Contains("dp", StringComparison.OrdinalIgnoreCase);

            var apiMatch = ApiLevelRegex().Match(apiFolderName);
            var apiLevel = apiMatch.Success && int.TryParse(apiMatch.Groups[1].Value, out var parsed) ? parsed : 0;

            foreach (var variantDir in Directory.EnumerateDirectories(apiDir))
            {
                var variant = Path.GetFileName(variantDir);
                foreach (var abiDir in Directory.EnumerateDirectories(variantDir))
                {
                    var abi = Path.GetFileName(abiDir);
                    if (!File.Exists(Path.Combine(abiDir, "system.img")) &&
                        !File.Exists(Path.Combine(abiDir, "super.img")))
                    {
                        continue;
                    }

                    var pkgId = $"system-images;{apiFolderName};{variant};{abi}";
                    results.Add(new SystemImageInfo(
                        PackageId: pkgId,
                        ApiLevelLabel: apiFolderName,
                        ApiLevel: apiLevel,
                        Variant: variant,
                        Abi: abi,
                        InstallPath: abiDir,
                        IsPreviewOrBeta: isPreviewOrBeta));
                }
            }
        }

        var ordered = results
            .OrderByDescending(i => !i.IsPreviewOrBeta)
            .ThenByDescending(i => i.ApiLevel)
            .ThenBy(i => i.Variant, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Task.FromResult<IReadOnlyList<SystemImageInfo>>(ordered);
    }

    public async Task<bool> ValidateSdkInstallationAsync(CancellationToken cancellationToken = default)
    {
        var root = GetSdkRoot();
        var hasAdb = File.Exists(Path.Combine(root, "platform-tools", "adb.exe"));
        var hasEmulator = File.Exists(Path.Combine(root, "emulator", "emulator.exe"));
        var images = await GetAvailableSystemImagesAsync(cancellationToken);

        _logger.LogInformation("SDK validation at {SdkRoot}: ADB={HasAdb}, Emulator={HasEmulator}, SystemImages={ImageCount}",
            root, hasAdb, hasEmulator, images.Count);

        return hasAdb && hasEmulator && images.Count > 0;
    }

    public async Task<IReadOnlyList<string>> GetMissingRequiredComponentsAsync(CancellationToken cancellationToken = default)
    {
        var missing = new List<string>();
        var root = GetSdkRoot();

        if (!File.Exists(Path.Combine(root, "platform-tools", "adb.exe")))
        {
            missing.Add("Android SDK Platform-Tools (ADB)");
        }
        if (!File.Exists(Path.Combine(root, "emulator", "emulator.exe")))
        {
            missing.Add("Android Emulator Engine");
        }
        var images = await GetAvailableSystemImagesAsync(cancellationToken);
        if (images.Count == 0)
        {
            missing.Add("Android 17 (API 37) x86_64 System Image");
        }

        return missing;
    }

    public async Task<bool> TryProvisionFromBundledPayloadAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var payloadDir = Path.Combine(AppContext.BaseDirectory, "payload");
        if (!Directory.Exists(payloadDir))
        {
            return false;
        }

        var targetSdk = _configurationService.Current.SdkPath;
        if (string.IsNullOrWhiteSpace(targetSdk))
        {
            targetSdk = SharedContracts.ProductConstants.DefaultSdkDirectory;
        }

        Directory.CreateDirectory(targetSdk);
        var folders = new[] { "emulator", "platform-tools", "command-line-tools", "platforms", "system-images" };

        foreach (var folder in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var src = Path.Combine(payloadDir, folder);
            if (!Directory.Exists(src)) continue;

            var destFolderName = folder == "command-line-tools" ? "cmdline-tools" : folder;
            var dst = Path.Combine(targetSdk, destFolderName);
            progress?.Report($"Installing {destFolderName}...");
            await Task.Run(() => CopyDirectoryRecursive(src, dst), cancellationToken);
        }

        var settings = _configurationService.Current;
        settings.SdkPath = targetSdk;
        await _configurationService.SaveAsync(settings, cancellationToken);
        return await ValidateSdkInstallationAsync(cancellationToken);
    }

    public async Task<bool> InstallSdkOnlineAsync(
        string targetSdkRoot,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(targetSdkRoot))
        {
            targetSdkRoot = SharedContracts.ProductConstants.DefaultSdkDirectory;
        }

        Directory.CreateDirectory(targetSdkRoot);
        var cmdlineLatestDir = Path.Combine(targetSdkRoot, "cmdline-tools", "latest");
        var sdkMgrBat = Path.Combine(cmdlineLatestDir, "bin", "sdkmanager.bat");

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };

        if (!File.Exists(sdkMgrBat))
        {
            progress?.Report((3, "Discovering latest Android SDK command-line tools..."));
            var cmdToolsUrl = await ResolveLatestCommandLineToolsUrlAsync(http, cancellationToken);
            var tempZip = Path.Combine(Path.GetTempPath(), $"android-cmdlinetools-{Guid.NewGuid():N}.zip");

            try
            {
                progress?.Report((5, "Downloading Android SDK command-line tools..."));
                using (var resp = await http.GetAsync(cmdToolsUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
                {
                    resp.EnsureSuccessStatusCode();
                    var total = resp.Content.Headers.ContentLength ?? -1L;
                    await using var netStream = await resp.Content.ReadAsStreamAsync(cancellationToken);
                    await using var fs = File.Create(tempZip);
                    var buffer = new byte[81920];
                    long readTotal = 0;
                    int read;
                    while ((read = await netStream.ReadAsync(buffer, cancellationToken)) > 0)
                    {
                        await fs.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        readTotal += read;
                        if (total > 0)
                        {
                            double pct = 5 + (20.0 * readTotal / total);
                            progress?.Report((pct, $"Downloading command-line tools ({readTotal / (1024 * 1024)} MB)..."));
                        }
                    }
                }

                progress?.Report((26, "Extracting command-line tools..."));
                var extractTemp = Path.Combine(Path.GetTempPath(), $"android-cmdextract-{Guid.NewGuid():N}");
                ZipFile.ExtractToDirectory(tempZip, extractTemp, overwriteFiles: true);
                var extractedRoot = Path.Combine(extractTemp, "cmdline-tools");
                if (!Directory.Exists(extractedRoot))
                {
                    extractedRoot = Directory.EnumerateDirectories(extractTemp).First();
                }

                if (Directory.Exists(cmdlineLatestDir)) Directory.Delete(cmdlineLatestDir, recursive: true);
                Directory.CreateDirectory(Path.GetDirectoryName(cmdlineLatestDir)!);
                CopyDirectoryRecursive(extractedRoot, cmdlineLatestDir);
                try { Directory.Delete(extractTemp, recursive: true); } catch { }
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            }
        }

        if (!File.Exists(sdkMgrBat))
        {
            throw new FileNotFoundException("sdkmanager.bat was not found after extracting command-line tools.", sdkMgrBat);
        }

        progress?.Report((32, "Accepting Android SDK licenses..."));
        await RunSdkManagerAsync(sdkMgrBat, $"--sdk_root=\"{targetSdkRoot}\" --licenses", acceptLicenses: true, null, cancellationToken);

        var packages = new[]
        {
            ("platform-tools", "Downloading ADB & Platform-Tools...", 35.0, 50.0),
            ("emulator", "Downloading Android Emulator Engine...", 50.0, 70.0),
            ("platforms;android-37.0", "Downloading Android 17 (API 37) Platform...", 70.0, 80.0),
            ("system-images;android-37.0;default;x86_64", "Downloading Android 17 (API 37) x86_64 System Image...", 80.0, 98.0)
        };

        foreach (var (pkg, label, startPct, endPct) in packages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report((startPct, label));
            var pkgProgress = new Progress<double>(subPct =>
            {
                double overall = startPct + ((endPct - startPct) * Math.Clamp(subPct, 0, 100) / 100.0);
                progress?.Report((overall, $"{label} ({subPct:0}%)"));
            });
            await RunSdkManagerAsync(sdkMgrBat, $"--sdk_root=\"{targetSdkRoot}\" \"{pkg}\"", acceptLicenses: false, pkgProgress, cancellationToken);
        }

        var settings = _configurationService.Current;
        settings.SdkPath = targetSdkRoot;
        await _configurationService.SaveAsync(settings, cancellationToken);

        progress?.Report((100, "Android SDK & Android 17 system image installed!"));
        return await ValidateSdkInstallationAsync(cancellationToken);
    }

    private static async Task<string> ResolveLatestCommandLineToolsUrlAsync(HttpClient http, CancellationToken ct)
    {
        const string fallbackUrl = "https://dl.google.com/android/repository/commandlinetools-win-11076708_latest.zip";
        try
        {
            var xmlText = await http.GetStringAsync("https://dl.google.com/android/repository/repository2-3.xml", ct);
            var doc = XDocument.Parse(xmlText);
            var pkg = doc.Descendants().FirstOrDefault(e =>
                e.Name.LocalName == "remotePackage" &&
                string.Equals((string?)e.Attribute("path"), "cmdline-tools;latest", StringComparison.OrdinalIgnoreCase));

            var winUrl = pkg?.Descendants().Where(e => e.Name.LocalName == "archive")
                .FirstOrDefault(a => a.Descendants().Any(h => h.Name.LocalName == "host-os" && h.Value == "windows"))
                ?.Descendants().FirstOrDefault(u => u.Name.LocalName == "url")?.Value;

            if (!string.IsNullOrWhiteSpace(winUrl))
            {
                return winUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    ? winUrl
                    : $"https://dl.google.com/android/repository/{winUrl.TrimStart('/')}";
            }
        }
        catch
        {
            // Fallback to known stable Google commandlinetools archive
        }
        return fallbackUrl;
    }

    private static async Task RunSdkManagerAsync(
        string sdkMgrBat,
        string arguments,
        bool acceptLicenses,
        IProgress<double>? percentProgress,
        CancellationToken ct)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"\"{sdkMgrBat}\" {arguments}\"",
                RedirectStandardInput = acceptLicenses,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        proc.OutputDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data) || percentProgress is null) return;
            var match = PercentRegex().Match(e.Data);
            if (match.Success && double.TryParse(match.Groups[1].Value, out var pct))
            {
                percentProgress.Report(pct);
            }
        };

        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        if (acceptLicenses)
        {
            for (int i = 0; i < 25; i++)
            {
                await proc.StandardInput.WriteLineAsync("y");
            }
            proc.StandardInput.Close();
        }

        await proc.WaitForExitAsync(ct);
        if (!acceptLicenses && proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"sdkmanager exited with code {proc.ExitCode} for {arguments}");
        }
    }

    [GeneratedRegex(@"(\d+(?:\.\d+)?)%")]
    private static partial Regex PercentRegex();

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), overwrite: true);
        }
        foreach (var dir in Directory.EnumerateDirectories(sourceDir))
        {
            CopyDirectoryRecursive(dir, Path.Combine(targetDir, Path.GetFileName(dir)));
        }
    }

    private static bool IsValidSdkRoot(string path) =>
        Directory.Exists(path) &&
        (Directory.Exists(Path.Combine(path, "platform-tools")) ||
         Directory.Exists(Path.Combine(path, "emulator")));

    private static SdkComponentInfo InspectFolder(string root, string folder, string displayName)
    {
        var fullPath = Path.Combine(root, folder);
        var exists = Directory.Exists(fullPath) && Directory.EnumerateFileSystemEntries(fullPath).Any();
        var version = exists ? ReadRevisionFromProperties(fullPath) ?? "Installed" : "Not Installed";
        return new SdkComponentInfo(
            Id: folder,
            DisplayName: displayName,
            Version: version,
            InstallPath: fullPath,
            IsInstalled: exists,
            LicenseName: null,
            Sha256: null);
    }

    private static string? ReadRevisionFromProperties(string componentDir)
    {
        var candidates = new[] { Path.Combine(componentDir, "source.properties") }
            .Concat(Directory.EnumerateFiles(componentDir, "source.properties", new EnumerationOptions { MaxRecursionDepth = 2, RecurseSubdirectories = true }));

        foreach (var propFile in candidates)
        {
            if (!File.Exists(propFile)) continue;
            foreach (var line in File.ReadLines(propFile))
            {
                if (line.StartsWith("Pkg.Revision=", StringComparison.OrdinalIgnoreCase))
                {
                    return line["Pkg.Revision=".Length..].Trim();
                }
            }
        }
        return null;
    }

    [GeneratedRegex(@"android-(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ApiLevelRegex();
}
