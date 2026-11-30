using System.Runtime.InteropServices;
using DotVm.Core;

namespace DotVm.Tests.Core;

public class SdkResolverTests
{
    private static FakeMetadataSource Metadata() => new FakeMetadataSource()
        .AddChannel("11.0", ("11.0.0-rc.2.1", ["11.0.100-rc.2.25502.107"]))
        .AddChannel("10.0",
            ("10.0.15", ["10.0.404", "10.0.311", "10.0.115"]),
            ("10.0.14", ["10.0.403", "10.0.310", "10.0.114"]),
            ("10.0.0", ["10.0.100"]))
        .AddChannel("9.0",
            ("9.0.11", ["9.0.308", "9.0.112"]),
            ("9.0.10", ["9.0.307"]));

    private static Task<ResolvedSdk> Resolve(string spec, FakeMetadataSource? source = null) =>
        new SdkResolver(source ?? Metadata()).ResolveAsync(VersionSpec.Parse(spec), CancellationToken.None);

    [Fact]
    public async Task Major_PicksHighestStableSdk()
    {
        var sdk = await Resolve("10");
        Assert.Equal("10.0.404", sdk.Version.ToString());
        Assert.Equal("10.0.15", sdk.RuntimeVersion);
    }

    [Fact]
    public async Task FeatureBand_PicksHighestInBand()
    {
        Assert.Equal("10.0.311", (await Resolve("10.0.3xx")).Version.ToString());
        Assert.Equal("10.0.115", (await Resolve("10.0.1xx")).Version.ToString());
    }

    [Fact]
    public async Task Exact_FindsOlderPatch()
    {
        var sdk = await Resolve("9.0.307");
        Assert.Equal("9.0.307", sdk.Version.ToString());
        Assert.Equal("9.0.10", sdk.RuntimeVersion);
    }

    [Fact]
    public async Task Exact_OnlyLoadsItsChannel()
    {
        var source = Metadata();
        await Resolve("9.0.307", source);
        Assert.Equal(1, source.ChannelRequests);
    }

    [Fact]
    public async Task Exact_Missing_IsNotFound()
    {
        var ex = await Assert.ThrowsAsync<DotVmException>(() => Resolve("10.0.999"));
        Assert.Equal(ExitCodes.NotFound, ex.ExitCode);
        Assert.Contains("10.0.999", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Major_WithOnlyPreviews_IsNotFound()
    {
        var ex = await Assert.ThrowsAsync<DotVmException>(() => Resolve("11"));
        Assert.Equal(ExitCodes.NotFound, ex.ExitCode);
        Assert.Contains("No stable", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnknownMajor_IsNotFound()
    {
        var ex = await Assert.ThrowsAsync<DotVmException>(() => Resolve("42"));
        Assert.Equal(ExitCodes.NotFound, ex.ExitCode);
    }

    [Fact]
    public async Task EmptyBand_IsNotFound()
    {
        var ex = await Assert.ThrowsAsync<DotVmException>(() => Resolve("10.0.5xx"));
        Assert.Contains("10.0.5xx", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(OsKind.Linux, Architecture.X64, "dotnet-sdk-linux-x64.tar.gz")]
    [InlineData(OsKind.Linux, Architecture.Arm64, "dotnet-sdk-linux-arm64.tar.gz")]
    [InlineData(OsKind.MacOS, Architecture.Arm64, "dotnet-sdk-osx-arm64.pkg")]
    [InlineData(OsKind.Windows, Architecture.X64, "dotnet-sdk-win-x64.exe")]
    public async Task SelectFile_PicksNativeInstallerForPlatform(OsKind os, Architecture arch, string expected)
    {
        var sdk = await Resolve("10.0.404");
        Assert.Equal(expected, sdk.SelectFile(new PlatformTarget(os, arch)).Name);
    }

    [Fact]
    public async Task SelectFile_MissingPlatform_IsNotFound()
    {
        var sdk = await Resolve("10.0.404");
        var ex = Assert.Throws<DotVmException>(() => sdk.SelectFile(new PlatformTarget(OsKind.Windows, Architecture.Arm64)));
        Assert.Equal(ExitCodes.NotFound, ex.ExitCode);
    }

    [Fact]
    public async Task SelectFile_WithoutHash_IsRefused()
    {
        var sdk = await Resolve("10.0.404");
        foreach (var f in sdk.Files)
        {
            f.Hash = null;
        }

        var ex = Assert.Throws<DotVmException>(() => sdk.SelectFile(new PlatformTarget(OsKind.Linux, Architecture.X64)));
        Assert.Equal(ExitCodes.VerificationFailed, ex.ExitCode);
    }
}
