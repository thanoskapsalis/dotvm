using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DotVm.Core;
using DotVm.Core.Metadata;
using DotVm.Platform.Linux;

namespace DotVm.Integration.Tests;

/// <summary>
/// Real network, real Microsoft downloads. Opt-in: DOTVM_INTEGRATION=1.
/// Uses .NET 9 (the major the maintainer doesn't use day-to-day).
/// Installs go to a temp folder, so no root is needed.
/// </summary>
public sealed class LiveTests
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(20) };

    private static void RequireOptIn() =>
        Assert.SkipUnless(Environment.GetEnvironmentVariable("DOTVM_INTEGRATION") == "1", "Set DOTVM_INTEGRATION=1 to run live tests.");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Metadata_Resolves_Major9_ToStableSdkWithHashes()
    {
        RequireOptIn();
        var resolver = new SdkResolver(new HttpReleaseMetadataSource(Http));

        var sdk = await resolver.ResolveAsync(VersionSpec.Parse("9"), Ct);

        Assert.Equal(9, sdk.Version.Major);
        Assert.False(sdk.Version.IsPrerelease);
        foreach (var target in new[]
                 {
                     new PlatformTarget(OsKind.Linux, Architecture.X64), new PlatformTarget(OsKind.Linux, Architecture.Arm64),
                     new PlatformTarget(OsKind.MacOS, Architecture.X64), new PlatformTarget(OsKind.MacOS, Architecture.Arm64),
                     new PlatformTarget(OsKind.Windows, Architecture.X64), new PlatformTarget(OsKind.Windows, Architecture.Arm64),
                 })
        {
            var file = sdk.SelectFile(target);
            Assert.Equal(128, file.Hash!.Length);
            Assert.StartsWith("https://", file.Url, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Metadata_Resolves_FeatureBand_And_Exact()
    {
        RequireOptIn();
        var resolver = new SdkResolver(new HttpReleaseMetadataSource(Http));

        var band = await resolver.ResolveAsync(VersionSpec.Parse("9.0.1xx"), Ct);
        Assert.Equal(1, band.Version.FeatureBand);

        var exact = await resolver.ResolveAsync(VersionSpec.Parse("9.0.100"), Ct);
        Assert.Equal("9.0.100", exact.Version.ToString());
    }

    [Fact]
    [SupportedOSPlatform("linux")]
    public async Task Linux_Install_Run_Remove_Reinstall_Remove_DotNet9()
    {
        RequireOptIn();
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only");

        var temp = Directory.CreateTempSubdirectory("dotvm-live-").FullName;
        try
        {
            var paths = new LinuxPaths(
                Path.Combine(temp, "usr/local/share/dotnet"),
                Path.Combine(temp, "usr/local/bin/dotnet"),
                Path.Combine(temp, "etc/dotnet/install_location"),
                DistroRoots: [], HomebrewCellars: [], UserHomes: []);
            var target = PlatformTarget.Detect();
            var downloader = new CachingDownloader(new HttpFileDownloader(Http), Path.Combine(temp, "cache"));
            var installer = new LinuxInstaller(paths, target, downloader, _ => null);
            var log = new Log();

            var sdk = await new SdkResolver(new HttpReleaseMetadataSource(Http)).ResolveAsync(VersionSpec.Parse("9"), Ct);

            // install
            await installer.InstallAsync(sdk, log, Ct);
            var listed = Assert.Single(installer.ListInstalled());
            Assert.Equal((sdk.Version, InstallSources.DotVm, true), (listed.Version, listed.Source, listed.Removable));
            Assert.Equal(target.ArchMoniker, listed.Architecture);
            Assert.Contains(sdk.Version.ToString(), await RunDotnet(paths.BinLink, "--list-sdks"), StringComparison.Ordinal);
            Assert.Contains(sdk.Version.ToString(), await RunDotnet(paths.BinLink, "--version"), StringComparison.Ordinal);

            // remove
            await installer.RemoveAsync(sdk.Version, log, Ct);
            Assert.Empty(installer.ListInstalled());
            Assert.False(Directory.Exists(paths.InstallRoot));
            Assert.False(File.Exists(paths.BinLink));

            // reinstall
            await installer.InstallAsync(sdk, log, Ct);
            Assert.Contains(sdk.Version.ToString(), await RunDotnet(paths.BinLink, "--list-sdks"), StringComparison.Ordinal);

            await installer.RemoveAsync(sdk.Version, log, Ct);
            Assert.False(Directory.Exists(paths.InstallRoot));
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    private static async Task<string> RunDotnet(string dotnet, string argument)
    {
        var info = new ProcessStartInfo(dotnet, argument)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        info.Environment["DOTNET_NOLOGO"] = "1";
        info.Environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";
        info.Environment.Remove("DOTNET_ROOT");
        using var process = Process.Start(info)!;
        var output = await process.StandardOutput.ReadToEndAsync(Ct);
        var error = await process.StandardError.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        Assert.True(process.ExitCode == 0, $"dotnet {argument} failed ({process.ExitCode}): {output}{error}");
        return output;
    }

    private sealed class Log : IProgress<string>
    {
        public void Report(string value) => TestContext.Current.SendDiagnosticMessage(value);
    }

    /// <summary>Downloads each URL once per test run (the reinstall reuses it, still hash-verified).</summary>
    private sealed class CachingDownloader(IFileDownloader inner, string cacheDir) : IFileDownloader
    {
        public async Task DownloadAsync(Uri url, string destinationPath, IProgress<string>? log, CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(cacheDir);
            var cached = Path.Combine(cacheDir, Path.GetFileName(url.LocalPath));
            if (!File.Exists(cached))
            {
                await inner.DownloadAsync(url, cached, log, cancellationToken);
            }

            File.Copy(cached, destinationPath);
        }
    }
}
