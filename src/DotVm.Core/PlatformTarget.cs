using System.Runtime.InteropServices;

namespace DotVm.Core;

public enum OsKind
{
    Linux,
    MacOS,
    Windows,
}

/// <summary>The OS + CPU architecture dotvm installs SDKs for.</summary>
public sealed record PlatformTarget(OsKind Os, Architecture Architecture)
{
    public string OsMoniker => Os switch
    {
        OsKind.Linux => "linux",
        OsKind.MacOS => "osx",
        OsKind.Windows => "win",
        _ => throw new InvalidOperationException(),
    };

    public string ArchMoniker => ArchitectureMoniker(Architecture);

    public string Rid => $"{OsMoniker}-{ArchMoniker}";

    /// <summary>Which official download dotvm uses on this OS.</summary>
    public string InstallerExtension => Os switch
    {
        OsKind.Linux => ".tar.gz",
        OsKind.MacOS => ".pkg",
        OsKind.Windows => ".exe",
        _ => throw new InvalidOperationException(),
    };

    public static string ArchitectureMoniker(Architecture architecture) => architecture switch
    {
        Architecture.X64 => "x64",
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "x86",
        Architecture.Arm => "arm",
        _ => architecture.ToString().ToLowerInvariant(),
    };

    /// <summary>Detects the current machine. Throws for anything dotvm v1 does not support.</summary>
    public static PlatformTarget Detect()
    {
        OsKind os;
        if (OperatingSystem.IsLinux()) os = OsKind.Linux;
        else if (OperatingSystem.IsMacOS()) os = OsKind.MacOS;
        else if (OperatingSystem.IsWindows()) os = OsKind.Windows;
        else throw new DotVmException("dotvm supports Windows, macOS and Linux only.", ExitCodes.UnsupportedPlatform);

        var arch = RuntimeInformation.OSArchitecture;
        if (arch is not (Architecture.X64 or Architecture.Arm64))
        {
            throw new DotVmException(
                $"dotvm supports x64 and arm64 only (this machine is {ArchitectureMoniker(arch)}).",
                ExitCodes.UnsupportedPlatform);
        }

        if (os == OsKind.Linux && IsMusl())
        {
            throw new DotVmException(
                "musl-based Linux distributions (e.g. Alpine) are not supported yet.",
                ExitCodes.UnsupportedPlatform);
        }

        return new PlatformTarget(os, arch);
    }

    private static bool IsMusl()
    {
        foreach (var dir in new[] { "/lib", "/usr/lib" })
        {
            try
            {
                if (Directory.Exists(dir) && Directory.EnumerateFiles(dir, "ld-musl-*").Any())
                {
                    return true;
                }
            }
            catch (UnauthorizedAccessException)
            {
            }
            catch (IOException)
            {
            }
        }

        return false;
    }
}
