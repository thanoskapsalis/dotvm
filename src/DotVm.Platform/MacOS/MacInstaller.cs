using System.Runtime.Versioning;
using DotVm.Core;

namespace DotVm.Platform.MacOS;

/// <summary>
/// macOS: Microsoft's official .pkg, installed with `installer -pkg file -target /` into
/// /usr/local/share/dotnet. Homebrew is not used (it refuses to run as root and has no exact versions).
/// Removal mirrors dotnet-core-uninstall: delete sdk/&lt;version&gt; and forget its package receipt.
/// M3: not yet validated on real macOS.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class MacInstaller : IPlatformInstaller
{
    private readonly PlatformTarget _target;
    private readonly IFileDownloader _downloader;
    private readonly Func<string, string?> _getEnv;

    public MacInstaller(PlatformTarget target, IFileDownloader downloader, Func<string, string?> getEnv)
    {
        _target = target;
        _downloader = downloader;
        _getEnv = getEnv;
    }

    public string ManagedRoot => "/usr/local/share/dotnet";

    public IReadOnlyList<InstalledSdk> ListInstalled()
    {
        var roots = new List<DotnetRoot> { new(ManagedRoot, InstallSources.Pkg) };
        roots.AddRange(SdkDiscovery.HomebrewRoots(["/opt/homebrew/Cellar", "/usr/local/Cellar"]));
        if (_getEnv("HOME") is { Length: > 0 } home)
        {
            roots.Add(new DotnetRoot(Path.Combine(home, ".dotnet"), InstallSources.User));
        }

        var result = new List<InstalledSdk>();
        foreach (var root in SdkDiscovery.Normalize(roots))
        {
            var arch = BinaryArchitecture.Detect(Path.Combine(root.Path, "dotnet"));
            var managed = root.Source == InstallSources.Pkg;
            foreach (var version in SdkDiscovery.ScanSdks(root.Path))
            {
                result.Add(managed
                    ? new InstalledSdk(version, arch, InstallSources.Pkg, root.Path, Removable: true)
                    : new InstalledSdk(version, arch, root.Source, root.Path, Removable: false, SdkDiscovery.RemoveHint(root.Source, version, root.Path)));
            }
        }

        return result.OrderByDescending(s => s.Version).ToList();
    }

    public IReadOnlyList<string> GetPreInstallWarnings() => [];

    public async Task InstallAsync(ResolvedSdk sdk, IProgress<string> log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sdk);
        ArgumentNullException.ThrowIfNull(log);
        var file = sdk.SelectFile(_target);
        var temp = Directory.CreateTempSubdirectory("dotvm-");
        try
        {
            var pkg = await Downloads.DownloadVerifiedAsync(_downloader, file, temp.FullName, log, cancellationToken).ConfigureAwait(false);
            log.Report("Running the .NET SDK installer...");
            var result = await ProcessRunner.RunAsync("/usr/sbin/installer", ["-pkg", pkg, "-target", "/"], cancellationToken).ConfigureAwait(false)
                         ?? throw new DotVmException("Could not start /usr/sbin/installer.");
            if (result.ExitCode != 0)
            {
                throw new DotVmException($"The .NET SDK installer failed (exit code {result.ExitCode}):{Environment.NewLine}{result.Output.Trim()}");
            }
        }
        finally
        {
            FileSystemUtil.TryDeleteDirectory(temp.FullName);
        }

        log.Report($"Installed .NET SDK {sdk.Version} into {ManagedRoot}.");
    }

    public async Task RemoveAsync(SdkVersion version, IProgress<string> log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(log);
        var sdkDir = Path.Combine(ManagedRoot, "sdk", version.ToString());
        if (!Directory.Exists(sdkDir))
        {
            throw new DotVmException($".NET SDK {version} is not installed in {ManagedRoot}.", ExitCodes.NotFound);
        }

        Directory.Delete(sdkDir, recursive: true);

        var pkgs = await ProcessRunner.RunAsync("/usr/sbin/pkgutil", ["--pkgs"], cancellationToken).ConfigureAwait(false);
        var receipt = $"com.microsoft.dotnet.dev.{version}.component";
        foreach (var id in (pkgs?.Output ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                     .Where(id => id.StartsWith(receipt, StringComparison.Ordinal)))
        {
            await ProcessRunner.RunAsync("/usr/sbin/pkgutil", ["--forget", id], cancellationToken).ConfigureAwait(false);
        }

        log.Report($"Removed .NET SDK {version}.");
    }
}
