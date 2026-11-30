using System.Formats.Tar;
using System.IO.Compression;
using DotVm.Core;
using DotVm.Core.Metadata;

namespace DotVm.Tests;

internal sealed class TempDir : IDisposable
{
    public TempDir() => Path = Directory.CreateTempSubdirectory("dotvm-test-").FullName;

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>In-memory release metadata keyed by channel ("9.0", "10.0", ...).</summary>
internal sealed class FakeMetadataSource : IReleaseMetadataSource
{
    private readonly Dictionary<string, ChannelReleases> _channels = new(StringComparer.Ordinal);

    public int ChannelRequests { get; private set; }

    public FakeMetadataSource AddChannel(string channel, params (string Runtime, string[] Sdks)[] releases)
    {
        _channels[channel] = new ChannelReleases
        {
            ChannelVersion = channel,
            Releases = releases.Select(r => new Release
            {
                ReleaseVersion = r.Runtime,
                Sdk = Sdk(r.Sdks[0], r.Runtime),
                Sdks = r.Sdks.Select(s => Sdk(s, r.Runtime)).ToList(),
            }).ToList(),
        };
        return this;
    }

    public FakeMetadataSource AddSdkFile(string sdkVersion, ReleaseFile file)
    {
        foreach (var sdk in _channels.Values.SelectMany(c => c.Releases).SelectMany(r => r.Sdks!.Append(r.Sdk!)).Where(s => s.Version == sdkVersion))
        {
            sdk.Files.Add(file);
        }

        return this;
    }

    private static SdkInfo Sdk(string version, string runtime) => new()
    {
        Version = version,
        RuntimeVersion = runtime,
        Files =
        [
            new ReleaseFile { Name = "dotnet-sdk-linux-x64.tar.gz", Rid = "linux-x64", Url = $"https://example.test/{version}/linux-x64.tar.gz", Hash = "aa" },
            new ReleaseFile { Name = "dotnet-sdk-linux-arm64.tar.gz", Rid = "linux-arm64", Url = $"https://example.test/{version}/linux-arm64.tar.gz", Hash = "bb" },
            new ReleaseFile { Name = "dotnet-sdk-osx-arm64.tar.gz", Rid = "osx-arm64", Url = $"https://example.test/{version}/osx-arm64.tar.gz", Hash = "cc" },
            new ReleaseFile { Name = "dotnet-sdk-osx-arm64.pkg", Rid = "osx-arm64", Url = $"https://example.test/{version}/osx-arm64.pkg", Hash = "dd" },
            new ReleaseFile { Name = "dotnet-sdk-win-x64.zip", Rid = "win-x64", Url = $"https://example.test/{version}/win-x64.zip", Hash = "ee" },
            new ReleaseFile { Name = "dotnet-sdk-win-x64.exe", Rid = "win-x64", Url = $"https://example.test/{version}/win-x64.exe", Hash = "ff" },
        ],
    };

    public Task<IReadOnlyList<ChannelInfo>> GetChannelsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ChannelInfo>>(_channels.Keys
            .Select(c => new ChannelInfo { ChannelVersion = c, ReleasesJson = $"https://example.test/{c}/releases.json" })
            .ToList());

    public Task<ChannelReleases> GetChannelReleasesAsync(ChannelInfo channel, CancellationToken cancellationToken)
    {
        ChannelRequests++;
        return Task.FromResult(_channels[channel.ChannelVersion]);
    }
}

/// <summary>"Downloads" by copying local files registered per URL.</summary>
internal sealed class FakeDownloader : IFileDownloader
{
    private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);

    public List<Uri> Requests { get; } = [];

    public void Register(string url, string localFile) => _files[url] = localFile;

    public Task DownloadAsync(Uri url, string destinationPath, IProgress<string>? log, CancellationToken cancellationToken)
    {
        Requests.Add(url);
        File.Copy(_files[url.ToString()], destinationPath);
        return Task.CompletedTask;
    }
}

/// <summary>Builds tarballs shaped like Microsoft's SDK archives.</summary>
internal static class FakeSdkArchive
{
    // Minimal ELF header for x86-64 (e_machine = 0x3E at offset 18).
    private static byte[] ElfX64()
    {
        var bytes = new byte[64];
        bytes[0] = 0x7F;
        bytes[1] = (byte)'E';
        bytes[2] = (byte)'L';
        bytes[3] = (byte)'F';
        bytes[18] = 0x3E;
        return bytes;
    }

    public static string Create(string directory, string sdkVersion, string runtimeVersion, string? hostMarker = null)
    {
        var band = SdkVersion.Parse(sdkVersion);
        var manifestBand = $"{band.Major}.{band.Minor}.{band.FeatureBand}00";
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["dotnet"] = [.. ElfX64(), .. System.Text.Encoding.UTF8.GetBytes(hostMarker ?? runtimeVersion)],
            ["LICENSE.txt"] = "license"u8.ToArray(),
            ["ThirdPartyNotices.txt"] = "notices"u8.ToArray(),
            [$"host/fxr/{runtimeVersion}/libhostfxr.so"] = "fxr"u8.ToArray(),
            [$"shared/Microsoft.NETCore.App/{runtimeVersion}/System.Private.CoreLib.dll"] = "corelib"u8.ToArray(),
            [$"shared/Microsoft.AspNetCore.App/{runtimeVersion}/Microsoft.AspNetCore.dll"] = "aspnet"u8.ToArray(),
            [$"packs/Microsoft.NETCore.App.Ref/{runtimeVersion}/data/FrameworkList.xml"] = "<list/>"u8.ToArray(),
            [$"sdk/{sdkVersion}/dotnet.dll"] = "sdk"u8.ToArray(),
            [$"sdk/{sdkVersion}/Sdks/Microsoft.NET.Sdk/targets/Microsoft.NET.Sdk.targets"] = "<Project/>"u8.ToArray(),
            [$"templates/{runtimeVersion}/microsoft.dotnet.common.projecttemplates.nupkg"] = "tpl"u8.ToArray(),
            [$"sdk-manifests/{manifestBand}/microsoft.net.sdk.aspire/{runtimeVersion}/WorkloadManifest.json"] = "{}"u8.ToArray(),
        };

        var path = Path.Combine(directory, $"dotnet-sdk-{sdkVersion}-linux-x64.tar.gz");
        WriteTarGz(path, entries, directories: ["./", "./sdk/", "./shared/"]);
        return path;
    }

    public static void WriteTarGz(string path, IReadOnlyDictionary<string, byte[]> files, IEnumerable<string>? directories = null, IEnumerable<(string Name, string Target)>? symlinks = null)
    {
        using var stream = File.Create(path);
        using var gzip = new GZipStream(stream, CompressionLevel.Fastest);
        using var writer = new TarWriter(gzip, TarEntryFormat.Pax);
        foreach (var dir in directories ?? [])
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, dir));
        }

        foreach (var (name, content) in files)
        {
            var entry = new PaxTarEntry(TarEntryType.RegularFile, "./" + name)
            {
                DataStream = new MemoryStream(content),
                Mode = name is "dotnet" ? (UnixFileMode)0b111_101_101 : (UnixFileMode)0b110_100_100,
            };
            writer.WriteEntry(entry);
        }

        foreach (var (name, target) in symlinks ?? [])
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, name) { LinkName = target });
        }
    }
}

internal sealed class FakeConsole : DotVm.Cli.IConsoleIO
{
    public List<string> Output { get; } = [];
    public List<string> Errors { get; } = [];
    public bool IsInteractive { get; set; }
    public bool Answer { get; set; }
    public int Questions { get; private set; }

    public void WriteOut(string message) => Output.Add(message);
    public void WriteError(string message) => Errors.Add(message);

    public bool Confirm(string question)
    {
        Questions++;
        return Answer;
    }
}

internal sealed class FakePrivileges(bool elevated) : DotVm.Cli.IPrivilegeCheck
{
    public bool IsElevated { get; } = elevated;
}

internal sealed class FakeInstaller : IPlatformInstaller
{
    public string ManagedRoot { get; set; } = "/managed";
    public List<InstalledSdk> Installed { get; } = [];
    public List<string> Warnings { get; } = [];
    public List<SdkVersion> InstallCalls { get; } = [];
    public List<SdkVersion> RemoveCalls { get; } = [];

    public IReadOnlyList<InstalledSdk> ListInstalled() => Installed;

    public IReadOnlyList<string> GetPreInstallWarnings() => Warnings;

    public Task InstallAsync(ResolvedSdk sdk, IProgress<string> log, CancellationToken cancellationToken)
    {
        InstallCalls.Add(sdk.Version);
        Installed.Add(new InstalledSdk(sdk.Version, "x64", InstallSources.DotVm, ManagedRoot, true));
        return Task.CompletedTask;
    }

    public Task RemoveAsync(SdkVersion version, IProgress<string> log, CancellationToken cancellationToken)
    {
        RemoveCalls.Add(version);
        Installed.RemoveAll(s => s.Version == version);
        return Task.CompletedTask;
    }
}
