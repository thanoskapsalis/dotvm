using DotVm.Core;

namespace DotVm.Platform;

/// <summary>A .NET root (folder containing the <c>dotnet</c> muxer and an <c>sdk</c> folder).</summary>
internal sealed record DotnetRoot(string Path, string Source);

internal static class SdkDiscovery
{
    public static string MuxerName => OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";

    /// <summary>SDK versions installed in <paramref name="root"/> (folders under <c>sdk/</c> that contain dotnet.dll).</summary>
    public static IReadOnlyList<SdkVersion> ScanSdks(string root)
    {
        var sdkDir = Path.Combine(root, "sdk");
        if (!Directory.Exists(sdkDir))
        {
            return [];
        }

        var result = new List<SdkVersion>();
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(sdkDir))
            {
                if (SdkVersion.TryParse(Path.GetFileName(dir), out var version)
                    && File.Exists(Path.Combine(dir, "dotnet.dll")))
                {
                    result.Add(version);
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
        }
        catch (IOException)
        {
        }

        result.Sort((a, b) => b.CompareTo(a));
        return result;
    }

    /// <summary>The .NET root that <c>dotnet</c> on PATH resolves to, if any.</summary>
    public static string? FindActiveRoot(string? pathVariable)
    {
        if (string.IsNullOrEmpty(pathVariable))
        {
            return null;
        }

        foreach (var dir in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, MuxerName);
            if (!FileSystemUtil.EntryExists(candidate))
            {
                continue;
            }

            var real = FileSystemUtil.RealPath(candidate);
            var root = Path.GetDirectoryName(real);
            if (root is not null && Directory.Exists(Path.Combine(root, "sdk")))
            {
                return root;
            }

            // Wrapper scripts (e.g. Homebrew's bin/dotnet) - can't follow them; the caller also scans DOTNET_ROOT.
            return null;
        }

        return null;
    }

    /// <summary>Removes duplicates (same real path) and roots without an sdk folder. First occurrence wins.</summary>
    public static IReadOnlyList<DotnetRoot> Normalize(IEnumerable<DotnetRoot> roots)
    {
        var seen = new List<string>();
        var result = new List<DotnetRoot>();
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root.Path))
            {
                continue;
            }

            string real;
            try
            {
                real = FileSystemUtil.RealPath(root.Path);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            if (!Directory.Exists(Path.Combine(real, "sdk")) || seen.Any(s => FileSystemUtil.PathEquals(s, real)))
            {
                continue;
            }

            seen.Add(real);
            result.Add(root with { Path = real });
        }

        return result;
    }

    /// <summary>Homebrew keeps one folder per version: &lt;cellar&gt;/dotnet/&lt;ver&gt;/libexec.</summary>
    public static IEnumerable<DotnetRoot> HomebrewRoots(IEnumerable<string> cellars)
    {
        foreach (var cellar in cellars)
        {
            var dotnetCellar = Path.Combine(cellar, "dotnet");
            string[] versions;
            try
            {
                versions = Directory.Exists(dotnetCellar) ? Directory.GetDirectories(dotnetCellar) : [];
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var v in versions)
            {
                yield return new DotnetRoot(Path.Combine(v, "libexec"), InstallSources.Homebrew);
            }
        }
    }

    public static string RemoveHint(string source, SdkVersion version, string root) => source switch
    {
        InstallSources.Dnf => $"it is owned by dnf; remove it with 'sudo dnf remove dotnet-sdk-{version.Channel}'",
        InstallSources.Apt => $"it is owned by apt; remove it with 'sudo apt remove dotnet-sdk-{version.Channel}'",
        InstallSources.DistroPackage => "it is owned by the system package manager",
        InstallSources.Homebrew => "it is owned by Homebrew; remove it with 'brew uninstall dotnet'",
        InstallSources.User => $"it is a per-user install; delete {Path.Combine(root, "sdk", version.ToString())} yourself",
        InstallSources.VisualStudio => "it was installed by Visual Studio; remove it with the Visual Studio Installer",
        _ => "it was not installed by dotvm",
    };
}
