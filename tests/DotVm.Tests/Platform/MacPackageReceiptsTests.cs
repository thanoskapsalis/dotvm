using DotVm.Core;
using DotVm.Platform.MacOS;

namespace DotVm.Tests.Platform;

public class MacPackageReceiptsTests
{
    // Real `pkgutil --pkgs` output from macOS (Apple silicon) with several SDKs installed.
    private const string PkgutilOutput = """
        com.apple.pkg.CLTools_Executables
        com.microsoft.dotnet.sharedframework.Microsoft.NETCore.App.10.0.8.component.osx.arm64
        com.microsoft.dotnet.dev.10.0.300.component.osx.arm64
        com.microsoft.dotnet.dev.10.0.303.component.osx.arm64
        com.microsoft.dotnet.hostfxr.10.0.11.component.osx.arm64
        com.microsoft.dotnet.pack.apphost.10.0.11.component.osx.arm64
        com.microsoft.dotnet.sharedhost.component.osx.arm64
        com.microsoft.dotnet.dev.9.0.314.component.osx.arm64
        com.microsoft.dotnet.dev.10.0.303.component.osx.x64
        """;

    [Fact]
    public void FindsSdkReceipts_ForEachArchitecture()
    {
        var ids = MacPackageReceipts.SdkReceipts(PkgutilOutput, SdkVersion.Parse("10.0.303"));

        Assert.Equal(
            ["com.microsoft.dotnet.dev.10.0.303.component.osx.arm64", "com.microsoft.dotnet.dev.10.0.303.component.osx.x64"],
            ids);
    }

    [Fact]
    public void DoesNotMatchVersionPrefixOrRuntimeComponents()
    {
        Assert.Empty(MacPackageReceipts.SdkReceipts(PkgutilOutput, SdkVersion.Parse("10.0.30")));
        Assert.Empty(MacPackageReceipts.SdkReceipts(PkgutilOutput, SdkVersion.Parse("10.0.11")));
    }

    [Fact]
    public void HandlesMissingOutput() =>
        Assert.Empty(MacPackageReceipts.SdkReceipts(null, SdkVersion.Parse("9.0.314")));
}
