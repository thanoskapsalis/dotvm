using DotVm.Core;
using DotVm.Platform.Linux;
using DotVm.Platform.MacOS;
using DotVm.Platform.Windows;

namespace DotVm.Platform;

public static class PlatformInstallerFactory
{
    /// <summary>Environment variable that relocates everything dotvm writes on Linux (testing without root).</summary>
    public const string RootPrefixVariable = "DOTVM_ROOT_PREFIX";

    public static IPlatformInstaller Create(PlatformTarget target, IFileDownloader downloader, Func<string, string?> getEnv)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(getEnv);

        if (OperatingSystem.IsLinux())
        {
            return new LinuxInstaller(LinuxPaths.Default(getEnv(RootPrefixVariable), getEnv), target, downloader, getEnv);
        }

        if (OperatingSystem.IsMacOS())
        {
            return new MacInstaller(target, downloader, getEnv);
        }

        if (OperatingSystem.IsWindows())
        {
            return new WindowsInstaller(target, downloader);
        }

        throw new DotVmException("dotvm supports Windows, macOS and Linux only.", ExitCodes.UnsupportedPlatform);
    }
}
