using System.Runtime.Versioning;
using DotVm.Core;
using DotVm.Platform.Linux;

namespace DotVm.Tests.Platform;

[SupportedOSPlatform("linux")]
public class TarGzExtractorTests
{
    public TarGzExtractorTests() => Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only");

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("sdk/../../evil.txt")]
    [InlineData("/etc/evil.txt")]
    public async Task RejectsPathTraversal(string name)
    {
        using var temp = new TempDir();
        var archive = temp.Combine("a.tar.gz");
        WriteRaw(archive, name);

        var ex = await Assert.ThrowsAsync<DotVmException>(() => TarGzExtractor.ExtractAsync(archive, temp.Combine("out"), CancellationToken.None));
        Assert.Equal(ExitCodes.VerificationFailed, ex.ExitCode);
        Assert.False(File.Exists(temp.Combine("evil.txt")));
    }

    [Fact]
    public async Task RejectsSymlinkEscapingDestination()
    {
        using var temp = new TempDir();
        var archive = temp.Combine("a.tar.gz");
        FakeSdkArchive.WriteTarGz(archive, new Dictionary<string, byte[]>(), symlinks: [("./link", "../../etc/passwd")]);

        await Assert.ThrowsAsync<DotVmException>(() => TarGzExtractor.ExtractAsync(archive, temp.Combine("out"), CancellationToken.None));
    }

    [Fact]
    public async Task ExtractsFilesWithModes()
    {
        using var temp = new TempDir();
        var archive = FakeSdkArchive.Create(temp.Path, "9.0.308", "9.0.11");
        var output = temp.Combine("out");

        await TarGzExtractor.ExtractAsync(archive, output, CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(output, "sdk", "9.0.308", "dotnet.dll")));
        Assert.True(File.GetUnixFileMode(Path.Combine(output, "dotnet")).HasFlag(UnixFileMode.UserExecute));
        Assert.False(File.GetUnixFileMode(Path.Combine(output, "LICENSE.txt")).HasFlag(UnixFileMode.UserExecute));
    }

    private static void WriteRaw(string path, string entryName)
    {
        using var stream = File.Create(path);
        using var gzip = new System.IO.Compression.GZipStream(stream, System.IO.Compression.CompressionLevel.Fastest);
        using var writer = new System.Formats.Tar.TarWriter(gzip, System.Formats.Tar.TarEntryFormat.Pax);
        writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, entryName)
        {
            DataStream = new MemoryStream("x"u8.ToArray()),
        });
    }
}

public class ManifestComponentTests
{
    [Theory]
    [InlineData("sdk/9.0.308/dotnet.dll", "sdk/9.0.308")]
    [InlineData("sdk/9.0.308/Sdks/Microsoft.NET.Sdk/targets/x.targets", "sdk/9.0.308")]
    [InlineData("shared/Microsoft.NETCore.App/9.0.11/System.Private.CoreLib.dll", "shared/Microsoft.NETCore.App/9.0.11")]
    [InlineData("packs/Microsoft.NETCore.App.Ref/9.0.11/data/FrameworkList.xml", "packs/Microsoft.NETCore.App.Ref/9.0.11")]
    [InlineData("host/fxr/9.0.11/libhostfxr.so", "host/fxr/9.0.11")]
    [InlineData("templates/9.0.11/x.nupkg", "templates/9.0.11")]
    [InlineData("sdk-manifests/9.0.300/microsoft.net.sdk.aspire/9.0.11/WorkloadManifest.json", "sdk-manifests/9.0.300/microsoft.net.sdk.aspire/9.0.11")]
    [InlineData("dotnet", "dotnet")]
    [InlineData("LICENSE.txt", "LICENSE.txt")]
    [InlineData("metadata/workloads/x.json", "metadata")]
    public void ComponentOf(string file, string component) => Assert.Equal(component, ManifestStore.ComponentOf(file));
}
