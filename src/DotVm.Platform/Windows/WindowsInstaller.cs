using System.Globalization;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using DotVm.Core;
using Microsoft.Win32;

namespace DotVm.Platform.Windows;

/// <summary>
/// Windows: winget when it is installed (preferred), otherwise Microsoft's official SDK installer (.exe)
/// run with /quiet /norestart. Removal uses winget, or the installer bundle registered in
/// Add/Remove Programs (same approach as dotnet-core-uninstall). M2: not yet validated on real Windows.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class WindowsInstaller : IPlatformInstaller
{
    private const int RebootRequired = 3010;
    private const int UserCancelled = 1602;

    private readonly PlatformTarget _target;
    private readonly IFileDownloader _downloader;
    private bool? _wingetAvailable;

    public WindowsInstaller(PlatformTarget target, IFileDownloader downloader)
    {
        _target = target;
        _downloader = downloader;
        ManagedRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");
    }

    public string ManagedRoot { get; }

    public IReadOnlyList<InstalledSdk> ListInstalled()
    {
        var registered = RegisteredSdks();
        var all = SdkDiscovery.ScanSdks(ManagedRoot);
        var arch = BinaryArchitecture.Detect(Path.Combine(ManagedRoot, "dotnet.exe"));
        var protectedByVs = VisualStudioProtected(all, registered);

        var result = new List<InstalledSdk>();
        foreach (var version in all)
        {
            registered.TryGetValue(version.ToString(), out var entry);
            if (entry is { FromVisualStudio: true } || protectedByVs.Contains(version))
            {
                result.Add(new InstalledSdk(version, arch, entry is { FromVisualStudio: true } ? InstallSources.VisualStudio : InstallSources.Installer,
                    ManagedRoot, Removable: false,
                    "Visual Studio probably needs it (the newest SDK of its .NET version, or installed by Visual Studio); remove it with the Visual Studio Installer if you're sure"));
            }
            else
            {
                result.Add(new InstalledSdk(version, arch, InstallSources.Installer, ManagedRoot, Removable: true));
            }
        }

        var userRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "dotnet");
        foreach (var version in SdkDiscovery.ScanSdks(userRoot))
        {
            result.Add(new InstalledSdk(version, arch, InstallSources.User, userRoot, Removable: false,
                SdkDiscovery.RemoveHint(InstallSources.User, version, userRoot)));
        }

        return result.OrderByDescending(s => s.Version).ToList();
    }

    public IReadOnlyList<string> GetPreInstallWarnings() => [];

    public async Task InstallAsync(ResolvedSdk sdk, IProgress<string> log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sdk);
        ArgumentNullException.ThrowIfNull(log);

        if (await IsWingetAvailableAsync(cancellationToken).ConfigureAwait(false))
        {
            log.Report($"Installing .NET SDK {sdk.Version} with winget...");
            var result = await ProcessRunner.RunAsync("winget",
            [
                "install", "--id", WingetId(sdk.Version), "--version", sdk.Version.ToString(), "--exact",
                "--silent", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity",
            ], cancellationToken).ConfigureAwait(false);

            if (result is { ExitCode: 0 } && SdkInstalled(sdk.Version))
            {
                log.Report($"Installed .NET SDK {sdk.Version} with winget.");
                return;
            }

            log.Report($"winget could not install {sdk.Version} (exit code 0x{result?.ExitCode:X8}); falling back to Microsoft's installer.");
        }

        var file = sdk.SelectFile(_target);
        var temp = Directory.CreateTempSubdirectory("dotvm-");
        try
        {
            var installer = await Downloads.DownloadVerifiedAsync(_downloader, file, temp.FullName, log, cancellationToken).ConfigureAwait(false);
            log.Report("Running the .NET SDK installer (quiet)...");
            var result = await ProcessRunner.RunAsync(installer, ["/install", "/quiet", "/norestart"], cancellationToken).ConfigureAwait(false)
                         ?? throw new DotVmException($"Could not start {installer}.");
            HandleInstallerExitCode(result.ExitCode, "install", sdk.Version, log);
        }
        finally
        {
            FileSystemUtil.TryDeleteDirectory(temp.FullName);
        }

        log.Report($"Installed .NET SDK {sdk.Version}.");
    }

    public async Task RemoveAsync(SdkVersion version, IProgress<string> log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(log);

        var installed = ListInstalled().FirstOrDefault(s => s.Version == version && FileSystemUtil.PathEquals(s.Root, ManagedRoot))
                        ?? throw new DotVmException($".NET SDK {version} is not installed in {ManagedRoot}.", ExitCodes.NotFound);
        if (!installed.Removable)
        {
            throw new DotVmException($"Cannot remove .NET SDK {version}: {installed.NotRemovableReason}.", ExitCodes.Refused);
        }

        if (await IsWingetAvailableAsync(cancellationToken).ConfigureAwait(false))
        {
            log.Report($"Removing .NET SDK {version} with winget...");
            var result = await ProcessRunner.RunAsync("winget",
            [
                "uninstall", "--id", WingetId(version), "--version", version.ToString(), "--exact",
                "--silent", "--disable-interactivity",
            ], cancellationToken).ConfigureAwait(false);

            if (result is { ExitCode: 0 } && !SdkInstalled(version))
            {
                log.Report($"Removed .NET SDK {version}.");
                return;
            }

            log.Report($"winget could not remove {version}; using the registered uninstaller instead.");
        }

        if (!RegisteredSdks().TryGetValue(version.ToString(), out var entry) || entry.BundleCachePath is null || !File.Exists(entry.BundleCachePath))
        {
            throw new DotVmException($"No registered uninstaller was found for .NET SDK {version}.", ExitCodes.NotFound);
        }

        var uninstall = await ProcessRunner.RunAsync(entry.BundleCachePath, ["/uninstall", "/quiet", "/norestart"], cancellationToken).ConfigureAwait(false)
                        ?? throw new DotVmException($"Could not start {entry.BundleCachePath}.");
        HandleInstallerExitCode(uninstall.ExitCode, "uninstall", version, log);
        log.Report($"Removed .NET SDK {version}.");
    }

    private static void HandleInstallerExitCode(int exitCode, string action, SdkVersion version, IProgress<string> log)
    {
        switch (exitCode)
        {
            case 0:
                return;
            case RebootRequired:
                log.Report("Windows needs a restart to finish. dotvm did not restart your computer.");
                return;
            case UserCancelled:
                throw new DotVmException($"The {action} of .NET SDK {version} was cancelled.", ExitCodes.Cancelled);
            default:
                throw new DotVmException(
                    $"The .NET SDK {action} failed with exit code {exitCode.ToString(CultureInfo.InvariantCulture)}. See the logs in %TEMP% (dd_dotnet_*.log).");
        }
    }

    private bool SdkInstalled(SdkVersion version) =>
        File.Exists(Path.Combine(ManagedRoot, "sdk", version.ToString(), "dotnet.dll"));

    private static string WingetId(SdkVersion version) =>
        string.Create(CultureInfo.InvariantCulture, $"Microsoft.DotNet.SDK.{version.Major}");

    private async Task<bool> IsWingetAvailableAsync(CancellationToken cancellationToken)
    {
        _wingetAvailable ??= await ProcessRunner.RunAsync("winget", ["--version"], cancellationToken).ConfigureAwait(false) is { ExitCode: 0 };
        return _wingetAvailable.Value;
    }

    // ---------------------------------------------------------------- registry

    private sealed record RegistryEntry(string Version, string Architecture, bool FromVisualStudio, string? BundleCachePath);

    private Dictionary<string, RegistryEntry> RegisteredSdks()
    {
        var result = new Dictionary<string, RegistryEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var uninstall = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if (uninstall is null) continue;

            foreach (var name in uninstall.GetSubKeyNames())
            {
                using var key = uninstall.OpenSubKey(name);
                if (key?.GetValue("DisplayName") is not string displayName) continue;
                var match = SdkDisplayName().Match(displayName);
                if (!match.Success || !string.Equals(match.Groups["arch"].Value, _target.ArchMoniker, StringComparison.OrdinalIgnoreCase)) continue;

                var entry = new RegistryEntry(
                    match.Groups["version"].Value,
                    match.Groups["arch"].Value,
                    displayName.Contains("Visual Studio", StringComparison.OrdinalIgnoreCase),
                    key.GetValue("BundleCachePath") as string);

                // Prefer bundle entries (they carry the uninstaller) over the MSI component entries.
                if (!result.TryGetValue(entry.Version, out var existing) || (existing.BundleCachePath is null && entry.BundleCachePath is not null))
                {
                    result[entry.Version] = entry;
                }
            }
        }

        return result;
    }

    /// <summary>
    /// dotnet-core-uninstall's default: when Visual Studio is installed, keep the newest SDK of each
    /// .NET version (major.minor), because Visual Studio's MSBuild resolves the latest one.
    /// </summary>
    private static HashSet<SdkVersion> VisualStudioProtected(IReadOnlyList<SdkVersion> sdks, Dictionary<string, RegistryEntry> registered)
    {
        var vsInstaller = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer", "vswhere.exe");
        var vsPresent = File.Exists(vsInstaller) || registered.Values.Any(r => r.FromVisualStudio);
        if (!vsPresent)
        {
            return [];
        }

        return sdks.GroupBy(s => (s.Major, s.Minor)).Select(g => g.Max()!).ToHashSet();
    }

    [GeneratedRegex(@"^Microsoft \.NET( Core)? SDK (?<version>\d+\.\d+\.\d+(-[\w.\-]+)?) \((?<arch>x64|x86|arm64)\)", RegexOptions.CultureInvariant)]
    private static partial Regex SdkDisplayName();
}
