using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DotVm.Core;
using DotVm.Core.Metadata;
using DotVm.Platform.Linux;

namespace DotVm.Tests.Platform;

[SupportedOSPlatform("linux")]
public sealed class LinuxInstallerTests : IDisposable
{
    private readonly TempDir _temp;
    private readonly FakeDownloader _downloader = new();
    private readonly List<string> _log = [];
    private readonly LinuxPaths _paths;
    private readonly LinuxInstaller _installer;

    public LinuxInstallerTests()
    {
        // Skip before creating the temp dir: a skip throws from the constructor, so Dispose never runs.
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only");
        _temp = new TempDir();
        _paths = new LinuxPaths(
            InstallRoot: _temp.Combine("usr", "local", "share", "dotnet"),
            BinLink: _temp.Combine("usr", "local", "bin", "dotnet"),
            InstallLocationFile: _temp.Combine("etc", "dotnet", "install_location"),
            DistroRoots: [_temp.Combine("usr", "lib64", "dotnet")],
            HomebrewCellars: [],
            UserHomes: []);
        _installer = Create(_paths);
    }

    public void Dispose() => _temp.Dispose();

    private LinuxInstaller Create(LinuxPaths paths) =>
        new(paths, new PlatformTarget(OsKind.Linux, Architecture.X64), _downloader, _ => null);

    private IProgress<string> Log => new Collect(_log);

    private sealed class Collect(List<string> sink) : IProgress<string>
    {
        public void Report(string value) => sink.Add(value);
    }

    private async Task<ResolvedSdk> Archive(string sdk, string runtime, string? hostMarker = null, bool corruptHash = false)
    {
        var archives = Directory.CreateDirectory(_temp.Combine("archives")).FullName;
        var path = FakeSdkArchive.Create(archives, sdk, runtime, hostMarker);
        var url = $"https://example.test/{sdk}/dotnet-sdk-{sdk}-linux-x64.tar.gz";
        _downloader.Register(url, path);
        var hash = corruptHash ? new string('0', 128) : await Downloads.ComputeSha512Async(path, CancellationToken.None);
        return new ResolvedSdk(SdkVersion.Parse(sdk), runtime,
            [new ReleaseFile { Name = "dotnet-sdk-linux-x64.tar.gz", Rid = "linux-x64", Url = url, Hash = hash }]);
    }

    private string Root(params string[] parts) => Path.Combine([_paths.InstallRoot, .. parts]);

    [Fact]
    public async Task Install_CreatesLayout_Link_InstallLocation_AndRecord()
    {
        await _installer.InstallAsync(await Archive("9.0.308", "9.0.11"), Log, CancellationToken.None);

        Assert.True(File.Exists(Root("sdk", "9.0.308", "dotnet.dll")));
        Assert.True(File.Exists(Root("shared", "Microsoft.NETCore.App", "9.0.11", "System.Private.CoreLib.dll")));
        Assert.True(File.Exists(Root(".dotvm", "sdks", "9.0.308.json")));
        Assert.Equal(Root("dotnet"), new FileInfo(_paths.BinLink).LinkTarget);
        Assert.Equal(_paths.InstallRoot, File.ReadAllText(_paths.InstallLocationFile).Trim());

        var mode = File.GetUnixFileMode(Root("dotnet"));
        Assert.True(mode.HasFlag(UnixFileMode.UserExecute), "muxer must stay executable");

        var sdk = Assert.Single(_installer.ListInstalled());
        Assert.Equal(("9.0.308", "x64", InstallSources.DotVm, true), (sdk.Version.ToString(), sdk.Architecture, sdk.Source, sdk.Removable));
    }

    [Fact]
    public async Task Install_RemovesTempFilesAndStaging()
    {
        var tempBefore = Directory.GetDirectories(Path.GetTempPath(), "dotvm-*").Where(d => !d.Contains("dotvm-test-", StringComparison.Ordinal)).ToHashSet();
        await _installer.InstallAsync(await Archive("9.0.308", "9.0.11"), Log, CancellationToken.None);

        var tempAfter = Directory.GetDirectories(Path.GetTempPath(), "dotvm-*").Where(d => !d.Contains("dotvm-test-", StringComparison.Ordinal)).ToHashSet();
        Assert.Subset(tempBefore, tempAfter);
        Assert.Empty(Directory.GetDirectories(Root(".dotvm"), "staging-*"));
    }

    [Fact]
    public async Task Install_HashMismatch_InstallsNothing()
    {
        var ex = await Assert.ThrowsAsync<DotVmException>(async () =>
            await _installer.InstallAsync(await Archive("9.0.308", "9.0.11", corruptHash: true), Log, CancellationToken.None));

        Assert.Equal(ExitCodes.VerificationFailed, ex.ExitCode);
        Assert.False(Directory.Exists(Root("sdk")));
        Assert.False(File.Exists(_paths.BinLink));
        Assert.Empty(_installer.ListInstalled());
    }

    [Fact]
    public async Task Remove_RestoresCleanSystem()
    {
        await _installer.InstallAsync(await Archive("9.0.308", "9.0.11"), Log, CancellationToken.None);
        await _installer.RemoveAsync(SdkVersion.Parse("9.0.308"), Log, CancellationToken.None);

        Assert.False(Directory.Exists(_paths.InstallRoot));
        Assert.False(FileSystemExists(_paths.BinLink));
        Assert.False(File.Exists(_paths.InstallLocationFile));
        Assert.False(Directory.Exists(Path.GetDirectoryName(_paths.InstallLocationFile)), "empty /etc/dotnet should be removed");
        Assert.Empty(_installer.ListInstalled());
    }

    [Fact]
    public async Task Remove_Last_PrunesEmptyFoldersCreatedBySdk_ButKeepsForeignFiles()
    {
        await _installer.InstallAsync(await Archive("9.0.308", "9.0.11"), Log, CancellationToken.None);
        Directory.CreateDirectory(Root("metadata", "workloads", "9.0.300"));   // created by `dotnet` at runtime
        await _installer.RemoveAsync(SdkVersion.Parse("9.0.308"), Log, CancellationToken.None);
        Assert.False(Directory.Exists(_paths.InstallRoot));

        await _installer.InstallAsync(await Archive("9.0.308", "9.0.11"), Log, CancellationToken.None);
        Directory.CreateDirectory(Root("metadata"));
        File.WriteAllText(Root("metadata", "user-data.json"), "{}");
        await _installer.RemoveAsync(SdkVersion.Parse("9.0.308"), Log, CancellationToken.None);
        Assert.True(File.Exists(Root("metadata", "user-data.json")));
        Assert.Contains(_log, l => l.Contains("did not install", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InstallRemoveReinstall_Works()
    {
        var sdk = await Archive("9.0.308", "9.0.11");
        await _installer.InstallAsync(sdk, Log, CancellationToken.None);
        await _installer.RemoveAsync(sdk.Version, Log, CancellationToken.None);
        await _installer.InstallAsync(sdk, Log, CancellationToken.None);

        Assert.True(File.Exists(Root("sdk", "9.0.308", "dotnet.dll")));
        Assert.Equal(Root("dotnet"), new FileInfo(_paths.BinLink).LinkTarget);
        Assert.Single(_installer.ListInstalled());
    }

    [Fact]
    public async Task TwoSdks_SharingRuntime_RemovingOneKeepsSharedParts()
    {
        await _installer.InstallAsync(await Archive("9.0.308", "9.0.11"), Log, CancellationToken.None);
        await _installer.InstallAsync(await Archive("9.0.112", "9.0.11"), Log, CancellationToken.None);

        await _installer.RemoveAsync(SdkVersion.Parse("9.0.308"), Log, CancellationToken.None);

        Assert.False(Directory.Exists(Root("sdk", "9.0.308")));
        Assert.True(File.Exists(Root("sdk", "9.0.112", "dotnet.dll")));
        Assert.True(File.Exists(Root("shared", "Microsoft.NETCore.App", "9.0.11", "System.Private.CoreLib.dll")));
        Assert.True(File.Exists(Root("dotnet")));
        Assert.Equal(Root("dotnet"), new FileInfo(_paths.BinLink).LinkTarget);

        await _installer.RemoveAsync(SdkVersion.Parse("9.0.112"), Log, CancellationToken.None);
        Assert.False(Directory.Exists(_paths.InstallRoot));
    }

    [Fact]
    public async Task DifferentRuntimes_RemovingOneRemovesOnlyItsRuntime()
    {
        await _installer.InstallAsync(await Archive("9.0.308", "9.0.11"), Log, CancellationToken.None);
        await _installer.InstallAsync(await Archive("10.0.404", "10.0.15"), Log, CancellationToken.None);

        await _installer.RemoveAsync(SdkVersion.Parse("9.0.308"), Log, CancellationToken.None);

        Assert.False(Directory.Exists(Root("shared", "Microsoft.NETCore.App", "9.0.11")));
        Assert.False(Directory.Exists(Root("host", "fxr", "9.0.11")));
        Assert.False(Directory.Exists(Root("templates", "9.0.11")));
        Assert.True(Directory.Exists(Root("shared", "Microsoft.NETCore.App", "10.0.15")));
        Assert.True(File.Exists(Root("sdk", "10.0.404", "dotnet.dll")));
    }

    [Fact]
    public async Task NewerSdk_UpdatesHost_OlderSdk_DoesNot()
    {
        await _installer.InstallAsync(await Archive("9.0.308", "9.0.11", hostMarker: "host-9"), Log, CancellationToken.None);
        await _installer.InstallAsync(await Archive("10.0.404", "10.0.15", hostMarker: "host-10"), Log, CancellationToken.None);
        Assert.EndsWith("host-10", File.ReadAllText(Root("dotnet")), StringComparison.Ordinal);

        await _installer.InstallAsync(await Archive("8.0.416", "8.0.22", hostMarker: "host-8"), Log, CancellationToken.None);
        Assert.EndsWith("host-10", File.ReadAllText(Root("dotnet")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_SameVersionTwice_IsReportedAsAlreadyInstalled()
    {
        var sdk = await Archive("9.0.308", "9.0.11");
        await _installer.InstallAsync(sdk, Log, CancellationToken.None);

        var ex = await Assert.ThrowsAsync<DotVmException>(() => _installer.InstallAsync(sdk, Log, CancellationToken.None));
        Assert.Equal(ExitCodes.Success, ex.ExitCode);
    }

    [Fact]
    public async Task UnmanagedSdkInRoot_IsListedButNotRemovableOrOverwritten()
    {
        Directory.CreateDirectory(Root("sdk", "9.0.308"));
        File.WriteAllText(Root("sdk", "9.0.308", "dotnet.dll"), "someone else's");

        var sdk = Assert.Single(_installer.ListInstalled());
        Assert.False(sdk.Removable);

        var remove = await Assert.ThrowsAsync<DotVmException>(() => _installer.RemoveAsync(SdkVersion.Parse("9.0.308"), Log, CancellationToken.None));
        Assert.Equal(ExitCodes.Refused, remove.ExitCode);

        var install = await Assert.ThrowsAsync<DotVmException>(async () =>
            await _installer.InstallAsync(await Archive("9.0.308", "9.0.11"), Log, CancellationToken.None));
        Assert.Equal(ExitCodes.Refused, install.ExitCode);
        Assert.Equal("someone else's", File.ReadAllText(Root("sdk", "9.0.308", "dotnet.dll")));
    }

    [Fact]
    public async Task PreExistingRuntime_NotOwnedByDotvm_SurvivesRemove()
    {
        var foreign = Root("shared", "Microsoft.NETCore.App", "9.0.11", "System.Private.CoreLib.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(foreign)!);
        File.WriteAllText(foreign, "foreign");

        await _installer.InstallAsync(await Archive("9.0.308", "9.0.11"), Log, CancellationToken.None);
        await _installer.RemoveAsync(SdkVersion.Parse("9.0.308"), Log, CancellationToken.None);

        Assert.Equal("foreign", File.ReadAllText(foreign));
        Assert.False(Directory.Exists(Root("sdk", "9.0.308")));
    }

    [Fact]
    public async Task Remove_NotInstalled_IsNotFound()
    {
        await _installer.InstallAsync(await Archive("9.0.308", "9.0.11"), Log, CancellationToken.None);
        var ex = await Assert.ThrowsAsync<DotVmException>(() => _installer.RemoveAsync(SdkVersion.Parse("9.0.100"), Log, CancellationToken.None));
        Assert.Equal(ExitCodes.NotFound, ex.ExitCode);
    }

    [Fact]
    public async Task DistroInstall_IsListed_NotRemovable_AndWarnedAbout()
    {
        var distro = _paths.DistroRoots[0];
        Directory.CreateDirectory(Path.Combine(distro, "sdk", "8.0.120"));
        File.WriteAllText(Path.Combine(distro, "sdk", "8.0.120", "dotnet.dll"), "distro");

        var listed = Assert.Single(_installer.ListInstalled());
        Assert.False(listed.Removable);
        Assert.NotEqual(InstallSources.DotVm, listed.Source);

        var warnings = _installer.GetPreInstallWarnings();
        Assert.Contains(warnings, w => w.Contains(distro, StringComparison.Ordinal) && w.Contains("override", StringComparison.Ordinal));

        // Once dotvm owns the link, the warning is not repeated on every install.
        await _installer.InstallAsync(await Archive("9.0.308", "9.0.11"), Log, CancellationToken.None);
        Assert.DoesNotContain(_installer.GetPreInstallWarnings(), w => w.Contains(distro, StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(distro, "sdk", "8.0.120", "dotnet.dll")), "distro install must not be touched");
    }

    [Fact]
    public async Task ExistingForeignBinLink_IsWarnedAndReplaced()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.BinLink)!);
        File.CreateSymbolicLink(_paths.BinLink, "/usr/lib64/dotnet/dotnet");

        Assert.Contains(_installer.GetPreInstallWarnings(), w => w.Contains("will be replaced", StringComparison.Ordinal));
        await _installer.InstallAsync(await Archive("9.0.308", "9.0.11"), Log, CancellationToken.None);
        Assert.Equal(Root("dotnet"), new FileInfo(_paths.BinLink).LinkTarget);
    }

    [Fact]
    public void Prerequisites_OpenSsl4Only_WarnsAboutLibssl()
    {
        var lib = Directory.CreateDirectory(_temp.Combine("lib64")).FullName;
        File.WriteAllText(Path.Combine(lib, "libssl.so.4"), "");
        File.WriteAllText(Path.Combine(lib, "libicuuc.so.78"), "");

        var missing = LinuxInstaller.MissingPrerequisites([lib]).ToList();

        Assert.Contains("openssl3-libs", Assert.Single(missing), StringComparison.Ordinal);
    }

    [Fact]
    public void Prerequisites_AllPresent_NoWarnings()
    {
        var lib = Directory.CreateDirectory(_temp.Combine("lib64")).FullName;
        File.WriteAllText(Path.Combine(lib, "libssl.so.3"), "");
        File.WriteAllText(Path.Combine(lib, "libicuuc.so.78"), "");

        Assert.Empty(LinuxInstaller.MissingPrerequisites([lib]));
    }

    private static bool FileSystemExists(string path) => File.Exists(path) || new FileInfo(path).LinkTarget is not null;
}
